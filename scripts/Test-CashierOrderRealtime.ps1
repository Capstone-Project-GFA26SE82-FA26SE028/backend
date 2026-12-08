#requires -Version 7.0
[CmdletBinding()]
param([string]$ReuseProject = '', [string]$OutputDirectory = 'TestResults/CashierOrderRealtime')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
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
if (-not ('BackendVerification.CashierRealtimeProbe' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'helpers/CashierRealtimeProbe.cs')
}
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force

function Check([bool]$Value, [string]$Message) {
    if (-not $Value) { throw $Message }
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

function Wait-Event($Probe, [string]$Action, [string]$OrderId) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $found = @($Probe.Messages.ToArray() | ForEach-Object { $_ | ConvertFrom-Json } |
            Where-Object { $_.type -eq 1 -and $_.target -eq 'CashierUpdated' } |
            ForEach-Object { $_.arguments[0] } |
            Where-Object { $_.eventId -and $_.restaurantId -eq $restaurant -and $_.action -eq $Action -and $_.orderId -eq $OrderId })
        if ($found.Count -gt 0) { return $found[0] }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing committed $Action for guest order."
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
    Check (@($probe.Messages.ToArray() | Where-Object { $_ -eq '{}' }).Count -eq 1) 'Hub handshake failed.'
    $table = $manifest.tables | Where-Object tableCode -eq 'T05'
    $session = (Api "/api/table-sessions/tables/$($table.tableId)/open" $waiter 'POST').tableSessionId
    $null = Api "/api/table-sessions/$session/guest-access/join" '' 'POST' @{ phoneOrCode = '123' }
    $cart = Api "/api/table-sessions/$session/carts" '' 'POST'
    $item = (Api '/api/items?page=1&pageSize=100' $manager).items | Where-Object availability -eq 'Available' | Select-Object -First 1
    $cart = Api "/api/table-sessions/$session/carts/$($cart.cartId)" '' 'PUT' @{
        version = $cart.version; items = @(@{ itemId = $item.itemId; quantity = 2; options = @() })
    }
    $order = Api "/api/table-sessions/$session/orders" '' 'POST' @{ cartId = $cart.cartId; cartVersion = $cart.version } 201 ([Guid]::NewGuid().ToString())
    Check ($order.status -eq 'PendingConfirmation') 'Guest order was charged without staff approval.'
    $event = Wait-Event $probe 'order_created' $order.orderId
    Check ($event.status -eq 'PendingConfirmation' -and $event.tableSessionId -eq $session) 'Pending event has wrong state.'
    $register = (Api "/api/cash-registers?restaurantId=$restaurant&page=1&pageSize=20" $cashier).items | Select-Object -First 1
    $shift = Api "/api/cash-registers/$($register.cashRegisterId)/shifts/current" $cashier
    $body = @{ primarySessionId = $session; tableSessionIds = @($session); cashShiftId = $shift.cashShiftId }
    $preview = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    Check (-not $preview.canCreate -and $preview.code -eq 'PendingOrders' -and $preview.preview.pendingOrderCount -eq 1) 'Pending-only preview was not returned.'
    Check ($preview.preview.bill.totalAmount -eq 0 -and $preview.preview.bill.items.Count -eq 0) 'Pending items entered payable totals.'
    $pending = @($preview.preview.items | Where-Object { -not $_.isBillable })
    Check ($pending.Count -eq 1 -and $null -eq $pending[0].billableLineTotal -and $pending[0].sourceTableCode -eq 'T05') 'Pending row lost status/table.'
    $body.previewToken = $preview.preview.previewToken
    $confirmed = Api "/api/table-sessions/$session/orders/$($order.orderId)/confirm" $waiter 'POST' @{ version = $order.version }
    $event = Wait-Event $probe 'order_confirmed' $order.orderId
    Check ($event.status -eq 'Confirmed') 'Missing confirmed state.'
    $changed = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 409 ([Guid]::NewGuid().ToString())
    Check ($changed.code -eq 'PreviewChanged' -and $changed.preview.bill.totalAmount -gt 0) 'Confirmation did not invalidate pending preview.'
    $null = Api "/api/table-sessions/$session/cancellation-requests/staff" $waiter 'POST' @{
        orderItemId = $confirmed.items[0].orderItemId; quantity = 1; reason = 'Realtime verification'
    } 201 ([Guid]::NewGuid().ToString())
    $event = Wait-Event $probe 'item_cancelled' $order.orderId
    $body.Remove('previewToken')
    $after = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    Check ($after.canCreate -and $after.preview.items[0].quantity -eq 1 -and $after.preview.bill.totalAmount -lt $changed.preview.bill.totalAmount) 'Cancellation did not reduce preview.'
    Write-Host "Guest order realtime passed: $($checks.Count) HTTP checks, pending-only preview, confirmation, cancellation and stale-token rejection."
} catch {
    $failure = $_.Exception.Message
    throw
} finally {
    @{ project = $ReuseProject; failure = $failure; httpChecks = $checks } | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutputDirectory 'results.json') -Encoding utf8
    foreach ($probe in $realtimeClients) { $probe.Dispose() }
    $client.Dispose()
}
