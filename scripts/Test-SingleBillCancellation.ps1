#requires -Version 7.0
[CmdletBinding()]
param([string]$ReuseProject = '', [string]$OutputDirectory = 'TestResults/SingleBillCancellation', [switch]$KeepEnvironment)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$owned = -not $ReuseProject
if ($owned) {
    & (Join-Path $PSScriptRoot 'Test-DemoSeed.ps1') -KeepEnvironment -SkipJointBills -OutputDirectory (Join-Path $OutputDirectory 'Setup')
    $setup = Get-Content (Join-Path $OutputDirectory 'Setup/results.json') -Raw | ConvertFrom-Json
    $ReuseProject = $setup.project
}
if ($ReuseProject -notmatch '^demo-seed-[a-f0-9]{10}$') { throw 'Only isolated demo test projects are permitted.' }
$privateDirectory = Join-Path ([IO.Path]::GetTempPath()) $ReuseProject
$server = "$ReuseProject-sqlserver-1"
$owner = docker inspect --format '{{index .Config.Labels "com.docker.compose.project"}}' $server
if ($LASTEXITCODE -ne 0 -or "$owner".Trim() -ne $ReuseProject) { throw 'Unexpected test SQL Server owner.' }
$port = docker compose -p $ReuseProject --env-file "$privateDirectory/docker.env" -f (Join-Path $root 'compose.yaml') -f "$privateDirectory/compose.demo.yaml" port gateway 5000
if ($LASTEXITCODE -ne 0 -or "$port" -notmatch ':(\d+)\s*$') { throw 'Missing isolated test Gateway.' }
$baseUrl = 'http://127.0.0.1:' + $Matches[1]
$manifest = Get-Content (Join-Path $root 'docker/sql/seed/demo-manifest.json') -Raw | ConvertFrom-Json
$restaurant = $manifest.restaurantId
$checks = [Collections.Generic.List[object]]::new()
$client = [Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(60)
$failure = $null
$utf8 = [Text.UTF8Encoding]::new($false)
$realtimeClients = @()
$realtimeChecks = @()
if (-not ('BackendVerification.CashierRealtimeProbe' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'helpers/CashierRealtimeProbe.cs')
}
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force

function Remove-OwnedTestEnvironment {
    Check ($ReuseProject -match '^demo-seed-[a-f0-9]{10}$') 'Refusing cleanup outside isolated test projects.'
    # Cleanup must work even when Compose cannot interpolate an expired/missing test env file.
    $containers = @(docker ps -aq --filter "label=com.docker.compose.project=$ReuseProject")
    Check ($LASTEXITCODE -eq 0) 'Cannot inventory isolated test containers.'
    foreach ($container in $containers) {
        $metadata = docker inspect $container | ConvertFrom-Json
        Check ($metadata.Config.Labels.'com.docker.compose.project' -eq $ReuseProject) 'Unexpected cleanup container owner.'
        docker rm -f -v $container | Out-Null
        Check ($LASTEXITCODE -eq 0) 'Cannot remove isolated test container.'
    }
    foreach ($kind in @('network', 'volume')) {
        $resources = @(docker $kind ls -q --filter "label=com.docker.compose.project=$ReuseProject")
        Check ($LASTEXITCODE -eq 0) "Cannot inventory isolated test $kind resources."
        foreach ($resource in $resources) {
            $metadata = docker $kind inspect $resource | ConvertFrom-Json
            Check ($metadata.Labels.'com.docker.compose.project' -eq $ReuseProject) 'Unexpected cleanup resource owner.'
            docker $kind rm $resource | Out-Null
            Check ($LASTEXITCODE -eq 0) "Cannot remove isolated test $kind resource."
        }
    }
    $images = @(docker images --format '{{.Repository}}:{{.Tag}}' --filter "reference=$ReuseProject-*:test")
    Check ($LASTEXITCODE -eq 0) 'Cannot inventory isolated test images.'
    if ($images.Count -gt 0) {
        docker image rm @images | Out-Null
        Check ($LASTEXITCODE -eq 0) 'Cannot remove isolated test images.'
    }
    Remove-Item -LiteralPath "$privateDirectory/docker.env" -ErrorAction SilentlyContinue
}

function Check([bool]$Value, [string]$Message) {
    if (-not $Value) { throw $Message }
}

function Sql([string]$Database, [string]$Query) {
    $owner = docker inspect --format '{{index .Config.Labels "com.docker.compose.project"}}' $server
    Check ($LASTEXITCODE -eq 0 -and "$owner".Trim() -eq $ReuseProject) 'Refusing SQL outside the isolated project.'
    $encoded = [Convert]::ToBase64String($utf8.GetBytes($Query))
    $value = docker exec $server bash -c 'printf %s "$2" | base64 -d | SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -I -f 65001 -h -1 -W -d "$1"' bash $Database $encoded 2>&1
    Check ($LASTEXITCODE -eq 0) "Joint bill SQL assertion failed: $value"
    return ($value -join "`n").Trim()
}

function Api([string]$Path, [string]$Token, [string]$Method = 'GET', $Body = $null, [int]$Expected = 200, [string]$Key = '') {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), "$baseUrl$Path")
    $request.Headers.Add('X-Restaurant-Id', $restaurant)
    if ($Token) { $request.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $Token) }
    if ($Key) { $request.Headers.Add('Idempotency-Key', $Key) }
    if ($null -ne $Body) { $request.Content = [Net.Http.StringContent]::new(($Body | ConvertTo-Json -Depth 30 -Compress), $utf8, 'application/json') }
    try {
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        try {
            $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $checks.Add(@{ method = $Method; path = $Path; expected = $Expected; actual = [int]$response.StatusCode })
            Check ([int]$response.StatusCode -eq $Expected) "Unexpected HTTP $([int]$response.StatusCode) for $Method $Path. $text"
            return ($text | ConvertFrom-Json).result
        } finally { $response.Dispose() }
    } finally { $request.Dispose() }
}

