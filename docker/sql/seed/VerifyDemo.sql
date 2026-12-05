SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @restaurant uniqueidentifier = '20000000-0000-0000-0000-000000000001';
IF (SELECT COUNT(*) FROM RestaurantDb.dbo.Restaurant) <> 1
    OR NOT EXISTS (SELECT 1 FROM RestaurantDb.dbo.Restaurant WHERE RestaurantId=@restaurant AND RestaurantName=N'Sen Việt')
    THROW 51000, 'Demo must contain exactly one Sen Viet restaurant.', 1;

-- SQL Server checks PK, FK, UNIQUE, NOT NULL and CHECK constraints during initialization.
-- These additional checks cover references intentionally separated by microservice databases.
IF EXISTS (SELECT 1 FROM RestaurantDb.dbo.RestaurantStaff s LEFT JOIN IdentityDb.dbo.[User] u ON u.UserId=s.UserIdRef WHERE u.UserId IS NULL OR u.RestaurantId<>s.RestaurantId)
    THROW 51001, 'Invalid staff assignment.', 1;
IF EXISTS (SELECT 1 FROM CatalogDb.dbo.RecipeIngredient r LEFT JOIN InventoryDb.dbo.Ingredient i ON i.IngredientId=r.IngredientRef LEFT JOIN InventoryDb.dbo.Unit u ON u.UnitId=r.UnitRef WHERE i.IngredientId IS NULL OR u.UnitId IS NULL OR i.RestaurantId<>r.RestaurantId OR u.RestaurantId<>r.RestaurantId)
    THROW 51002, 'Invalid recipe ingredient or unit scope.', 1;
IF EXISTS (SELECT 1 FROM InventoryDb.dbo.Ingredient i OUTER APPLY (SELECT SUM(m.QuantityChange) balance FROM InventoryDb.dbo.StockMovement m WHERE m.IngredientId=i.IngredientId) m WHERE i.StockQuantity<>COALESCE(m.balance,0) OR i.StockQuantity<0)
    THROW 51003, 'Ingredient stock does not reconcile with movements.', 1;
IF EXISTS (SELECT 1 FROM InventoryDb.dbo.GoodsReceiptItem r OUTER APPLY (SELECT SUM(m.QuantityChange) delta FROM InventoryDb.dbo.StockMovement m WHERE m.GoodsReceiptItemId=r.GoodsReceiptItemId AND m.MovementType<>'Receipt') m WHERE r.ReceivedQuantity+COALESCE(m.delta,0)<0 OR r.PurchaseAmount IS NULL OR r.PurchaseAmount<0 OR r.InputQuantity*r.ConversionFactorSnapshot<>r.ReceivedQuantity)
    THROW 51004, 'Lot quantity, cost or unit conversion is inconsistent.', 1;
IF EXISTS (SELECT 1 FROM OrderingDb.dbo.OrderItem o LEFT JOIN CatalogDb.dbo.Item i ON i.ItemId=o.ItemRef WHERE i.ItemId IS NULL OR o.RestaurantId<>i.RestaurantRef)
    THROW 51005, 'Order item catalog reference is invalid.', 1;
IF EXISTS (SELECT 1 FROM BillingDb.dbo.Bill b OUTER APPLY (SELECT SUM(l.Quantity*l.UnitPriceSnapshot) sub,SUM(l.DiscountAllocated) discount,SUM(l.VatAllocated) vat,SUM(l.ServiceAllocated) fee FROM BillingDb.dbo.BillLine l WHERE l.BillId=b.BillId) l WHERE b.SubTotal<>l.sub OR b.DiscountAmount<>l.discount OR b.VatAmount<>l.vat OR b.ServiceAmount<>l.fee OR b.TotalAmount<>ROUND(b.SubTotal-b.DiscountAmount+b.VatAmount+b.ServiceAmount,0))
    THROW 51006, 'Bill financial allocations are inconsistent.', 1;
IF EXISTS (SELECT 1 FROM BillingDb.dbo.BillLine l LEFT JOIN OrderingDb.dbo.OrderItem o ON o.OrderItemId=l.OrderItemRef LEFT JOIN OrderingDb.dbo.[Order] ord ON ord.OrderId=o.OrderId WHERE o.OrderItemId IS NULL OR ISJSON(l.ItemSnapshot)<>1 OR JSON_VALUE(l.ItemSnapshot,'$.OrderId')<>CONVERT(nvarchar(36),ord.OrderId) OR l.CogsSnapshot IS NULL OR l.CogsSnapshot<0)
    THROW 51007, 'Bill line historical snapshot or cooking cost is missing.', 1;
IF EXISTS (SELECT 1 FROM OrderingDb.dbo.KitchenTask t OUTER APPLY (SELECT SUM(m.CookingCostSnapshot) cost FROM InventoryDb.dbo.StockMovement m WHERE m.KitchenTaskRef=t.KitchenTaskId AND m.MovementType='Cooking') m WHERE t.CookingAt IS NOT NULL AND (t.CookingCostSnapshot IS NULL OR t.CookingCostSnapshot<>ROUND(m.cost,2)))
    THROW 51008, 'Kitchen cost does not reconcile with FIFO stock.', 1;
IF EXISTS (SELECT 1 FROM BillingDb.dbo.OnlinePayments p LEFT JOIN OrderingDb.dbo.[Order] o ON o.OrderId=p.OrderId WHERE o.OrderId IS NULL OR o.RestaurantRef<>p.RestaurantId OR o.CustomerUserRef<>p.CustomerUserId OR o.PaymentStatus<>p.Status OR ISJSON(p.ReportSnapshot)<>1)
    THROW 51009, 'Takeaway payment snapshot or owner is invalid.', 1;
IF EXISTS (SELECT 1 FROM CustomerDb.dbo.LoyaltyEntry e LEFT JOIN BillingDb.dbo.Bill b ON b.BillId=e.BillRef WHERE b.BillId IS NULL OR b.CustomerRef<>e.CustomerId OR b.Status<>'Paid' OR b.RestaurantId<>e.RestaurantId)
    THROW 51010, 'Loyalty entry does not match a paid customer bill.', 1;
IF EXISTS (SELECT CustomerId FROM CustomerDb.dbo.LoyaltyEntry GROUP BY CustomerId HAVING SUM(SignedPoint)<0)
    THROW 51011, 'Negative loyalty balance.', 1;
IF EXISTS (SELECT 1 FROM RestaurantDb.dbo.Reservation WHERE RequestedAreaId IS NOT NULL OR HoldUntil<>DATEADD(minute,15,StartAt) OR EndAt<>DATEADD(minute,120,StartAt))
    THROW 51012, 'Reservation does not follow telephone confirmation rules.', 1;
IF EXISTS (SELECT 1 FROM RestaurantDb.dbo.ReservationTable)
    THROW 51013, 'Reservation must not lock a table.', 1;
IF EXISTS (SELECT 1 FROM BillingDb.dbo.PaymentProviderConfig)
    THROW 51014, 'Demo must not contain fabricated provider credentials.', 1;
PRINT 'Demo SQL invariants passed.';
