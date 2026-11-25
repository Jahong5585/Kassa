using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Kasa.Api;

public sealed record LocalDeveloperLogin(string Login, string Password);
public sealed record LocalDeveloperToken(string AccessToken, string TokenType, int ExpiresIn, DateTime ExpiresAt);
public sealed record CreatePlatformTestStore(string Name, string? TimeZone = null);
public sealed record RenamePlatformTestStore(string Name);
public sealed record PlatformTestStore(Guid OrganizationId, Guid StoreId, string Name, string TimeZone, bool IsTest);
public sealed record PlatformIdentity(string Issuer, string Subject, bool CanRead, bool CanWrite);
public sealed record PlatformStoreItem(Guid OrganizationId, string OrganizationName, Guid StoreId, string StoreName,
    string TimeZone, int Version, bool IsTest, string? OwnerSubject);
public sealed record PlatformStorePage(IReadOnlyList<PlatformStoreItem> Items, int? NextOffset);
public sealed record CreatePlatformStore(Guid OrganizationId, string OrganizationName, Guid StoreId, string StoreName,
    string TimeZone, string? OwnerSubject, string Reason);
public sealed record RenamePlatformStore(int ExpectedVersion, string Name, string Reason);
public sealed record CreatePlatformOwnerAccount(string Username, string? FirstName, string? LastName, string? Email,
    string? ReplaceSubject, string Reason);
public sealed record PlatformOwnerAccount(Guid OrganizationId, Guid StoreId, string Subject, string Username,
    string TemporaryPassword, bool PasswordTemporary, IReadOnlyList<string> RequiredActions);
public sealed record PlatformAuditEvent(long Id, DateTime OccurredAt, string Action, Guid OrganizationId, Guid StoreId,
    string? PreviousName, string? NewName, string Reason);
public sealed record PlatformAuditPage(IReadOnlyList<PlatformAuditEvent> Items, int? NextOffset);