function Order([string]$Session, [string]$Table, [string]$Item, [string]$Waiter) {
    return Api "/api/table-sessions/$Session/orders" $Waiter 'POST' @{ tableId = $Table; items = @(@{ itemId = $Item; quantity = 1; options = @() }) } 201 ([Guid]::NewGuid().ToString())
}

try {
    $cashier = (Api '/api/auth/login' '' 'POST' @{ email = 'cashier1@sen-viet.test'; password = $manifest.password }).accessToken
    $waiter = (Api '/api/auth/login' '' 'POST' @{ email = 'waiter1@sen-viet.test'; password = $manifest.password }).accessToken
    $manager = (Api '/api/auth/login' '' 'POST' @{ email = 'manager@sen-viet.test'; password = $manifest.password }).accessToken
    $probe = [BackendVerification.CashierRealtimeProbe]::new()
    $realtimeClients += $probe
    $null = $probe.Connect(($baseUrl.Replace('http://', 'ws://') + '/api/hubs/restaurant-staff'), $cashier).GetAwaiter().GetResult()
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ($probe.Messages.Count -eq 0 -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    Check (@($probe.Messages.ToArray() | Where-Object { $_ -eq '{}' }).Count -eq 1) 'Cashier hub handshake failed.'
    $register = (Api "/api/cash-registers?restaurantId=$restaurant&page=1&pageSize=20" $cashier).items | Select-Object -First 1
    $shift = Api "/api/cash-registers/$($register.cashRegisterId)/shifts/current" $cashier
    $t01 = $manifest.tables | Where-Object tableCode -eq 'T01'
    $t02 = $manifest.tables | Where-Object tableCode -eq 'T02'
    $first = Api "/api/table-sessions/tables/$($t01.tableId)/open" $waiter 'POST'
    $second = Api "/api/table-sessions/tables/$($t02.tableId)/open" $waiter 'POST'
    $item = (Api '/api/items?page=1&pageSize=100' $manager).items | Where-Object availability -eq 'Available' | Select-Object -First 1
    $firstOrder = Api "/api/table-sessions/$($first.tableSessionId)/orders" $waiter 'POST' @{
        tableId = $t01.tableId; items = @(@{ itemId = $item.itemId; quantity = 3; options = @() })
    } 201 ([Guid]::NewGuid().ToString())
    $null = Order $second.tableSessionId $t02.tableId $item.itemId $waiter
    $singleId = [Guid]::NewGuid().ToString()
    $single = Api "/api/table-sessions/$($first.tableSessionId)/checkout/prepare-at-counter" $cashier 'POST' $null 200 $singleId
    $billId = $single.bill.billId
    $checkoutId = $single.checkoutId
    $cancelPath = "/api/table-sessions/$($first.tableSessionId)/checkout/$checkoutId/cancel-bill"
    $null = Api $cancelPath $waiter 'POST' $null 403
    $recalled = Api "/api/table-sessions/$($first.tableSessionId)/checkout/$checkoutId/recall" $cashier 'POST'
    Check ($recalled.bill.billId -eq $billId -and $recalled.bill.status -eq 'Unpaid') 'Recall ended the invoice instead of retaining it.'
    $discount = Api "/api/bills/$billId/voucher" $cashier 'POST' @{ voucherCode = 'SENVIET2026' }
    Check ($discount.discountAmount -gt 0) 'Voucher was not reserved before cancellation.'
    $cancelled = Api $cancelPath $cashier 'POST'
    Check ($cancelled.status -eq 'Cancelled' -and $cancelled.billStatus -eq 'Cancelled' -and
        $cancelled.checkoutStatus -eq 'Released' -and $cancelled.canPreview -and $cancelled.canCreateJointBill -and
        $cancelled.orderingReopened -and $cancelled.billId -eq $billId) 'Single invoice did not return to preview.'
    $again = Api $cancelPath $cashier 'POST'
    Check ($again.billId -eq $billId -and $again.status -eq 'Cancelled') 'Cancellation replay changed invoice.'
    $null = Sql 'BillingDb' "IF (SELECT Status FROM dbo.Bill WHERE BillId='$billId') <> 'Cancelled' THROW 51000, 'Lost old bill audit', 1; IF EXISTS(SELECT 1 FROM dbo.VoucherRedemption WHERE BillId='$billId' AND Status='Reserved') THROW 51000, 'Voucher reservation leaked', 1; IF NOT EXISTS(SELECT 1 FROM dbo.BillCheckout WHERE CheckoutId='$checkoutId' AND ReleasedAt IS NOT NULL) THROW 51000, 'Billing reservation leaked', 1;"
    $afterOrder = Api "/api/table-sessions/$($first.tableSessionId)/orders/$($firstOrder.orderId)" $waiter
    Check ($afterOrder.status -eq $firstOrder.status -and $afterOrder.items[0].quantity -eq 3) 'Cancellation modified original order/serving history.'
    $body = @{ primarySessionId = $first.tableSessionId; tableSessionIds = @($first.tableSessionId, $second.tableSessionId); cashShiftId = $shift.cashShiftId; voucherCode = 'SENVIET2026' }
    $preview = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    Check ($preview.canCreate -and $preview.preview.sessions.Count -eq 2 -and $preview.preview.bill.discountAmount -gt 0) 'Released table or voucher cannot be reused in joint preview.'
    $body.previewToken = $preview.preview.previewToken
    $joint = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 ([Guid]::NewGuid().ToString())
    Check ($joint.billId -ne $billId -and $joint.status -eq 'Prepared' -and $joint.preview.sessions.Count -eq 2) 'New joint invoice did not include both sessions.'
    $replayAfterJoint = Api $cancelPath $cashier 'POST'
    Check ($replayAfterJoint.billId -eq $billId -and -not $replayAfterJoint.canPreview) 'Old cancellation replay touched the new group or advertised an available preview.'
    $null = Sql 'BillingDb' "IF (SELECT Status FROM dbo.Bill WHERE BillId='$($joint.billId)') <> 'Unpaid' THROW 51000, 'New bill damaged by old cancellation retry', 1; IF (SELECT COUNT(*) FROM dbo.BillCheckout WHERE JointBillId='$($joint.jointBillId)' AND ReleasedAt IS NULL) <> 2 THROW 51000, 'New joint reservation damaged', 1; IF NOT EXISTS(SELECT 1 FROM dbo.VoucherRedemption WHERE BillId='$($joint.billId)' AND Status='Reserved') THROW 51000, 'Voucher not reserved for new group', 1;"
    foreach ($action in @('bill_cancelling', 'bill_cancelled')) {
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        do {
            $found = @($probe.Messages.ToArray() | ForEach-Object { $_ | ConvertFrom-Json } |
                Where-Object { $_.type -eq 1 -and $_.target -eq 'CashierUpdated' } |
                ForEach-Object { $_.arguments[0] } | Where-Object {
                    $_.scope -eq 'billing' -and $_.action -eq $action -and $_.billId -eq $billId -and
                    $_.eventId -and $_.restaurantId -eq $restaurant -and $_.tableSessionId -eq $first.tableSessionId
                })
            if ($found.Count -eq 0) { Start-Sleep -Milliseconds 100 }
        } while ($found.Count -eq 0 -and [DateTime]::UtcNow -lt $deadline)
        Check ($found.Count -gt 0) "Missing committed $action on cashier hub."
        $realtimeChecks += @{ action = $action; billId = $billId; eventId = $found[0].eventId }
    }
    $null = Api "/api/restaurants/$restaurant/joint-bills/$($joint.jointBillId)/cancel" $cashier 'POST'
    Write-Host "Single bill cancellation passed: $($checks.Count) HTTP checks, voucher release/reuse, T01 + T02 joint invoice and live realtime."
} catch {
    $failure = $_.Exception.Message
    Write-Host "Single bill cancellation failed: $failure"
    throw
} finally {
    @{ project = $ReuseProject; baseUrl = $baseUrl; failure = $failure; httpChecks = $checks; realtimeChecks = $realtimeChecks } | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutputDirectory 'results.json') -Encoding utf8
    foreach ($probe in $realtimeClients) { $probe.Dispose() }
    $client.Dispose()
    if ($owned -and -not $KeepEnvironment) {
        Remove-OwnedTestEnvironment
    }
}
