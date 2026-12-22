#requires -Version 7.0
[CmdletBinding()]
param([switch]$KeepEnvironment, [switch]$SkipJointBills, [string]$OutputDirectory = 'TestResults/DemoSeed', [string]$ReuseProject = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = 'demo-seed-' + [Guid]::NewGuid().ToString('N').Substring(0, 10)
if ($ReuseProject) {
    if ($ReuseProject -notmatch '^demo-seed-[a-f0-9]{10}$') { throw 'Only an isolated demo test project can be reused.' }
    $project = $ReuseProject
}
$privateDirectory = Join-Path ([IO.Path]::GetTempPath()) $project
$null = New-Item -ItemType Directory -Path $privateDirectory -Force
$envFile = Join-Path $privateDirectory 'docker.env'
$override = Join-Path $privateDirectory 'compose.demo.yaml'
$server = "$project-sqlserver-1"
$utf8NoBom = [Text.UTF8Encoding]::new($false)
$OutputEncoding = $utf8NoBom
$httpClient = [Net.Http.HttpClient]::new()
$httpClient.Timeout = [TimeSpan]::FromSeconds(45)
$checks = [Collections.Generic.List[object]]::new()
$originalEnvironment = @{}
$services = @('identity', 'restaurant', 'catalog', 'inventory', 'customer', 'ordering', 'billing', 'gateway')
$manifest = Get-Content (Join-Path $root 'docker/sql/seed/demo-manifest.json') -Raw | ConvertFrom-Json
$a = $manifest.restaurantId
$baseUrl = ''
$failure = $null

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Invoke-Native([string]$Command, [string[]]$Arguments, [string]$LogPath = '') {
    if ($LogPath) {
        & $Command @Arguments *> $LogPath
        return @{ ExitCode = $LASTEXITCODE; Output = @() }
    }
    $output = & $Command @Arguments 2>&1
    return @{ ExitCode = $LASTEXITCODE; Output = @($output) }
}

function Invoke-Compose([string[]]$Arguments, [string]$LogName) {
    $result = Invoke-Native 'docker' ($compose + $Arguments) (Join-Path $privateDirectory $LogName)
    Assert-True ($result.ExitCode -eq 0) "Compose failed: $LogName. Private diagnostics: $privateDirectory"
}

function Invoke-Sql([string]$Database, [string]$Sql) {
    $owner = Invoke-Native 'docker' @('inspect', '--format', '{{index .Config.Labels "com.docker.compose.project"}}', $server)
    Assert-True (($owner.Output -join '').Trim() -eq $project -and $project -match '^demo-seed-[a-f0-9]{10}$') 'Refusing a database outside the isolated demo project.'
    $encoded = [Convert]::ToBase64String($utf8NoBom.GetBytes($Sql))
    $result = Invoke-Native 'docker' @('exec', $server, 'bash', '-c', 'printf %s "$2" | base64 -d | SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -I -f 65001 -h -1 -W -d "$1"', 'bash', $Database, $encoded)
    [IO.File]::WriteAllText((Join-Path $privateDirectory 'sql-result.log'), ($result.Output -join "`n"), $utf8NoBom)
    Assert-True ($result.ExitCode -eq 0) "Demo SQL assertions failed: $privateDirectory/sql-result.log"
    return ($result.Output -join "`n")
}

function Invoke-Api([string]$Path, [string]$AccessToken, [string]$Method = 'GET', $Body = $null, [int]$Expected = 200) {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), "$baseUrl$Path")
    if ($AccessToken) { $request.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $AccessToken) }
    if ($null -ne $Body) { $request.Content = [Net.Http.StringContent]::new(($Body | ConvertTo-Json -Depth 20 -Compress), $utf8NoBom, 'application/json') }
    try {
        $response = $httpClient.SendAsync($request).GetAwaiter().GetResult()
        try {
            $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            [IO.File]::WriteAllText((Join-Path $privateDirectory 'last-response.json'), $text, $utf8NoBom)
            $checks.Add(@{ path = $Path; method = $Method; actual = [int]$response.StatusCode; expected = $Expected })
            Assert-True ([int]$response.StatusCode -eq $Expected) "Unexpected HTTP $([int]$response.StatusCode) for $Path. See private last-response.json."
            if ($Expected -ge 200 -and $Expected -lt 300) { return ($text | ConvertFrom-Json).result }
        }
        finally { $response.Dispose() }
    }
    finally { $request.Dispose() }
}

function Login([string]$Email) {
    return (Invoke-Api '/api/auth/login' '' 'POST' @{ email = $Email; password = '123' }).accessToken
}

