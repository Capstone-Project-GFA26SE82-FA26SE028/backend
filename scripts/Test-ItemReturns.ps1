#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReuseProject,
    [switch]$VerifyRemake,
    [string]$OutputDirectory = 'TestResults/ItemReturns/Docker'
)
$ErrorActionPreference = 'Stop'
if ($ReuseProject -notmatch '^demo-seed-[a-f0-9]{10}$') { throw 'An isolated demo test project is required.' }
$root = Split-Path $PSScriptRoot -Parent
$privateDirectory = Join-Path ([IO.Path]::GetTempPath()) $ReuseProject
$server = "$ReuseProject-sqlserver-1"
$manifest = Get-Content (Join-Path $root 'docker/sql/seed/demo-manifest.json') -Raw | ConvertFrom-Json
$restaurant = $manifest.restaurantId
$owner = docker inspect --format '{{index .Config.Labels "com.docker.compose.project"}}' "$ReuseProject-gateway-1"
if ($LASTEXITCODE -ne 0 -or "$owner".Trim() -ne $ReuseProject) { throw 'Unexpected test Gateway owner.' }
$port = docker port "$ReuseProject-gateway-1" 5000/tcp
if ($LASTEXITCODE -ne 0) { throw 'Isolated gateway is unavailable.' }
$baseUrl = 'http://127.0.0.1:' + (($port | Select-Object -First 1) -replace '^.*:', '')
$utf8 = [Text.UTF8Encoding]::new($false)
$client = [Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(60)
$checks = [Collections.Generic.List[object]]::new()
$failure = $null
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force

# Reuse the existing HTTP entry point and project-ownership SQL guard, without executing its test body.
$tokens = $null
$errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'Test-JointBills.ps1'), [ref]$tokens, [ref]$errors)
foreach ($name in @('Check', 'Sql', 'Api')) {
    $definition = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true)
    Invoke-Expression $definition.Extent.Text
}