public sealed record RegisterDevice(Guid RegisterId, string Name, bool Active, int Version, IReadOnlyList<Guid> CashierIds);
public sealed record CreateRegisterDeviceBinding(
    [property: StringLength(120, MinimumLength = 1)] string DeviceName,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record RevokeRegisterDeviceBinding(int ExpectedVersion,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record RegisterDeviceBindingCreated(Guid BindingId, Guid StoreId, Guid RegisterId, Guid DeviceId,
    string DeviceName, string RegisterDeviceToken, int Version, DateTime CreatedAt);
public sealed record RegisterDeviceBindingItem(Guid BindingId, Guid StoreId, Guid RegisterId, Guid DeviceId,
    string DeviceName, int Version, DateTime CreatedAt, DateTime LastSeenAt, DateTime? RevokedAt);
public sealed record OperatorRegisterItem(Guid RegisterId, string Name, bool Active, int Version,
    bool Assigned, bool BoundToCurrentDevice, Guid? BindingId, bool Available,
    bool OccupiedByOtherDevice, bool HasOpenShift);
public sealed record OperatorRegisterPage(IReadOnlyList<OperatorRegisterItem> Items);
public sealed record RegisterNewDevice(Guid RegisterId, string Name, Guid CashierId, string RegisterKey);
public sealed record RotateDeviceKey(int ExpectedVersion, string RegisterKey);
public sealed record RevokeDevice(int ExpectedVersion);
public sealed record StoreStaffAccess(Guid StaffId, string Subject, string Role, IReadOnlyList<string> Roles,
    bool Active, IReadOnlyList<Guid> RegisterIds)
{
    public string? DisplayName { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public bool IsOwner { get; init; }
}
public sealed record ConnectStoreStaff(string Subject, string Role, Guid? RegisterId = null);
public sealed record MyRoleSelection(Guid OrganizationId, Guid StaffId, Guid StoreId, string TimeZone,
    IReadOnlyList<string> Roles, bool Owner);
public sealed record MyStoreItem(Guid OrganizationId, string OrganizationName, Guid StoreId, string StoreName,
    string TimeZone, int UtcOffsetMinutes, bool IsOwner, bool Active);
public sealed record MyStorePage(IReadOnlyList<MyStoreItem> Items, int? NextOffset);
public sealed record OperatorItem(Guid OperatorId, string? FirstName, string? LastName, string DisplayName,
    IReadOnlyList<string> Roles, bool IsOwner, bool PasswordRequired, bool Active);
public sealed record StoreOperatorPage(Guid StoreId, IReadOnlyList<OperatorItem> Items);
public sealed record CreateOperatorSession(Guid OperatorId,
    [property: StringLength(128, MinimumLength = 8)] string? Password, Guid DeviceId);
public sealed record OperatorSessionCreated(string OperatorSessionToken, Guid SessionId, Guid OrganizationId,
    Guid StoreId, OperatorItem Operator, DateTime IdleExpiresAt, DateTime AbsoluteExpiresAt, Guid? RegisterId);
public sealed record OperatorStore(Guid OrganizationId, Guid StoreId, string Name, string TimeZone);
public sealed record CurrentOperatorSession(Guid SessionId, OperatorStore Store, OperatorItem Operator,
    DateTime CreatedAt, DateTime IdleExpiresAt, DateTime AbsoluteExpiresAt, Guid? RegisterId);
public sealed record ChangeOperatorPassword(
    [property: StringLength(128, MinimumLength = 8)] string CurrentPassword,
    [property: StringLength(128, MinimumLength = 8)] string NewPassword);
public sealed record EmployeeItem(Guid EmployeeId, string FirstName, string LastName, string DisplayName,
    IReadOnlyList<string> Roles, bool Active, int Version, DateTime CreatedAt, DateTime UpdatedAt);
public sealed record EmployeePage(IReadOnlyList<EmployeeItem> Items, int? NextOffset);
public sealed record CreateEmployee(Guid EmployeeId,
    [property: StringLength(100, MinimumLength = 1)] string FirstName,
    [property: StringLength(100, MinimumLength = 1)] string LastName,
    [property: MinLength(1), MaxLength(3)] string[] Roles,
    [property: StringLength(128, MinimumLength = 8)] string Password,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record UpdateEmployeeProfile(int ExpectedVersion,
    [property: StringLength(100, MinimumLength = 1)] string FirstName,
    [property: StringLength(100, MinimumLength = 1)] string LastName,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record UpdateEmployeeRoles(int ExpectedVersion,
    [property: MinLength(1), MaxLength(3)] string[] Roles,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record ResetEmployeePassword(int ExpectedVersion,
    [property: StringLength(128, MinimumLength = 8)] string NewPassword,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record ChangeEmployeeState(int ExpectedVersion,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record ConfigureEmployeeMobileCredentials(int ExpectedVersion,
    [property: StringLength(100, MinimumLength = 3)] string Login,
    [property: StringLength(128, MinimumLength = 8)] string? NewPassword,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record ConfigureOwnMobileCredentials(
    [property: StringLength(100, MinimumLength = 3)] string Login,
    [property: StringLength(128, MinimumLength = 8)] string Password,
    Guid DeviceId);
public sealed record MobileLogin(
    [property: StringLength(100, MinimumLength = 3)] string Login,
    [property: StringLength(128, MinimumLength = 8)] string Password,
    Guid DeviceId);
public sealed record MobileRefresh(
    [property: StringLength(300, MinimumLength = 40)] string RefreshToken);
public sealed record MobileSwitchOperator(
    [property: StringLength(100, MinimumLength = 3)] string Login,
    [property: StringLength(128, MinimumLength = 8)] string Password);
public sealed record MobileOwnerReauthentication(Guid StoreId,
    [property: StringLength(100, MinimumLength = 3)] string Login,
    [property: StringLength(128, MinimumLength = 8)] string Password);
public sealed record CreateMobileOperatorSession(Guid StoreId);
public sealed record MobileOperator(Guid StaffId, string DisplayName, bool IsOwner);
public sealed record MobileSessionCreated(string TokenType, string AccessToken, DateTime AccessTokenExpiresAt,
    string RefreshToken, DateTime RefreshTokenExpiresAt, Guid SessionId, Guid DeviceId,
    MobileOperator Operator, DateTime? OwnerRoleExpiresAt);
public sealed record CurrentMobileSession(Guid SessionId, Guid DeviceId, MobileOperator Operator,
    DateTime AccessTokenExpiresAt, DateTime RefreshTokenExpiresAt, DateTime? OwnerRoleExpiresAt);
public sealed record MobileOwnerReauthenticationResult(DateTime OwnerRoleExpiresAt);
public sealed record MobileCredentialConfigured(Guid StaffId, string Login, bool MobileEnabled, int Version);
public sealed record UpdateRegisterCashiers(int ExpectedVersion,
    [property: MinLength(1)] Guid[] CashierIds,
    [property: StringLength(500, MinimumLength = 1)] string Reason);
public sealed record StoreAuditEvent(long Id, DateTime OccurredAt, string Action, Guid StaffId, Guid ObjectId,
    Guid? RegisterId, string RequestId)
{
    public string? StaffName { get; init; }
    public bool StaffIsOwner { get; init; }
}
public sealed record StoreAuditPage(Guid StoreId, string TimeZone, DateOnly From, DateOnly To, string? Action,
    IReadOnlyList<StoreAuditEvent> Items, string? NextCursor);

public sealed record OpenShift(Guid ShiftId, [property: JsonRequired] decimal OpeningCash);
public sealed record CloseShift([property: JsonRequired] decimal CountedCash);
public sealed record RecoverCloseShift([property: JsonRequired] decimal CountedCash, string Reason);
public sealed record SaleItem(Guid ProductId, Guid LotId, int PriceVersion, decimal Quantity,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PromotionVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LotPriceVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? PriceLabelId = null);
public sealed record IssueWeighedPriceLabel(Guid LabelId, [property: JsonRequired] decimal Weight);
public sealed record WeighedPriceLabel(Guid LabelId, Guid ProductId, Guid LotId, decimal Weight, decimal PrintedTotal)
{
    public string Barcode => $"WPL-{LabelId:N}";
}
public sealed record QuoteSale(SaleItem[] Items);
public sealed record SaleQuote(decimal Total, decimal DiscountAmount);
public sealed record ChangeQuantityPromotion(int ExpectedVersion, [property: JsonRequired] bool Enabled, string Reason);
public sealed record QuantityPromotion(int Version, bool Enabled);
public sealed record CreateSale(Guid OperationId, Guid ShiftId, string Method, decimal? Tendered, SaleItem[] Items,
    ManualSaleDiscount? Discount = null, Guid? CartId = null, int? CartVersion = null);
public sealed record SaleLine(Guid ProductId, Guid LotId, string Name, string Unit, decimal Quantity,
    decimal UnitPrice, decimal LineTotal)
{
    public decimal DiscountAmount { get; init; }
    public int? PriceVersion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PromotionVersion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LotPriceVersion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PriceLabelId { get; init; }
    internal decimal? InventoryCost { get; init; }
}
public sealed record SaleResult(Guid OperationId, Guid ShiftId, string Method, decimal Total, decimal? Tendered,
    decimal? ChangeDue, DateTime CreatedAt, IReadOnlyList<SaleLine> Lines, string ReceiptMark)
{
    public string? DiscountReason { get; init; }
    public decimal DiscountAmount => Lines.Sum(line => line.DiscountAmount);
}
public sealed record ShiftSummary(Guid ShiftId, DateTime OpenedAt, DateTime? ClosedAt, decimal OpeningCash,
    decimal? CashSales, decimal ManualCashlessSales, decimal? ExpectedCash, decimal? CountedCash,
    decimal? CashDifference, long SalesCount)
{
    public decimal? CashRefunds { get; init; }
    public decimal ManualCashlessRefunds { get; init; }
    public long RefundCount { get; init; }
    public decimal? CashIn { get; init; }
    public decimal? CashOut { get; init; }
    public long OpenCartCount { get; init; }
    public string? CashierName { get; init; }
    public string? RegisterName { get; init; }
}
public sealed record CatalogLot(Guid LotId, DateOnly? ExpiryDate, decimal Quantity)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ReceivedAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? MarkdownUnitPrice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LotPriceVersion { get; init; }
}
public sealed record CatalogProduct(Guid ProductId, string Name, string Barcode, string Unit, decimal UnitPrice,
    int PriceVersion, bool RequiresExpiry, IReadOnlyList<CatalogLot> Lots)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScaleCode { get; init; }
    public bool RequiresLotVerification { get; init; }
    public decimal QuantityFactor { get; init; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeighedPriceLabel? PriceLabel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PromotionVersion { get; init; }
}

internal sealed class PosError(int status, string code, int? importRow = null) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public int? ImportRow { get; } = importRow;
}

public sealed record RefundItem(Guid ProductId, Guid LotId, decimal Quantity, string Destination);
public sealed record CreateRefund(Guid OperationId, Guid ShiftId, Guid SourceRegisterId, Guid SaleId, string Reason,
    RefundItem[] Items);
public sealed record ApproveRefund(Guid RegisterId, [property: JsonRequired] decimal Amount, CreateRefund Refund);
public sealed record RefundApproval(Guid OperationId, Guid RegisterId, decimal Amount, Guid ApprovedBy);
public sealed record RefundLine(Guid ProductId, Guid LotId, decimal Quantity, decimal Amount, string Destination);
public sealed record RefundResult(Guid OperationId, Guid ShiftId, Guid SourceRegisterId, Guid SaleId, string Method,
    decimal Total, string Reason, DateTime CreatedAt, Guid? ApprovedBy, IReadOnlyList<RefundLine> Lines, string ReceiptMark);
public sealed record RefundableLine(Guid ProductId, Guid LotId, string Name, string Unit, decimal SoldQuantity,
    decimal SoldAmount, decimal ReturnedQuantity, decimal ReturnedAmount);
public sealed record RefundOptions(Guid SourceRegisterId, Guid SaleId, string Method, IReadOnlyList<RefundableLine> Lines);

public sealed record ReceiptItem(Guid ProductId, Guid LotId, DateOnly? ExpiryDate, decimal Quantity)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? ManufacturedOn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? ProposedUnitCost { get; init; }
}
public sealed record CreateReceipt(Guid ReceiptId, string SupplierRef, string InvoiceNumber, DateOnly InvoiceDate,
    ReceiptItem[] Items, Guid? PurchaseOrderId = null);
public sealed record EditReceipt(int ExpectedVersion, ReceiptItem[] Items);
public sealed record ReceiptTransition(int ExpectedVersion);
public sealed record ReturnReceipt(int ExpectedVersion, string Reason);
public sealed record CancelReceipt(int ExpectedVersion, string Reason);
public sealed record ReceiptCancellation(Guid CancelledBy, DateTime CancelledAt, string Reason);
public sealed record ReceivingDocument(Guid ReceiptId, string SupplierRef, string InvoiceNumber, DateOnly InvoiceDate,
    string Status, int Version, Guid CreatedBy, Guid? PostedBy, DateTime? PostedAt, string? ReviewNote, ReceiptItem[] Items, Guid? PurchaseOrderId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SupplierName { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? Total { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReceiptCancellation? Cancellation { get; init; }
}
public sealed record ReceivingProduct(Guid ProductId, string Name, string Barcode, string Unit, bool RequiresExpiry)
{
    public decimal QuantityFactor { get; init; } = 1;
    public string Category { get; init; } = "";
    public string Brand { get; init; } = "";
    public int? ShelfLifeDays { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? InitialSalePrice { get; init; }
}

public sealed record ReceivingProductInput(string Name, string Unit, bool RequiresExpiry,
    string? Category, string? Brand, int? ShelfLifeDays, ProductBarcode[] Barcodes);
public sealed record CreateReceivingProduct(Guid ProductId, ReceivingProductInput Product);
public sealed record CreatePricedReceivingProduct(Guid ProductId, decimal InitialSalePrice,
    ReceivingProductInput Product);
public sealed record SharedReceivingProduct(string Barcode, string Name, string Unit, bool RequiresExpiry,
    string Category, string Brand, int? ShelfLifeDays);

public sealed record OrderItem(Guid ProductId, decimal Quantity);
public sealed record CreatePurchaseOrder(Guid OrderId, string SupplierRef, OrderItem[] Items);
public sealed record OrderLine(Guid ProductId, decimal Ordered, decimal Received, decimal Remaining);
public sealed record PurchaseOrder(Guid OrderId, string SupplierRef, Guid CreatedBy, string Status,
    IReadOnlyList<OrderLine> Lines)
{
    public DateOnly? ExpectedDeliveryDate { get; init; }
}
public sealed record PurchaseOrderSummary(Guid OrderId, string SupplierRef, string Status)
{
    public DateOnly? ExpectedDeliveryDate { get; init; }
}

public sealed record WriteSupplier(int ExpectedVersion, string Name, string? TaxId, string? Phone, string? Email,
    string? PaymentTerms, int LeadTimeDays, [property: JsonRequired] bool Active);
public sealed record SupplierCard(string Code, string Name, string TaxId, string Phone, string Email, string PaymentTerms,
    int LeadTimeDays, bool Active, int Version);
public sealed record ReceivingSupplier(string Code, string Name);

public sealed record InvoiceFile(Guid FileId, string FileName, string ContentType, int SizeBytes, string ScanStatus);
public sealed record ReceiptCostItem(Guid ProductId, Guid LotId, [property: JsonRequired] decimal UnitPrice,
    decimal Discount, decimal IncludedTax, decimal AllocatedCharges);
public sealed record WriteReceiptCosts(int ExpectedVersion, ReceiptCostItem[] Items);
public sealed record ReceiptCostLine(Guid ProductId, Guid LotId, decimal Quantity, decimal UnitPrice, decimal Discount,
    decimal IncludedTax, decimal AllocatedCharges, decimal Total);
public sealed record ReceiptCosts(Guid ReceiptId, int ReceiptVersion, string Status, decimal Total,
    IReadOnlyList<ReceiptCostLine> Lines);

public sealed record StockLotKey(Guid ProductId, Guid LotId);
public sealed record ChangeLotRetailSettings(int ExpectedVersion, [property: JsonRequired] decimal? UnitPrice, string Reason);
public sealed record LotRetailSettings(Guid ProductId, Guid LotId, string? LabelCode, int Version, decimal? UnitPrice,
    decimal? BaseUnitPrice);
public sealed record StockLot(Guid ProductId, Guid LotId, string Name, string Barcode, string Unit,
    DateOnly? ExpiryDate, decimal StockQuantity, decimal QuarantineQuantity, decimal AvailableQuantity, long Revision,
    bool RequiresExpiry)
{
    public decimal AccountedQuantity => StockQuantity + QuarantineQuantity;
    public decimal? InventoryValue { get; init; }
    public decimal? UnitCost => AccountedQuantity > 0 && InventoryValue is {} cost
        ? decimal.Round(cost / AccountedQuantity, 2, MidpointRounding.AwayFromZero) : null;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ReceivedAt { get; init; }
    public bool Active => AccountedQuantity > 0;
}

public sealed record PurchasePriceHistoryItem(Guid LotId, string SourceKind, Guid SourceId, decimal Quantity,
    decimal UnitCost, decimal TotalCost, DateTime ChangedAt, Guid? ChangedBy, string? ChangedByName, string Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PreviousUnitCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? ChangeAmount => PreviousUnitCost is { } previous ? UnitCost - previous : null;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? ChangePercent => PreviousUnitCost is > 0m and { } previous
        ? decimal.Round((UnitCost - previous) * 100m / previous, 2, MidpointRounding.AwayFromZero) : null;
}
public sealed record ExpiringLot(Guid ProductId, Guid LotId, string Name, string Barcode, string Unit,
    DateOnly? ExpiryDate, int? DaysRemaining, decimal AccountedQuantity, bool RequiresExpiry);

public sealed record CreateShelfTask(Guid TaskId, Guid ProductId, Guid LotId, decimal Quantity);
public sealed record ResolveShelfTask(string Resolution);
public sealed record ShelfTask(Guid TaskId, Guid ProductId, Guid LotId, decimal Quantity, Guid CreatedBy,
    DateTime CreatedAt, Guid? ResolvedBy, DateTime? ResolvedAt, string? Resolution);

public sealed record CreateStockOperation(Guid OperationId, Guid ProductId, Guid LotId, string Kind, decimal Quantity,
    string Reason);
public sealed record StockOperationLine(Guid ProductId, Guid LotId, decimal StockBefore, decimal StockAfter,
    decimal QuarantineBefore, decimal QuarantineAfter)
{
    public decimal StockDelta => StockAfter - StockBefore;
    public decimal QuarantineDelta => QuarantineAfter - QuarantineBefore;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? InventoryCostDelta { get; init; }
}
public sealed record StockOperation(Guid OperationId, string Kind, string Reason, Guid ActorId,
    DateTime CreatedAt, IReadOnlyList<StockOperationLine> Lines);

public sealed record InventoryScope(string Kind, Guid? ProductId = null, string? Category = null);
public sealed record CreateInventory(Guid InventoryId, string Reason, StockLotKey[]? Lots = null,
    InventoryScope? Scope = null);
public sealed record CountInventoryLine(Guid ProductId, Guid LotId, long LotRevision,
    [property: JsonRequired] decimal StockQuantity, [property: JsonRequired] decimal QuarantineQuantity);
public sealed record CountInventory(int ExpectedVersion, CountInventoryLine[] Items);
public sealed record InventoryLine(Guid ProductId, Guid LotId, string Name, string Unit, long LotRevision,
    long? CountedRevision, decimal? ExpectedStock, decimal? ExpectedQuarantine, decimal? CountedStock,
    decimal? CountedQuarantine)
{
    public DateOnly? ExpiryDate { get; init; }
    public decimal? UnitCost { get; init; }
    public decimal? StockDifference => CountedStock - ExpectedStock;
    public decimal? QuarantineDifference => CountedQuarantine - ExpectedQuarantine;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CountStatus { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? InventoryCostDelta { get; init; }
}
public sealed record InventoryDocument(Guid InventoryId, string Reason, string Status, int Version, Guid CreatedBy,
    DateTime CreatedAt, IReadOnlyList<InventoryLine> Lines)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InventoryScope? Scope { get; init; }
    internal byte[]? LastCountDigest { get; init; }
}
public sealed record InventorySummary(Guid InventoryId, string Reason, string Status, int Version, Guid CreatedBy,
    DateTime CreatedAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InventoryScope? Scope { get; init; }
}

public sealed record ProductBarcode(string Code, decimal QuantityFactor);
public sealed record WriteProductCard([property: JsonRequired] int ExpectedVersion, string Name, string Unit,
    bool? RequiresExpiry, string? Sku, string? Category, string? Brand, string? SupplierRef, string? TaxProfile,
    ProductBarcode[] Barcodes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScaleCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ShelfLifeDays { get; init; }
}
public sealed record ProductCard(Guid ProductId, string Name, string Unit, bool RequiresExpiry, string Sku,
    string Category, string Brand, string SupplierRef, string TaxProfile, int Version,
    IReadOnlyList<ProductBarcode> Barcodes, decimal? UnitPrice, int PriceVersion, bool Active)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScaleCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ShelfLifeDays { get; init; }
}
public sealed record ProductSearchResult(Guid ProductId, string Name, string Sku, string Barcode, string Unit,
    decimal? UnitPrice, int PriceVersion, bool Active)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScaleCode { get; init; }
}
public sealed record WriteProductPrice(int ExpectedVersion, [property: JsonRequired] decimal? UnitPrice,
    [property: JsonRequired] bool Active, string Reason);
public sealed record ProductPrice(int Version, decimal? UnitPrice, bool Active, string Reason, Guid? ChangedBy,
    DateTime RecordedAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PreviousUnitPrice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? ChangeAmount => UnitPrice is { } current && PreviousUnitPrice is { } previous
        ? current - previous : null;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? ChangePercent => UnitPrice is { } current && PreviousUnitPrice is > 0m and { } previous
        ? decimal.Round((current - previous) * 100m / previous, 2, MidpointRounding.AwayFromZero) : null;
}
public sealed record ImportCatalog([property: JsonRequired] bool Preview, string Csv);
public sealed record CatalogImportResult(bool Preview, IReadOnlyList<ProductCard> Products);
public sealed record ProductProposalBody(string Name, string Unit, bool RequiresExpiry, string? Sku,
    string? Category, ProductBarcode[] Barcodes);
public sealed record ProposeProduct(Guid ProposalId, ProductProposalBody Product);
public sealed record ReviewProductProposal(string? Reason);
public sealed record ProductProposal(Guid ProposalId, Guid ProposedBy, string Status, ProductProposalBody Product,
    DateTime CreatedAt, string? ReviewReason, Guid? ReviewedBy, DateTime? ReviewedAt, Guid? PublishedProductId);

public sealed record ManualSaleDiscount(string Kind, decimal Value, string Reason);
public sealed record CreateCashMovement(Guid OperationId, string Direction, decimal Amount, string Reason);
public sealed record CashMovement(Guid OperationId, Guid ShiftId, Guid CashierId, string Direction,
    decimal Amount, string Reason, DateTime CreatedAt);
public sealed record SaveParkedCart([property: JsonRequired] int ExpectedVersion, SaleItem[] Items);
public sealed record CancelParkedCart(int ExpectedVersion, string Reason);
public sealed record ParkedCart(Guid CartId, Guid ShiftId, int Version, string Status, DateTime CreatedAt,
    DateTime ExpiresAt, Guid? SaleId, string? CancelReason, SaleItem[] Items);
public sealed record ParkedCartLineReview(Guid ProductId, Guid LotId, int SavedPriceVersion, int? CurrentPriceVersion,
    decimal? CurrentUnitPrice, decimal AvailableQuantity, string Status)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CurrentPromotionVersion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CurrentLotPriceVersion { get; init; }
}
public sealed record ParkedCartReview(ParkedCart Cart, IReadOnlyList<ParkedCartLineReview> Lines);
public sealed record SaleHistoryEntry(Guid ReceiptId, Guid RegisterId, Guid ShiftId, Guid CashierId, DateTime CreatedAt,
    string Method, decimal Total, decimal RefundedAmount, string RefundStatus)
{
    public string PaymentStatus => "recorded";
}

public sealed record WriteSupplierPrice([property: JsonRequired] int ExpectedVersion, Guid ProductId,
    string PackageUnit, decimal UnitsPerPackage, decimal PackagePrice, DateOnly ValidFrom, DateOnly? ValidThrough);
public sealed record SupplierPrice(string SupplierSku, int Version, Guid ProductId, string PackageUnit,
    decimal UnitsPerPackage, decimal PackagePrice, DateOnly ValidFrom, DateOnly? ValidThrough, Guid CreatedBy, DateTime CreatedAt);
public sealed record OrderOffer(string SupplierSku, int PriceVersion, int Packages);
public sealed record SavePurchaseDraft([property: JsonRequired] int ExpectedRevision, string SupplierCode,
    DateOnly ExpectedDeliveryDate, OrderOffer[] Items)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PurchaseReplenishment? Replenishment { get; init; }
}
public sealed record ApprovePurchaseOrder(int ExpectedRevision);
public sealed record DispatchPurchaseOrder(int ExpectedRevision, string Reference);
public sealed record PurchaseDraftLine(string SupplierSku, int PriceVersion, Guid ProductId, string PackageUnit,
    decimal UnitsPerPackage, int Packages, decimal BaseQuantity, decimal PackagePrice, decimal Total);
public sealed record PurchaseDraft(Guid OrderId, string SupplierCode, string Stage, int Revision,
    DateOnly ExpectedDeliveryDate, decimal Total, Guid CreatedBy, DateTime RevisedAt, Guid? ApprovedBy,
    DateTime? ApprovedAt, Guid? SentBy, DateTime? SentAt, string? DispatchReference, IReadOnlyList<PurchaseDraftLine> Lines)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PurchaseReplenishment? Replenishment { get; init; }
}
public sealed record PurchaseDraftSummary(Guid OrderId, string SupplierCode, string Stage, int Revision,
    DateOnly ExpectedDeliveryDate, decimal Total);
public sealed record SupplierReturnItem(Guid ProductId, Guid LotId, decimal Quantity, string Bucket);
public sealed record CreateSupplierReturn(Guid ReturnId, Guid ReceiptId, string Reason, SupplierReturnItem[] Items);
public sealed record SupplierReturnLine(Guid ProductId, Guid LotId, decimal Quantity, string Bucket, decimal? CreditAmount);
public sealed record SupplierReturn(Guid ReturnId, Guid ReceiptId, string SupplierRef, string Reason, Guid CreatedBy,
    DateTime CreatedAt, decimal? CreditAmount, IReadOnlyList<SupplierReturnLine> Lines);
public sealed record RecordSupplierPayment(Guid OperationId, decimal Amount, DateOnly PaymentDate, string Reference);
public sealed record SupplierPayment(Guid OperationId, decimal Amount, DateOnly PaymentDate, string Reference,
    Guid RecordedBy, DateTime CreatedAt);
public sealed record SupplierBalance(string SupplierCode, decimal InvoicedAmount, decimal ReturnCredit,
    decimal PaidAmount, decimal Balance, long UnpricedReceipts, long UnpricedReturns);

public sealed record ReplenishmentRequest(int HistoryDays = 28, int MinimumHistoryDays = 7, int CoverageDays = 5,
    decimal SafetyStock = 0, int MinimumPackages = 1, int? LeadTimeDays = null, int[]? OrderWeekdays = null,
    decimal? ManualDailyDemand = null, TimeOnly? OrderCutoffTime = null);

public sealed record WriteReplenishmentPolicy([property: JsonRequired] int ExpectedVersion, ReplenishmentRequest Settings);
public sealed record ReplenishmentPolicy(string SupplierCode, string SupplierSku, Guid ProductId, int Version,
    ReplenishmentRequest Settings, Guid UpdatedBy, DateTime UpdatedAt);
public sealed record PurchaseReplenishment(ReplenishmentRequest Settings, int? PolicyVersion = null);

public sealed record WriteStockoutDay([property: JsonRequired] int ExpectedVersion,
    [property: JsonRequired] bool Confirmed, string Reason);
public sealed record StockoutDay(Guid ProductId, DateOnly Day, bool Confirmed, string Reason, int Version,
    Guid RecordedBy, DateTime RecordedAt);

public sealed record DemandSample(DateOnly Day, decimal Sold, bool ConfirmedStockout);
public sealed record ReplenishmentDemand(string Source, bool InsufficientHistory, decimal? UnitsPerDay, decimal SoldToday,
    int UsableDays, IReadOnlyList<DemandSample> Samples);
public sealed record ReplenishmentDelivery(Guid OrderId, string SupplierRef, DateOnly? ExpectedDate,
    decimal RemainingQuantity, string Timing);
public sealed record ReplenishmentProjection(decimal StockAtArrival, decimal ExpiresBeforeArrival,
    decimal ExpiresDuringCoverage, DateOnly? FirstShortageDate, DateOnly? FirstBelowSafetyDate,
    string Risk, decimal TargetQuantity, decimal UnroundedQuantity);
public sealed record ReplenishmentRecommendation(string CalculationVersion, DateTime CalculatedAt, DateOnly StoreDate,
    string TimeZone, Guid ProductId, string ProductName, string Unit, string SupplierCode, string SupplierSku,
    DateOnly OrderDate, DateOnly ArrivalDate, DateOnly NextOrderArrivalDate, int LeadTimeDays,
    int CoverageDays, decimal SafetyStock, int MinimumPackages, decimal SellableStock, decimal ExcludedStock,
    decimal? DaysOfStock, ReplenishmentDemand Demand, IReadOnlyList<ReplenishmentDelivery> Deliveries, ReplenishmentProjection? Projection,
    SupplierPrice? Quote, int? SuggestedPackages, decimal? SuggestedQuantity, SavePurchaseDraft? Draft)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PolicyVersion { get; init; }
}

public sealed record ReplenishmentSnapshot(string Status, int PolicyVersion, int? CalculatedPolicyVersion,
    DateTime? CalculatedAt, string? ErrorCode, ReplenishmentRecommendation? Recommendation);

public sealed record ReplenishmentExplanation(string Explanation, DateTime CalculatedAt, int? PolicyVersion,
    DateOnly OrderDate, decimal? SuggestedQuantity);

public sealed record SalesPeriodAmounts(long SaleCount, long RefundCount, decimal CashSales,
    decimal ManualCashlessSales, decimal CashRefunds, decimal ManualCashlessRefunds,
    decimal Discounts, decimal CashIn, decimal CashOut)
{
    public decimal Sales => CashSales + ManualCashlessSales;
    public decimal GrossSales => Sales + Discounts;
    public decimal Refunds => CashRefunds + ManualCashlessRefunds;
    public decimal NetSales => Sales - Refunds;
    public decimal NetCash => CashSales - CashRefunds;
    public decimal NetManualCashless => ManualCashlessSales - ManualCashlessRefunds;
    public decimal? AverageCheck => SaleCount == 0 ? null
        : decimal.Round(Sales / SaleCount, 2, MidpointRounding.AwayFromZero);
}

public sealed record SalesPeriodDay(DateOnly Date, SalesPeriodAmounts Amounts);

public sealed record SalesPeriodReport(Guid StoreId, Guid? RegisterId, Guid? CashierId, string TimeZone,
    DateOnly From, DateOnly To, DateTime GeneratedAt, SalesPeriodAmounts Total, IReadOnlyList<SalesPeriodDay> Days);

public sealed record ProfitAmounts(decimal Sales, decimal Refunds, decimal KnownSaleCost, decimal KnownRefundCost,
    long UnvaluedSaleLineCount, long UnvaluedRefundLineCount, decimal KnownWriteOffCost,
    decimal KnownInventoryShortageCost, long UnvaluedExpenseLineCount)
{
    public decimal NetRevenue => Sales - Refunds;
    public decimal? CostOfGoodsSold => UnvaluedSaleLineCount == 0 && UnvaluedRefundLineCount == 0
        ? KnownSaleCost - KnownRefundCost : null;
    public decimal? GrossProfit => NetRevenue - CostOfGoodsSold;
    public decimal? GrossMarginPercent => NetRevenue > 0 && GrossProfit is { } profit
        ? decimal.Round(profit / NetRevenue * 100, 2, MidpointRounding.AwayFromZero) : null;
    public decimal? InventoryExpenses => UnvaluedExpenseLineCount == 0
        ? KnownWriteOffCost + KnownInventoryShortageCost : null;
}

public sealed record ProfitDay(DateOnly Date, ProfitAmounts Amounts);

public sealed record ProfitReport(Guid StoreId, string TimeZone, DateOnly From, DateOnly To, DateTime GeneratedAt,
    string CostMethod, ProfitAmounts Total, IReadOnlyList<ProfitDay> Days);

public sealed record CreateOperatingExpense(Guid OperationId, DateOnly IncurredOn, string Category,
    [property: JsonRequired] decimal Amount, string PaymentMethod, string Description);
public sealed record ReverseOperatingExpense(Guid OperationId, string Reason);
public sealed record OperatingExpense(Guid OperationId, DateOnly IncurredOn, string Category, decimal Amount,
    string PaymentMethod, string Description, Guid RecordedBy, DateTime CreatedAt, Guid? ReversalId,
    string? ReversalReason, Guid? ReversedBy, DateTime? ReversedAt)
{
    public bool Reversed => ReversedAt.HasValue;
}
public sealed record OperatingExpensePage(Guid StoreId, string TimeZone, DateOnly From, DateOnly To,
    string? Category, bool IncludeReversed, IReadOnlyList<OperatingExpense> Items, int? NextOffset);
public sealed record FinancialSummaryReport(Guid StoreId, string TimeZone, DateOnly From, DateOnly To,
    DateTime GeneratedAt, SalesPeriodAmounts Sales, ProfitAmounts Profit, decimal OperatingExpenses,
    decimal SupplierPayments, decimal KnownSupplierOutstanding, long UnpricedSupplierInvoiceCount)
{
    public decimal? NetProfit => Profit.GrossProfit is { } gross && Profit.InventoryExpenses is { } losses
        ? gross - losses - OperatingExpenses : null;
}

public sealed record StockMovementEntry(string Kind, Guid DocumentId, Guid? RegisterId, Guid ActorId,
    DateTime OccurredAt, DateOnly LocalDate, Guid ProductId, string ProductName, string Unit,
    Guid LotId, DateOnly? ExpiryDate, decimal StockDelta, decimal QuarantineDelta, string? Reason,
    Guid? SourceDocumentId, Guid? SourceRegisterId, decimal? ReceivingCost, decimal? SupplierCredit)
{
    public decimal TotalDelta => StockDelta + QuarantineDelta;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? OpeningCost { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? InventoryCostDelta { get; init; }
}

public sealed record StockValuationLine(Guid ProductId, Guid LotId, string ProductName, string Unit,
    decimal StockQuantity, decimal QuarantineQuantity, decimal? StockValue, decimal? QuarantineValue)
{
    public decimal? TotalValue => StockValue + QuarantineValue;
}

public sealed record StockValuation(Guid StoreId, Guid? ProductId, string Method, DateTime GeneratedAt,
    decimal KnownStockValue, decimal KnownQuarantineValue, long UnvaluedLotCount,
    IReadOnlyList<StockValuationLine> Items, int? NextOffset)
{
    internal string TimeZone { get; init; } = "";
    public decimal KnownValue => KnownStockValue + KnownQuarantineValue;
    public decimal? TotalValue => UnvaluedLotCount == 0 ? KnownValue : null;
}

public sealed record CaptureStockSnapshot(Guid OperationId);
public sealed record StockSnapshotHeader(Guid OperationId, Guid StoreId, DateOnly Date, DateTime CapturedAt,
    string TimeZone, Guid CapturedBy);
public sealed record StockSnapshotLine(Guid ProductId, Guid LotId, string ProductName, string Unit,
    decimal StockQuantity, decimal QuarantineQuantity, decimal? InventoryValue);
public sealed record StockSnapshotPage(StockSnapshotHeader Snapshot, Guid? ProductId,
    IReadOnlyList<StockSnapshotLine> Items, int? NextOffset);

public sealed record StockMovementReport(Guid StoreId, string TimeZone, DateOnly From, DateOnly To,
    Guid? ProductId, Guid? LotId, string? Kind, DateTime GeneratedAt, IReadOnlyList<StockMovementEntry> Items, string? NextCursor);

public sealed record CreateStockMovementExport(Guid OperationId, DateOnly From, DateOnly To,
    Guid? ProductId, Guid? LotId, string? Kind);
public sealed record StockMovementExport(Guid OperationId, string Status, DateTime QueuedAt, DateTime? FinishedAt,
    DateTime? ExpiresAt, int? RowCount, string? ErrorCode);

public sealed record StockLossEntry(string Kind, Guid DocumentId, DateTime OccurredAt, DateOnly LocalDate,
    Guid ProductId, string ProductName, string Unit, Guid LotId, decimal Quantity, string? Reason, decimal? Cost);

public sealed record StockLossReport(Guid StoreId, string TimeZone, DateOnly From, DateOnly To,
    Guid? ProductId, DateTime GeneratedAt, IReadOnlyList<StockLossEntry> Items, string? NextCursor);

public sealed record StockExpiryEntry(Guid ProductId, Guid LotId, string ProductName, string Unit,
    DateOnly? ExpiryDate, int? DaysLeft, decimal StockQuantity, decimal QuarantineQuantity, decimal? InventoryValue);

public sealed record StockExpiryReport(Guid StoreId, string TimeZone, string Filter,
    IReadOnlyList<StockExpiryEntry> Items, int? NextOffset)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Category { get; init; }
}

public sealed record StoreException(string Code, Guid ObjectId, Guid? ProductId, Guid? ReceiptId, Guid? RegisterId,
    DateTime? OccurredAt, decimal? CashDifference)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ShiftId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? OperationId { get; init; }
}
public sealed record StoreExceptionReport(Guid StoreId, string TimeZone, string? Code,
    IReadOnlyList<StoreException> Items, int? NextOffset);

public sealed record ReportRegisterDiagnostic(Guid EventId, Guid ShiftId, string Code, Guid? OperationId);
public sealed record RegisterDiagnostic(Guid EventId, Guid ShiftId, string Code, Guid? OperationId, DateTime ReceivedAt);

public sealed record SupplierPaymentAllocationLine(Guid ReceiptId, decimal Amount);
public sealed record AllocateSupplierPayment(Guid OperationId, Guid PaymentId, SupplierPaymentAllocationLine[] Items);
public sealed record SupplierPaymentAllocation(Guid OperationId, Guid PaymentId, Guid AllocatedBy,
    DateTime AllocatedAt, IReadOnlyList<SupplierPaymentAllocationLine> Items);
public sealed record ReverseSupplierPaymentAllocation(Guid OperationId, string Reason);
public sealed record SupplierPaymentAllocationReversal(Guid OperationId, Guid AllocationId, string Reason,
    Guid ReversedBy, DateTime ReversedAt);
public sealed record SupplierInvoiceAllocation(Guid OperationId, Guid PaymentId, decimal Amount,
    DateOnly PaymentDate, string PaymentReference, Guid AllocatedBy, DateTime AllocatedAt,
    Guid? ReversalId, DateTime? ReversedAt, Guid? ReversedBy, string? ReversalReason);
public sealed record SupplierPaymentAllocationBalance(SupplierPayment Payment, decimal AllocatedAmount)
{
    public decimal UnallocatedAmount => Payment.Amount - AllocatedAmount;
}

public sealed record SetSupplierInvoiceDueDate([property: JsonRequired] int ExpectedVersion, [property: JsonRequired] DateOnly? DueDate);
public sealed record SupplierInvoiceTerms(DateOnly? DueDate, int Version);
public sealed record SupplierSettlementSummary(string SupplierCode, string SupplierName, bool Active,
    decimal InvoicedAmount, decimal ReturnCredit, decimal PaidAmount, decimal UnallocatedAdvance,
    decimal KnownOutstandingAmount, decimal KnownOverdueAmount, long UnpricedInvoiceCount,
    long UnpricedReturnCount, long UnpricedSettlementCount, long UnpricedOverdueInvoiceCount)
{
    public decimal KnownLedgerBalance => InvoicedAmount - ReturnCredit - PaidAmount;
    public decimal? LedgerBalance => UnpricedInvoiceCount == 0 && UnpricedReturnCount == 0 ? KnownLedgerBalance : null;
    public decimal? OutstandingAmount => UnpricedSettlementCount == 0 ? KnownOutstandingAmount : null;
    public decimal? OverdueAmount => UnpricedOverdueInvoiceCount == 0 ? KnownOverdueAmount : null;
}

public sealed record SupplierSettlementReport(Guid StoreId, string TimeZone, DateOnly AsOf, string? SupplierCode,
    IReadOnlyList<SupplierSettlementSummary> Items, int? NextOffset);

public sealed record SupplierInvoiceSettlement(Guid ReceiptId, string InvoiceNumber, DateOnly InvoiceDate, DateTime PostedAt,
    DateOnly AsOf, SupplierInvoiceTerms Terms, decimal? InvoicedAmount, decimal? ReturnCredit, decimal AllocatedAmount)
{
    public decimal CreditSentAmount { get; init; }
    public decimal CreditReceivedAmount { get; init; }
    public decimal? Balance => InvoicedAmount - ReturnCredit - AllocatedAmount + CreditSentAmount - CreditReceivedAmount;
    public decimal? OutstandingAmount => Balance is { } balance ? Math.Max(0, balance) : null;
    public decimal? OverpaidAmount => Balance is { } balance ? Math.Max(0, -balance) : null;
    public bool IsOverdue => Terms.DueDate < AsOf && OutstandingAmount > 0;
    public string Status => Balance switch
    {
        null => "unpriced",
        < 0 => "overpaid",
        0 => "settled",
        _ => AllocatedAmount > 0 || CreditReceivedAmount > 0 ? "partiallyPaid" : "unpaid"
    };
}

public sealed record TransferSupplierCredit(Guid OperationId, Guid SourceReceiptId, Guid TargetReceiptId,
    decimal Amount, string Reason);
public sealed record SupplierCreditTransfer(Guid OperationId, Guid SourceReceiptId, Guid TargetReceiptId,
    decimal Amount, string Reason, Guid RecordedBy, DateTime RecordedAt);
public sealed record ReverseSupplierCreditTransfer(Guid OperationId, string Reason);
public sealed record SupplierCreditTransferReversal(Guid OperationId, Guid TransferId, string Reason,
    Guid ReversedBy, DateTime ReversedAt);
public sealed record SupplierInvoiceCreditTransfer(SupplierCreditTransfer Transfer, SupplierCreditTransferReversal? Reversal);

public sealed record OpeningStockItem(Guid ProductId, Guid LotId, DateOnly? ExpiryDate,
    [property: JsonRequired] decimal StockQuantity, [property: JsonRequired] decimal QuarantineQuantity, decimal? TotalCost);
public sealed record ImportOpeningStock(Guid OperationId, string SourceReference, string Reason,
    OpeningStockItem[]? Items = null, string? Csv = null);
public sealed record OpeningStockLine(Guid ProductId, Guid LotId, DateOnly? ExpiryDate, string Unit,
    decimal StockQuantity, decimal QuarantineQuantity, decimal? TotalCost);
public sealed record OpeningStockReport(Guid OperationId, string SourceReference, string Reason, DateOnly OpeningDate,
    Guid ActorId, DateTime? PostedAt, IReadOnlyList<OpeningStockLine> Items)
{
    public decimal KnownCost => Items.Sum(item => item.TotalCost ?? 0);
    public int UnpricedLineCount => Items.Count(item => item.TotalCost is null);
}

// One atomic, idempotent stock addition; no supplier invoice workflow.
public sealed record QuickReceivingTemplate(ProductCard Product, decimal? UnitCost,
    DateOnly? ManufacturedOn, DateOnly? ExpiryDate);
public sealed record QuickReceivingItem(Guid ProductId, Guid LotId, int ExpectedVersion, int ExpectedPriceVersion,
    ReceivingProductInput Product, decimal Quantity, decimal? UnitCost, decimal? SalePrice,
    DateOnly? ManufacturedOn, DateOnly? ExpiryDate);
public sealed record QuickReceivingRequest(Guid OperationId, QuickReceivingItem[] Items);
public sealed record QuickReceivingResult(Guid OperationId, Guid StoreId, DateTime PostedAt,
    IReadOnlyList<QuickReceivingItem> Items);