try {
    if (-not $ReuseProject) {
    $settings = @{
        SQL_SA_PASSWORD = 'Aa1!' + [Guid]::NewGuid().ToString('N')
        JWT_SECRET_KEY = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
        CLOUDINARY_API_KEY = 'isolated-no-upload'
        CLOUDINARY_API_SECRET = 'isolated-no-upload'
        GATEWAY_HTTP_PORT = '0'
        RABBITMQ_PORT = '0'
        RABBITMQ_MANAGEMENT_PORT = '0'
        PAYOS_RETURN_URL = 'https://dinelink.online/payment/success'
        PAYOS_CANCEL_URL = 'https://dinelink.online/payment/cancel'
        PAYOS_WEBHOOK_BASE_URL = 'https://api.dinelink.online'
    }
    foreach ($key in $settings.Keys) {
        $originalEnvironment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process')
    }
    [IO.File]::WriteAllText($envFile, (($settings.GetEnumerator() | ForEach-Object { '{0}={1}' -f $_.Key, $_.Value }) -join "`n") + "`n", $utf8NoBom)
    $yaml = "services:`n  sqlserver:`n    mem_limit: 2g`n    environment:`n      MSSQL_MEMORY_LIMIT_MB: '1024'`n  db-init:`n    image: ${project}-db-init:test`n"
    foreach ($service in $services) { $yaml += "  ${service}:`n    image: ${project}-${service}:test`n" }
    [IO.File]::WriteAllText($override, $yaml, $utf8NoBom)
    $compose = @('compose', '--parallel', '2', '--project-name', $project, '--env-file', $envFile, '-f', (Join-Path $root 'compose.yaml'), '-f', $override)
    Invoke-Compose (@('build', 'db-init') + $services) 'build.log'
    Invoke-Compose @('up', '-d', '--no-deps', '--wait', 'sqlserver', 'rabbitmq') 'sql-start.log'
    Invoke-Compose @('run', '--rm', '--no-deps', 'db-init') 'init.log'
    Invoke-Compose @('run', '--rm', '--no-deps', 'db-init') 'repeat-init.log'
    } else {
        Assert-True (Test-Path -LiteralPath $envFile) 'The isolated environment file is missing.'
        $compose = @('compose', '--parallel', '2', '--project-name', $project, '--env-file', $envFile, '-f', (Join-Path $root 'compose.yaml'), '-f', $override)
    }
    $null = Invoke-Sql 'BillingDb' ([IO.File]::ReadAllText((Join-Path $root 'docker/sql/seed/VerifyDemo.sql'), [Text.Encoding]::UTF8))
    foreach ($database in @('IdentityDb', 'RestaurantDb', 'InventoryDb', 'CatalogDb', 'OrderingDb', 'CustomerDb', 'BillingDb')) {
        $coverage = Invoke-Sql $database @'
SET NOCOUNT ON;
IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE is_disabled=1 OR is_not_trusted=1)
    THROW 51020, 'A foreign key is disabled or untrusted.', 1;
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE is_disabled=1 OR is_not_trusted=1)
    THROW 51021, 'A check constraint is disabled or untrusted.', 1;
