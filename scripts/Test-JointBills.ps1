#requires -Version 7.0
[CmdletBinding()]
param([string]$ReuseProject = '', [string]$OutputDirectory = 'TestResults/JointBills', [switch]$KeepEnvironment)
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
    return Api "/api/table-sessions/$Session/orders" $Waiter 'POST' @{ tableId = $Table; items = @(@{ itemId = $Item; quantity = 3; options = @() }) } 201 ([Guid]::NewGuid().ToString())
}

try {
    $cashier = (Api '/api/auth/login' '' 'POST' @{ email = 'cashier1@sen-viet.test'; password = $manifest.password }).accessToken
    $socketUrl = $baseUrl.Replace('http://', 'ws://') + '/api/hubs/restaurant-staff'
    foreach ($machine in 1..2) {
        $probe = [BackendVerification.CashierRealtimeProbe]::new()
        $realtimeClients += $probe
        $null = $probe.Connect($socketUrl, $cashier).GetAwaiter().GetResult()
    }
    # Wait for both SignalR handshakes before changing any business data.
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (@($realtimeClients | Where-Object { $_.Messages.Count -eq 0 }).Count -gt 0 -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    foreach ($probe in $realtimeClients) {
        Check (@($probe.Messages.ToArray() | Where-Object { $_ -eq '{}' }).Count -eq 1) 'Cashier hub handshake failed.'
    }
    $waiter = (Api '/api/auth/login' '' 'POST' @{ email = 'waiter1@sen-viet.test'; password = $manifest.password }).accessToken
    $manager = (Api '/api/auth/login' '' 'POST' @{ email = 'manager@sen-viet.test'; password = $manifest.password }).accessToken
    $register = (Api "/api/cash-registers?restaurantId=$restaurant&page=1&pageSize=20" $cashier).items | Select-Object -First 1
    $shift = Api "/api/cash-registers/$($register.cashRegisterId)/shifts/current" $cashier
    $t06 = $manifest.tables | Where-Object tableCode -eq 'T06'
    $t03 = $manifest.tables | Where-Object tableCode -eq 'T03'
    $first = Api "/api/table-sessions/tables/$($t06.tableId)/open" $waiter 'POST'
    $second = Api "/api/table-sessions/tables/$($t03.tableId)/open" $waiter 'POST'
    $item = (Api '/api/items?page=1&pageSize=100' $manager).items | Where-Object availability -eq 'Available' | Select-Object -First 1
    $order = Order $first.tableSessionId $t06.tableId $item.itemId $waiter
    $body = @{ primarySessionId = $first.tableSessionId; tableSessionIds = @($first.tableSessionId, $second.tableSessionId, $second.tableSessionId); cashShiftId = $shift.cashShiftId }
    $before = Sql 'BillingDb' "SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.Bill;"
    $preview = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    Check (@($preview.preview.sessions).Count -eq 2) 'Merged/duplicate session counted twice.'
    Check ($before -eq (Sql 'BillingDb' "SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.Bill;")) 'Preview created an invoice.'
    $null = Api "/api/restaurants/$restaurant/joint-bills/preview" $waiter 'POST' $body 403
    $body.previewToken = $preview.preview.previewToken
    $null = Order $first.tableSessionId $t06.tableId $item.itemId $waiter
    $stale = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 409 ([Guid]::NewGuid().ToString())
    Check ($stale.code -eq 'PreviewChanged' -and $stale.preview.bill.totalAmount -gt $preview.preview.bill.totalAmount) 'Stale quote did not return updated figures.'
    $body.previewToken = $stale.preview.previewToken
    $key = [Guid]::NewGuid().ToString()
    $created = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 $key
    $again = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 $key
    Check ($again.billId -eq $created.billId) 'Retry created another invoice.'
    Check ($created.preview.bill.items[0].sourceTableCode -eq 'T06') 'Primary table items must appear first.'
    $null = Api "/api/table-sessions/$($first.tableSessionId)/orders" $waiter 'POST' @{ tableId = $t06.tableId; items = @(@{ itemId = $item.itemId; quantity = 1; options = @() }) } 409 ([Guid]::NewGuid().ToString())
    $board = Api "/api/restaurants/$restaurant/payment-requests/incoming?page=1&pageSize=100" $cashier
    $row = @($board.items | Where-Object jointBillId -eq $created.jointBillId)
    Check ($row.Count -eq 1 -and $row[0].tables.Count -eq 2 -and $row[0].tableSessionIds.Count -eq 2) 'Cashier board lost or duplicated the grouped tables.'
    $path = "/api/restaurants/$restaurant/joint-bills/$($created.jointBillId)"
    $null = Api "$path/print" $cashier 'POST'
    $voucherFailure = Api "/api/bills/$($created.billId)/voucher" $cashier 'POST' @{ voucherCode = 'SENVIET2026' } 409
    Check ($voucherFailure.status -eq 'RecallRequired') 'Printed totals changed without recalling the slip.'
    $null = Api "$path/recall" $cashier 'POST'
    $discount = Api "/api/bills/$($created.billId)/voucher" $cashier 'POST' @{ voucherCode = 'SENVIET2026' }
    Check ($discount.discountAmount -ge 50000) 'Voucher was not applied to the combined bill.'
    $afterVoucher = Api $path $cashier
    Check ($afterVoucher.billId -eq $created.billId) 'Recall changed the invoice identity.'
    $sum = ($afterVoucher.preview.sessions | Measure-Object totalAmount -Sum).Sum
    Check ([decimal]$sum -eq [decimal]$afterVoucher.preview.bill.totalAmount) 'Per-session allocations do not add up.'
    # The board assertions run against SQL Server through Gateway, not SQLite
    # (the existing board query uses SQL Server APPLY).
    # Also prove that cancellation remains retryable after Customer is unavailable.
    $customerContainer = "$ReuseProject-customer-1"
    $customerOwner = docker inspect --format '{{index .Config.Labels "com.docker.compose.project"}}' $customerContainer
    Check ($LASTEXITCODE -eq 0 -and "$customerOwner".Trim() -eq $ReuseProject) 'Unexpected Customer test container owner.'
    docker stop $customerContainer | Out-Null
    Check ($LASTEXITCODE -eq 0) 'Cannot stop isolated Customer service.'
    try {
        $null = Api "$path/cancel" $cashier 'POST' $null 503
        $null = Sql 'BillingDb' "IF NOT EXISTS(SELECT 1 FROM dbo.JointBill WHERE JointBillId='$($created.jointBillId)' AND Status='Cancelling') THROW 51000, 'Lost cancellation recovery state', 1;"
    } finally {
        docker start $customerContainer | Out-Null
        $customerReady = $false
        for ($attempt = 0; $attempt -lt 15; $attempt++) {
            try {
                $probe = Invoke-RestMethod "$baseUrl/api/customers/by-phone/0901234567" -Headers @{
                    Authorization = "Bearer $manager"
                    'X-Restaurant-Id' = $restaurant
                } -TimeoutSec 5
                if ($probe.isSuccess) { $customerReady = $true; break }
            } catch {
                # Wait for an actual Customer request through Gateway, not merely a running process.
            }
            Start-Sleep -Seconds 2
        }
        Check $customerReady 'Customer API did not recover.'
    }
    $cancelledGroupId = $created.jointBillId
    $cancelledBillId = $created.billId
    $cancelled = Api "$path/cancel" $cashier 'POST'
    Check ($cancelled.status -eq 'Cancelled') 'Cancel did not complete for the group.'
    $null = Sql 'BillingDb' "IF (SELECT Status FROM dbo.Bill WHERE BillId='$($created.billId)') <> 'Cancelled' THROW 51000, 'Cancelled bill audit missing', 1; IF EXISTS(SELECT 1 FROM dbo.BillCheckout WHERE JointBillId='$($created.jointBillId)' AND ReleasedAt IS NULL) THROW 51000, 'Session not released', 1;"
    $null = Order $first.tableSessionId $t06.tableId $item.itemId $waiter
    $body.Remove('previewToken')
    $body.phoneNumber = '0901234567'
    $preview = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    $body.previewToken = $preview.preview.previewToken
    $body.confirmLoyaltyCustomer = $true
    $created = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 ([Guid]::NewGuid().ToString())
    $path = "/api/restaurants/$restaurant/joint-bills/$($created.jointBillId)"
    $null = Api "$path/print" $cashier 'POST'
    $total = [decimal]$created.preview.bill.totalAmount
    $cashBody = @{ checkoutId = $created.checkoutId; cashShiftId = $shift.cashShiftId; cashReceived = $total + 50000 }
    $cashKey = [Guid]::NewGuid().ToString()
    # A real SQL failure closing the first session must not roll back payment or block the second session.
    $null = Sql 'RestaurantDb' "ALTER TABLE dbo.TableSession WITH CHECK ADD CONSTRAINT CK_TestJointCloseFailure CHECK (TableSessionId <> '$($first.tableSessionId)' OR Status <> 'Closed');"
    $paid = Api "/api/bills/$($created.billId)/payments/cash" $cashier 'POST' $cashBody 201 $cashKey
    $paidAgain = Api "/api/bills/$($created.billId)/payments/cash" $cashier 'POST' $cashBody 200 $cashKey
    Check ($paid.paymentId -eq $paidAgain.paymentId -and [decimal]$paid.changeAmount -eq 50000) 'Cash retry or change amount failed.'
    $paidBoard = Api "/api/restaurants/$restaurant/payment-requests/paid?page=1&pageSize=100" $cashier
    $paidRows = @($paidBoard.items | Where-Object jointBillId -eq $created.jointBillId)
    Check ($paidRows.Count -eq 1 -and $paidRows[0].tableSessionIds.Count -eq 2) 'Paid board duplicated or lost the group.'
    $incomingAfter = Api "/api/restaurants/$restaurant/payment-requests/incoming?page=1&pageSize=100" $cashier
    Check (@($incomingAfter.items | Where-Object jointBillId -eq $created.jointBillId).Count -eq 0) 'Paid group remains in incoming board.'
    $null = Api "$path/recall" $cashier 'POST' $null 409
    $null = Api "$path/cancel" $cashier 'POST' $null 409
    $null = Sql 'BillingDb' "IF (SELECT COUNT(*) FROM dbo.Payment WHERE BillId='$($created.billId)' AND Status='Paid') <> 1 THROW 51000, 'Duplicate payment', 1; IF (SELECT COUNT(*) FROM dbo.CashMovement WHERE PaymentId='$($paid.paymentId)') <> 1 THROW 51000, 'Duplicate cash ledger', 1; IF (SELECT COUNT(*) FROM dbo.BillCheckout WHERE BillId='$($created.billId)' AND Status='Paid') <> 2 THROW 51000, 'Not all checkouts paid', 1;"
    $secondClosed = $false
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        $state = Sql 'RestaurantDb' "SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.TableSession WHERE TableSessionId='$($second.tableSessionId)' AND Status='Closed' AND ClosedAt IS NOT NULL;"
        if ($state -eq '1') { $secondClosed = $true; break }
        Start-Sleep -Seconds 1
    }
    Check $secondClosed 'Failure closing one session blocked closure of the other, empty session.'
    $restaurantContainer = "$ReuseProject-restaurant-1"
    $metadata = docker inspect $restaurantContainer | ConvertFrom-Json
    Check ($metadata.Config.Labels.'com.docker.compose.project' -eq $ReuseProject) 'Unexpected Restaurant test container owner.'
    docker restart $restaurantContainer | Out-Null
    Check ($LASTEXITCODE -eq 0) 'Cannot restart the isolated Restaurant service for retry verification.'

    $null = Sql 'RestaurantDb' "IF NOT EXISTS(SELECT 1 FROM dbo.TableSession WHERE TableSessionId='$($first.tableSessionId)' AND Status='Open') THROW 51000, 'Failure fixture did not leave first session retryable', 1; ALTER TABLE dbo.TableSession DROP CONSTRAINT CK_TestJointCloseFailure;"
    $allClosed = $false
    for ($attempt = 0; $attempt -lt 25; $attempt++) {
        $state = Sql 'RestaurantDb' "SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.TableSession WHERE TableSessionId IN ('$($first.tableSessionId)','$($second.tableSessionId)') AND Status='Closed' AND ClosedAt IS NOT NULL;"
        if ($state -eq '2') { $allClosed = $true; break }
        Start-Sleep -Seconds 1
    }
    Check $allClosed 'Background worker did not retry closing the remaining paid session.'
    $serviceTables = Api "/api/tables/service?restaurantId=$restaurant&page=1&pageSize=100" $cashier
    $freed = @($serviceTables.items | Where-Object { $_.tableId -in @($t06.tableId, $t03.tableId) })
    Check ($freed.Count -eq 2 -and @($freed | Where-Object { $_.openSessionIds.Count -ne 0 }).Count -eq 0) 'Cashier table API still shows paid tables occupied.'
    $reopened = Api "/api/table-sessions/tables/$($t03.tableId)/open" $waiter 'POST'
    Check ($reopened.tableSessionId -ne $second.tableSessionId) 'Opening a freed table reused the closed serving session.'
    $null = Api "/api/bills/$($created.billId)/payments/cash" $cashier 'POST' $cashBody 200 $cashKey
    $null = Sql 'RestaurantDb' "IF NOT EXISTS(SELECT 1 FROM dbo.TableSession WHERE TableSessionId='$($reopened.tableSessionId)' AND Status='Open') THROW 51000, 'Payment replay closed a new serving session', 1;"

    $null = Sql 'RestaurantDb' "IF EXISTS(SELECT 1 FROM dbo.SessionTable WHERE TableSessionId IN ('$($first.tableSessionId)','$($second.tableSessionId)') AND ReleasedAt IS NULL) THROW 51000, 'A table remains occupied after paid closure', 1;"

    $earned = $false
    for ($attempt = 0; $attempt -lt 10; $attempt++) {
        $count = Sql 'CustomerDb' "SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.LoyaltyEntry WHERE BillRef='$($created.billId)' AND Type='Earn';"
        if ($count -eq '1') { $earned = $true; break }
        Start-Sleep -Seconds 2
    }
    Check $earned 'Loyalty did not post exactly once for the shared bill.'
    foreach ($machine in 0..1) {
        foreach ($expected in @(
            @{ action = 'order_created'; orderId = $order.orderId; status = 'Confirmed' },
            @{ action = 'joint_bill_created'; jointBillId = $cancelledGroupId; status = 'Prepared' },
            @{ action = 'joint_bill_printed'; jointBillId = $cancelledGroupId; status = 'Printed' },
            @{ action = 'joint_bill_recalled'; jointBillId = $cancelledGroupId; status = 'Prepared' },
            @{ action = 'joint_bill_cancelled'; jointBillId = $cancelledGroupId; status = 'Cancelled' },
            @{ action = 'joint_bill_paid'; jointBillId = $created.jointBillId; status = 'Paid' },
            @{ action = 'table_session_closed'; tableSessionId = $first.tableSessionId; status = 'Closed' },
            @{ action = 'table_session_closed'; tableSessionId = $second.tableSessionId; status = 'Closed' }
        )) {
            $deadline = [DateTime]::UtcNow.AddSeconds(20)
            $found = @()
            do {
                $frames = @($realtimeClients[$machine].Messages.ToArray() | ForEach-Object { $_ | ConvertFrom-Json })
                $found = @($frames | Where-Object { $_.type -eq 1 -and $_.target -eq 'CashierUpdated' } |
                    ForEach-Object { $_.arguments[0] } | Where-Object {
                        $_.eventId -and $_.restaurantId -eq $restaurant -and $_.action -eq $expected.action -and
                        $_.status -eq $expected.status -and
                        (($expected.orderId -and $_.orderId -eq $expected.orderId) -or
                         ($expected.jointBillId -and $_.jointBillId -eq $expected.jointBillId) -or
                         ($expected.tableSessionId -and $_.tableSessionId -eq $expected.tableSessionId))
                    })
                if ($found.Count -eq 0) { Start-Sleep -Milliseconds 200 }
            } while ($found.Count -eq 0 -and [DateTime]::UtcNow -lt $deadline)
            Check ($found.Count -gt 0) "Cashier machine $machine missed committed $($expected.action)."
            $event = $found[0]
            if ($expected.jointBillId) {
                Check ($event.billId -and $event.tableSessionIds.Count -eq 2 -and
                    $event.tableSessionIds -contains $first.tableSessionId -and
                    $event.tableSessionIds -contains $second.tableSessionId) 'Realtime lost joint bill membership.'
            } elseif ($expected.tableSessionId) {
                Check ($event.tableIds.Count -gt 0 -and $event.status -eq 'Closed') 'Closure event lost physical table IDs.'
            } else {
                Check ($event.tableSessionId -eq $first.tableSessionId) 'Order realtime has wrong serving session.'
            }
            $realtimeChecks += @{ machine = $machine; action = $event.action; status = $event.status; eventId = $event.eventId }
        }
    }
    Write-Host "Realtime passed: $($realtimeChecks.Count) committed events verified across two live cashier WebSockets."
    Write-Host "Joint bills passed: $($checks.Count) HTTP checks and real SQL invariants."
} catch {
    $failure = $_.Exception.Message
    Write-Host "Joint bill checks failed: $failure"
    throw
} finally {
    @{ project = $ReuseProject; baseUrl = $baseUrl; failure = $failure; httpChecks = $checks; realtimeChecks = $realtimeChecks } | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutputDirectory 'results.json') -Encoding utf8
    foreach ($probe in $realtimeClients) { $probe.Dispose() }
    $client.Dispose()
    if ($owned -and -not $KeepEnvironment) {
        $owner = docker inspect --format '{{index .Config.Labels "com.docker.compose.project"}}' $server
        if ($LASTEXITCODE -eq 0 -and "$owner".Trim() -eq $ReuseProject) {
            docker compose -p $ReuseProject --env-file "$privateDirectory/docker.env" -f (Join-Path $root 'compose.yaml') -f "$privateDirectory/compose.demo.yaml" down --volumes --remove-orphans *> (Join-Path $privateDirectory 'joint-cleanup.log')
            Remove-Item -LiteralPath "$privateDirectory/docker.env" -ErrorAction SilentlyContinue
        }
    }
}