try {
    $cashier = (Api '/api/auth/login' '' 'POST' @{ email = 'cashier1@sen-viet.test'; password = $manifest.password }).accessToken
    $waiter = (Api '/api/auth/login' '' 'POST' @{ email = 'waiter1@sen-viet.test'; password = $manifest.password }).accessToken
    $kitchen = (Api '/api/auth/login' '' 'POST' @{ email = 'kitchen2@sen-viet.test'; password = $manifest.password }).accessToken
    $manager = (Api '/api/auth/login' '' 'POST' @{ email = 'manager@sen-viet.test'; password = $manifest.password }).accessToken
    $table = $manifest.tables | Where-Object tableCode -eq 'T06'
    $session = Api "/api/table-sessions/tables/$($table.tableId)/open" $waiter 'POST'
    $item = (Api '/api/items?page=1&pageSize=100' $manager).items | Where-Object itemCode -eq 'DRK-04' | Select-Object -First 1
    Check ($null -ne $item) 'The synthetic Coca item is missing.'
    $register = (Api "/api/cash-registers?restaurantId=$restaurant&page=1&pageSize=20" $cashier).items | Select-Object -First 1
    $shift = Api "/api/cash-registers/$($register.cashRegisterId)/shifts/current" $cashier
    $order = Api "/api/table-sessions/$($session.tableSessionId)/orders" $waiter 'POST' @{
        tableId = $table.tableId; items = @(@{ itemId = $item.itemId; quantity = 10; options = @() })
    } 201 ([Guid]::NewGuid().ToString())
    $line = $order.items | Select-Object -First 1
    $task = (Api "/api/kitchen-tasks?orderId=$($order.orderId)&page=1&pageSize=100" $kitchen).items | Select-Object -First 1
    Check ($task.status -eq 'Pending') 'Expected a pending beverage task.'
    $task = Api "/api/kitchen-tasks/$($task.kitchenTaskId)/status" $kitchen 'PATCH' @{ status = 'Cooking'; version = $task.version }
    $task = Api "/api/kitchen-tasks/$($task.kitchenTaskId)" $kitchen
    $null = Api "/api/kitchen-tasks/$($task.kitchenTaskId)/status" $kitchen 'PATCH' @{ status = 'Ready'; version = $task.version }
    if ($VerifyRemake) {
        $task = Api "/api/kitchen-tasks/$($task.kitchenTaskId)/remake" $kitchen 'POST' @{ reason = 'Verify historical wasted batch is not restocked' }
        $task = Api "/api/kitchen-tasks/$($task.kitchenTaskId)" $kitchen
        $task = Api "/api/kitchen-tasks/$($task.kitchenTaskId)/status" $kitchen 'PATCH' @{ status = 'Cooking'; version = $task.version }
        $task = Api "/api/kitchen-tasks/$($task.kitchenTaskId)" $kitchen
        $null = Api "/api/kitchen-tasks/$($task.kitchenTaskId)/status" $kitchen 'PATCH' @{ status = 'Ready'; version = $task.version }
    }
    $body = @{
        primarySessionId = $session.tableSessionId; tableSessionIds = @($session.tableSessionId); cashShiftId = $shift.cashShiftId
        returns = @(@{ orderItemId = $line.orderItemId; quantity = 2; kind = 'Unused'; reason = 'Two unused cans' })
    }
    $movementCount = Sql 'InventoryDb' 'SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.StockMovement;'
    $preview = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    $returned = $preview.preview.items | Where-Object orderItemId -eq $line.orderItemId
    Check ($returned.quantity -eq 10 -and $returned.returnedQuantity -eq 2 -and $returned.billableQuantity -eq 8) 'Preview quantities differ from 10 - 2 = 8.'
    Check ($movementCount -eq (Sql 'InventoryDb' 'SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.StockMovement;')) 'Preview wrote inventory movements.'
    $body.previewToken = $preview.preview.previewToken
    $key = [Guid]::NewGuid().ToString()
    $bill = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 $key
    $detail = Api "/api/bills/$($bill.billId)" $cashier
    $detailLine = $detail.items | Where-Object orderItemRef -eq $line.orderItemId
    Check ($detailLine.quantity -eq 8 -and $detailLine.item.returnedQuantity -eq 2) 'Bill detail lost the return snapshot at Gateway.'
    $path = "/api/restaurants/$restaurant/joint-bills/$($bill.jointBillId)"
    $null = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 $key
    $null = Sql 'BillingDb' "IF NOT EXISTS(SELECT 1 FROM dbo.BillLine WHERE BillId='$($bill.billId)' AND OrderItemRef='$($line.orderItemId)' AND Quantity=8 AND JSON_VALUE(ItemSnapshot,'$.ReturnedQuantity')='2') THROW 51000, 'Net quantity or return audit missing', 1;"
    $null = Sql 'InventoryDb' "IF (SELECT SUM(QuantityChange) FROM dbo.StockMovement WHERE StockIssueId='$($bill.billId)' AND MovementType='BillItemReturn') <> 2 THROW 51000, 'Two cans were not restored exactly once', 1;"
    $null = Sql 'BillingDb' "IF EXISTS(SELECT 1 FROM dbo.BillLine l WHERE l.BillId='$($bill.billId)' AND l.OrderItemRef='$($line.orderItemId)' AND l.CogsSnapshot <> ROUND((SELECT SUM(k.CookingCostSnapshot) FROM OrderingDb.dbo.KitchenTask k WHERE k.OrderItemId=l.OrderItemRef AND k.CookingAt IS NOT NULL) - (SELECT SUM(m.CookingCostSnapshot) FROM InventoryDb.dbo.StockMovement m WHERE m.StockIssueId=l.BillId AND m.OrderItemRef=l.OrderItemRef),2)) THROW 51000, 'Historical waste or verified returned cost was lost', 1;"
    $null = Api "/api/kitchen-tasks/$($task.kitchenTaskId)/remake" $kitchen 'POST' @{ reason = 'Must not alter frozen stock proof' } 409
    $null = Api "$path/print" $cashier 'POST'
    $recalled = Api "$path/recall" $cashier 'POST'
    Check (-not $recalled.canEditReturns) 'Recall unlocked return quantities.'
    $body.returns[0].quantity = 3
    $null = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 409 $key
    $cancelled = Api "$path/cancel" $cashier 'POST'
    $null = Api "$path/cancel" $cashier 'POST'
    Check ($cancelled.status -eq 'Cancelled') 'Cancellation did not release the bill.'
    $null = Sql 'InventoryDb' "IF (SELECT SUM(QuantityChange) FROM dbo.StockMovement WHERE OrderItemRef='$($line.orderItemId)' AND MovementType IN ('BillItemReturn','ReverseBillItemReturn')) <> 0 THROW 51000, 'Return reversal was duplicated or missing', 1;"
    $body.Remove('previewToken')
    $preview = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    $body.previewToken = $preview.preview.previewToken
    $second = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 ([Guid]::NewGuid().ToString())
    Check (($second.preview.bill.items | Where-Object orderItemRef -eq $line.orderItemId).quantity -eq 7) 'Recreated invoice did not charge seven cans.'
    $null = Sql 'InventoryDb' "IF (SELECT SUM(QuantityChange) FROM dbo.StockMovement WHERE OrderItemRef='$($line.orderItemId)' AND MovementType IN ('BillItemReturn','ReverseBillItemReturn')) <> 3 THROW 51000, 'Reissue added stock twice', 1;"
    $null = Api "/api/restaurants/$restaurant/joint-bills/$($second.jointBillId)/print" $cashier 'POST'
    $cashKey = [Guid]::NewGuid().ToString()
    $cash = @{ checkoutId = $second.checkoutId; cashShiftId = $shift.cashShiftId; cashReceived = $second.preview.bill.totalAmount }
    $null = Api "/api/bills/$($second.billId)/payments/cash" $cashier 'POST' $cash 201 $cashKey
    $null = Api "/api/bills/$($second.billId)/payments/cash" $cashier 'POST' $cash 200 $cashKey
    $null = Api "/api/restaurants/$restaurant/joint-bills/$($second.jointBillId)/cancel" $cashier 'POST' $null 409
    $session = Api "/api/table-sessions/tables/$($table.tableId)/open" $waiter 'POST'
    $order = Api "/api/table-sessions/$($session.tableSessionId)/orders" $waiter 'POST' @{
        tableId = $table.tableId; items = @(@{ itemId = $item.itemId; quantity = 10; options = @() })
    } 201 ([Guid]::NewGuid().ToString())
    $line = $order.items | Select-Object -First 1
    $body = @{
        primarySessionId = $session.tableSessionId; tableSessionIds = @($session.tableSessionId); cashShiftId = $shift.cashShiftId
        returns = @(@{ orderItemId = $line.orderItemId; quantity = 2; kind = 'NotServed' })
    }
    $preview = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    $body.previewToken = $preview.preview.previewToken
    $unserved = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 ([Guid]::NewGuid().ToString())
    Check (($unserved.preview.bill.items | Where-Object orderItemRef -eq $line.orderItemId).quantity -eq 8) 'Cashier cannot remove an unserved quantity.'
    $null = Sql 'InventoryDb' "IF EXISTS(SELECT 1 FROM dbo.StockMovement WHERE StockIssueId='$($unserved.billId)') THROW 51000, 'Unissued items invented warehouse stock', 1;"
    $null = Api "/api/restaurants/$restaurant/joint-bills/$($unserved.jointBillId)/cancel" $cashier 'POST'
    $body.returns[0].kind = 'Unused'
    $body.Remove('previewToken')
    $preview = Api "/api/restaurants/$restaurant/joint-bills/preview" $cashier 'POST' $body
    $body.previewToken = $preview.preview.previewToken
    $withoutIssue = Api "/api/restaurants/$restaurant/joint-bills" $cashier 'POST' $body 200 ([Guid]::NewGuid().ToString())
    Check (($withoutIssue.preview.bill.items | Where-Object orderItemRef -eq $line.orderItemId).item.stockReturnStatus -eq 'NotRestocked') 'Missing inventory proof must not prevent correcting the bill or invent stock.'
    $null = Api "/api/restaurants/$restaurant/joint-bills/$($withoutIssue.jointBillId)/cancel" $cashier 'POST'
    $day = [DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(7)).Date
    $from = $day.ToString('yyyy-MM-dd')
    $to = $day.AddDays(1).ToString('yyyy-MM-dd')
    $report = Api "/api/restaurants/$restaurant/reports/dishes?from=$from&to=$to" $manager
    Check $report.quantityComplete 'Returned dish quantities are incomplete in the actual report.'
    Check (@($report.items | Where-Object { $_.costState -ne 'Complete' }).Count -eq 0) 'Actual report lost returned or wasted cooking cost.'
    $report | ConvertTo-Json -Depth 40 | Set-Content (Join-Path $OutputDirectory 'dishes.json') -Encoding utf8
    Write-Host "Item returns passed: $($checks.Count) HTTP checks, real inventory and billing invariants."
} catch {
    $failure = $_.ToString()
    throw
} finally {
    @{ project = $ReuseProject; baseUrl = $baseUrl; failure = $failure; httpChecks = $checks } |
        ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutputDirectory 'results.json') -Encoding utf8
    $client.Dispose()
}