SELECT CONCAT(t.name,'|',c.name,'|',TYPE_NAME(c.user_type_id),'|',c.max_length,'|',c.precision,'|',c.scale,'|',c.is_nullable,'|',COALESCE(d.definition,'<no default>'))
FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
LEFT JOIN sys.default_constraints d ON d.object_id=c.default_object_id
ORDER BY t.name,c.column_id;
'@
        [IO.File]::WriteAllText((Join-Path $privateDirectory "$database-fields.txt"), $coverage, $utf8NoBom)
    }
    Invoke-Compose (@('up', '-d', '--no-deps') + $services) 'apps.log'
    $portInfo = Invoke-Native 'docker' @('port', "$project-gateway-1", '5000/tcp')
    $port = ($portInfo.Output | Select-Object -First 1) -split ':' | Select-Object -Last 1
    $baseUrl = 'http://127.0.0.1:' + "$port".Trim()
    $token = ''
    for ($attempt = 0; $attempt -lt 45; $attempt++) {
        try { $token = Login 'manager@sen-viet.test'; break } catch { Start-Sleep -Seconds 2 }
    }
    Assert-True (-not [string]::IsNullOrWhiteSpace($token)) 'Demo login did not become ready.'
    foreach ($account in $manifest.accounts) { $null = Login $account.email }
    $token = Login 'manager@sen-viet.test'
    $period = "from=$($manifest.demoDate.Substring(0,4))-01-01&to=$($manifest.demoDate)"
    foreach ($kind in @('sales', 'dishes')) {
        $report = Invoke-Api "/api/restaurants/$a/reports/${kind}?$period" $token
        [IO.File]::WriteAllText((Join-Path $privateDirectory "$kind.json"), ($report | ConvertTo-Json -Depth 50), $utf8NoBom)
        $dataWarnings = @($report.warnings | Where-Object { $_.code -ne 'DishContributionBeforeRefunds' })
        Assert-True ($dataWarnings.Count -eq 0) "Demo $kind report has data warnings: $($dataWarnings.code -join ',')."
        if ($kind -eq 'sales') {
            Assert-True (@($report.totals.PSObject.Properties | Where-Object { -not $_.Value.isComplete }).Count -eq 0) 'Sales report totals must all be complete.'
            Assert-True ($null -ne $report.totals.collections.amount -and $null -ne $report.totals.netCollections.amount) 'Missing cashflow totals.'
        } else {
            Assert-True $report.quantityComplete 'Dish quantities must be complete.'
            Assert-True (@($report.items | Where-Object { $_.costState -ne 'Complete' }).Count -eq 0) 'Missing actual cooking cost.'
        }
    }
    foreach ($endpoint in @('/api/ingredients?page=1&pageSize=100', '/api/units?page=1&pageSize=100', '/api/goods-receipts?page=1&pageSize=100', '/api/items?page=1&pageSize=100', '/api/kitchen-tasks?page=1&pageSize=100', '/api/promotions?page=1&pageSize=100', '/api/users/me')) {
        $null = Invoke-Api $endpoint $token
    }
    $waiterToken = Login 'waiter1@sen-viet.test'
    $null = Invoke-Api '/api/reservations?page=1&pageSize=100' $waiterToken
    $ingredients = Invoke-Api '/api/ingredients?page=1&pageSize=100' $token
    Assert-True (@($ingredients.items).Count -gt 0) 'Demo ingredients are missing.'
    foreach ($ingredient in $ingredients.items) {
        $lots = Invoke-Api "/api/ingredients/$($ingredient.ingredientId)/stock-lots?page=1&pageSize=100" $token
        Assert-True (@($lots.items | Where-Object { [decimal]$_.remainingQuantity -lt 0 }).Count -eq 0) 'Negative stock lot.'
        $null = Invoke-Api "/api/ingredients/$($ingredient.ingredientId)/stock-movements?page=1&pageSize=100" $token
    }
    $items = Invoke-Api '/api/items?page=1&pageSize=100' $token
    Assert-True (@($items.items).Count -gt 0) 'Demo menu is missing.'
    foreach ($item in $items.items) {
        $cost = Invoke-Api "/api/items/$($item.itemId)/recipes/active/estimated-cost" $token
        Assert-True ($cost.isComplete -and $null -ne $cost.estimatedCostPerPortion) 'Estimated recipe cost is incomplete.'
    }
    $inventoryToken = Login 'inventory@sen-viet.test'
    $rice = $ingredients.items | Where-Object ingredientCode -eq 'RICE' | Select-Object -First 1
    Assert-True ($null -ne $rice) 'Rice inventory fixture is missing.'
    $receiptId = [Guid]::NewGuid().ToString()
    $receiptBody = @{
        goodsReceiptId = $receiptId
        note = 'Kiểm tra demo: 5 kg gạo, tổng tiền 100.000 đồng'
        items = @(@{ ingredientId = $rice.ingredientId; unitId = '20000000-0000-0000-0000-000000000101'; receivedQuantity = 5; purchaseAmount = 100000; expiryDate = ([DateTime]$manifest.demoDate).AddDays(180).ToString('yyyy-MM-dd') })
    }
    $receipt = Invoke-Api '/api/goods-receipts' $inventoryToken 'POST' $receiptBody
    Assert-True ($receipt.items[0].purchaseAmount -eq 100000) 'Receipt line total was changed.'
    $null = Invoke-Api "/api/goods-receipts/$receiptId/confirm" $inventoryToken 'POST'
    $afterRice = Invoke-Api "/api/ingredients/$($rice.ingredientId)" $inventoryToken
    Assert-True ([decimal]$afterRice.stockQuantity -eq [decimal]$rice.stockQuantity + 5000) 'Receipt confirmation did not add 5 kg to base-unit stock.'
    $qr = $manifest.tables | Where-Object tableCode -eq 'G01' | Select-Object -First 1
    $scan = Invoke-Api '/api/table-sessions/scan' '' 'POST' @{ token = $qr.token }
    Assert-True ($scan.restaurantName -eq $manifest.restaurantName) 'QR did not resolve to Sen Viet.'
    $joined = Invoke-Api "/api/table-sessions/$($scan.tableSessionId)/guest-access/join" '' 'POST' @{ phoneOrCode = '0901234567' }
    Assert-True ($joined.loyaltyLinkStatus -eq 'Linked' -and $joined.customerId -eq '30000000-0000-0000-0000-000000000101') 'Full phone did not link the correct restaurant customer.'
    $codeOnly = Invoke-Api "/api/table-sessions/$($scan.tableSessionId)/guest-access/join" '' 'POST' @{ phoneOrCode = '567' }
    Assert-True ($codeOnly.customerId -eq $joined.customerId) 'Three-digit join replaced the loyalty customer.'
    $me = Invoke-Api "/api/table-sessions/$($scan.tableSessionId)/guest-access/me" ''
    Assert-True ($me.customerId -eq $joined.customerId) 'Guest cookie was not accepted by the real API.'
    $paymentStateSql = @'
SET NOCOUNT ON;
SELECT CONVERT(varchar(64), HASHBYTES('SHA2_256', CONCAT(
    (SELECT BillId,Status,TotalAmount,PaidAt FROM BillingDb.dbo.Bill ORDER BY BillId FOR JSON PATH),
    (SELECT PaymentId,Status,Amount,PaidAt FROM BillingDb.dbo.Payment ORDER BY PaymentId FOR JSON PATH),
    (SELECT OrderId,Status,PaymentStatus FROM OrderingDb.dbo.[Order] ORDER BY OrderId FOR JSON PATH),
    (SELECT LoyaltyEntryId,SignedPoint,EligibleSpend FROM CustomerDb.dbo.LoyaltyEntry ORDER BY LoyaltyEntryId FOR JSON PATH)
)), 2);
'@
    $beforeRedirects = Invoke-Sql 'BillingDb' $paymentStateSql
    $redirectHandler = [Net.Http.HttpClientHandler]::new()
    $redirectHandler.AllowAutoRedirect = $false
    $redirectClient = [Net.Http.HttpClient]::new($redirectHandler)
    try {
        foreach ($action in @('success', 'cancel')) {
            $path = "/payment/${action}?code=00&id=test-link&status=PAID&cancel=true&orderCode=123&redirect=https%3A%2F%2Fevil.example"
            $response = $redirectClient.GetAsync("$baseUrl$path").GetAwaiter().GetResult()
            try {
                $checks.Add(@{ path = $path; method = 'GET'; actual = [int]$response.StatusCode; expected = 302 })
                Assert-True ([int]$response.StatusCode -eq 302) 'Legacy PayOS return must redirect instead of returning 404.'
                $location = $response.Headers.Location
                Assert-True ($location.Host -eq 'dinelink.online' -and $location.AbsolutePath -eq "/payment/$action") 'Wrong PayOS frontend destination.'
                Assert-True ($location.Query.Contains('orderCode=123') -and $location.Query.Contains('status=PAID') -and -not $location.AbsoluteUri.Contains('evil.example')) 'PayOS query preservation or redirect allowlist failed.'
                Assert-True $response.Headers.CacheControl.NoStore 'Payment redirects must not be cached.'
            }
            finally { $response.Dispose() }
        }
    }
    finally { $redirectClient.Dispose() }
    Assert-True ($beforeRedirects -eq (Invoke-Sql 'BillingDb' $paymentStateSql)) 'Browser callback changed payment, order or loyalty state.'
    if (-not $SkipJointBills) {
        & (Join-Path $PSScriptRoot 'Test-JointBills.ps1') -ReuseProject $project -OutputDirectory (Join-Path $OutputDirectory 'JointBills')
    }
    Write-Host "Demo seed passed: $($checks.Count) HTTP checks, SQL invariants and repeat initializer."
}
catch {
    $failure = $_.Exception.Message
    Write-Host "Demo validation failed: $failure. Private diagnostics: $privateDirectory"
    foreach ($service in $services) { $null = Invoke-Native 'docker' @('logs', "$project-$service-1") (Join-Path $privateDirectory "$service.log") }
}
finally {
    if ($compose -and -not $KeepEnvironment) {
        $null = Invoke-Native 'docker' ($compose + @('down', '--volumes', '--remove-orphans')) (Join-Path $privateDirectory 'cleanup.log')
        $null = Invoke-Native 'docker' (@('image', 'rm', "$project-db-init:test") + @($services | ForEach-Object { "$project-${_}:test" }))
        Remove-Item -LiteralPath $envFile -ErrorAction SilentlyContinue
    }
    foreach ($key in $originalEnvironment.Keys) { [Environment]::SetEnvironmentVariable($key, $originalEnvironment[$key], 'Process') }
    $null = New-Item -ItemType Directory -Path $OutputDirectory -Force
    @{ project = $project; baseUrl = $baseUrl; privateDirectory = $privateDirectory; failure = $failure; httpChecks = $checks; demoDate = $manifest.demoDate; reusedEnvironment = [bool]$ReuseProject; seedHashes = @(Get-ChildItem (Join-Path $root 'docker/sql/seed') -File | Sort-Object Name | ForEach-Object { @{ name = $_.Name; sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash } }) } |
        ConvertTo-Json -Depth 10 | Set-Content (Join-Path $OutputDirectory 'results.json') -Encoding utf8
    $httpClient.Dispose()
}
if ($failure) { throw $failure }
