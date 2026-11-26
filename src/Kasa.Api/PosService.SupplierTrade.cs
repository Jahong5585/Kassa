using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

namespace Kasa.Api;

public sealed record TradeSupplier(Guid Id, string Name);
public sealed record TradeItem(Guid Id, string Name, string Unit, string Barcode, decimal UnitPrice,
    bool RequiresExpiry, bool Active, int Version);
public sealed record RequestTradeLink(string InviteCode);
public sealed record DecideTradeLink(int ExpectedVersion, string Decision, string? SupplierCode);
public sealed record TradeLink(Guid Id, Guid SupplierId, string SupplierName, Guid StoreId, string StoreName,
    string? SupplierCode, string Status, bool ShareStock, int Version);
public sealed record TradeStock(Guid ItemId, string Name, string Unit, decimal Available);
public sealed record TradeStockPage(IReadOnlyList<TradeStock> Items, int? NextOffset);
public sealed record TradeOrderQuantity(Guid ItemId, decimal Quantity);
public sealed record CreateTradeOrder(Guid Id, Guid LinkId, TradeOrderQuantity[] Items);
public sealed record TradeDispatchQuantity(Guid ItemId, decimal Quantity, DateOnly? ExpiryDate);
public sealed record DispatchTradeOrder(int ExpectedVersion, string Payment, TradeDispatchQuantity[] Items);
public sealed record AcceptTradeOrder(int ExpectedVersion, bool ConfirmPayment, string Payment);
public sealed record ReviewTradeOrder(int ExpectedVersion, string Reason);
public sealed record TradeOrderLine(Guid ItemId, string Name, string Unit, string Barcode, bool RequiresExpiry, decimal UnitPrice,
    decimal Ordered, decimal? Delivered, DateOnly? ExpiryDate)
{
    public decimal Total => decimal.Round((Delivered ?? Ordered) * UnitPrice, 2, MidpointRounding.AwayFromZero);
}
public sealed record TradeOrder(Guid Id, Guid LinkId, string SupplierName, string StoreName, string Status, int Version,
    string? Payment, string? ReviewNote, DateTime CreatedAt, DateTime? OfferedAt, DateTime? ReceivedAt, TradeOrderLine[] Items)
{
    public decimal Total => Items.Sum(item => item.Total);
    public Guid? ReceiptId => Status == "received" ? Id : null;
}

internal sealed partial class PosService
{
    private const string TradeLinkColumns = "l.id,l.supplier_id,p.name,l.buyer_store,s.name,l.supplier_code,l.status,l.share_stock,l.version";
    private const string TradeLinkSource = "FROM trade_links l JOIN trade_suppliers p ON p.id=l.supplier_id AND p.active JOIN stores s ON (s.org_id,s.id)=(l.buyer_org,l.buyer_store)";
    private const string TradeOrderColumns = "o.id,l.id,p.name,s.name,o.status,o.version,o.payment,o.review_note,o.created_at,o.offered_at,o.received_at,o.items";
    private const string TradeOrderSource = "FROM trade_orders o JOIN trade_links l ON l.id=o.link_id JOIN trade_suppliers p ON p.id=l.supplier_id AND p.active JOIN stores s ON (s.org_id,s.id)=(l.buyer_org,l.buyer_store)";
    private const string TradeItemColumns = "id,name,unit,barcode,unit_price,requires_expiry,active,version";

    private static async Task<TradeSupplier> RequireTradeSupplier(NpgsqlConnection db, NpgsqlTransaction tx,
        HttpContext context, CancellationToken ct)
    {
        var (issuer, subject) = Access.ReadHost(context);
        await using var command = db.Sql(tx, """
            SELECT p.id,p.name FROM trade_supplier_accounts a JOIN trade_suppliers p ON p.id=a.supplier_id
            WHERE (a.issuer,a.subject)=($1,$2) AND a.active AND p.active
            """, issuer, subject);
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) throw new PosError(404, "trade_supplier_account_not_found");
        return new(rows.GetGuid(0), rows.GetString(1));
    }

    public async Task<TradeSupplier> ReadTradeSupplier(HttpContext context, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        return await RequireTradeSupplier(db, tx, context, ct);
    }

    public async Task<IReadOnlyList<TradeItem>> ListTradeItems(HttpContext context, Guid? store, Guid? linkId,
        string? search, int offset, CancellationToken ct)
    {
        ValidateStockOffset(offset);
        if (search is { Length: > 100 }) throw new PosError(400, "invalid_catalog_search");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        Guid supplierId;
        if (store is { } buyerStore)
        {
            var scope = await Access.RequireStore(db, tx, context, configuration, buyerStore, true, ct);
            var link = await BuyerTradeLink(db, tx, scope, linkId ?? Guid.Empty, false, ct);
            if (link.Status != "approved") throw new PosError(409, "trade_link_not_approved");
            supplierId = link.SupplierId;
        }
        else supplierId = (await RequireTradeSupplier(db, tx, context, ct)).Id;
        await using var command = db.Sql(tx, $"""
            SELECT {TradeItemColumns} FROM trade_items WHERE supplier_id=$1 AND (active OR $2)
              AND ($3='' OR strpos(lower(name),lower($3))>0 OR barcode=$3)
            ORDER BY name,id LIMIT 25 OFFSET $4
            """, supplierId, store is null, search?.Trim() ?? "", offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<TradeItem> result = [];
        while (await rows.ReadAsync(ct)) result.Add(ReadTradeItem(rows));
        return result;
    }

    public async Task<TradeItem> WriteTradeItem(HttpContext context, TradeItem request, CancellationToken ct)
    {
        var barcode = request.Barcode?.Trim() ?? "";
        if (request.Id == Guid.Empty || !IsText(request.Name, 160) || request.Name.Any(char.IsControl) ||
            request.Unit is not ("piece" or "kg") || (barcode.Length > 0 && !IsBarcode(barcode)) ||
            !IsMoney(request.UnitPrice) || request.UnitPrice <= 0 || request.UnitPrice > MaxUnitPrice ||
            request.Version is < 0 or int.MaxValue)
            throw new PosError(400, "invalid_trade_item");
        var next = request with { Name = request.Name.Trim(), Barcode = barcode, Version = request.Version + 1 };
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var supplier = await RequireTradeSupplier(db, tx, context, ct);
        await LockOperation(db, tx, $"trade-item:{supplier.Id}:{request.Id}", ct);
        if (await FindTradeItem(db, tx, supplier.Id, request.Id, ct) == next) return next;
        try
        {
            var changed = request.Version == 0
                ? await db.Run(tx, ct, """
                    INSERT INTO trade_items (supplier_id,id,name,unit,barcode,unit_price,requires_expiry,active,version)
                    VALUES ($1,$2,$3,$4,$5,$6,$7,$8,1) ON CONFLICT (supplier_id,id) DO NOTHING
                    """, supplier.Id, next.Id, next.Name, next.Unit, next.Barcode, next.UnitPrice, next.RequiresExpiry, next.Active)
                : await db.Run(tx, ct, """
                    UPDATE trade_items SET name=$3,unit_price=$6,requires_expiry=$7,active=$8,version=version+1
                    WHERE (supplier_id,id)=($1,$2) AND unit=$4 AND barcode=$5 AND version=$9
                    """, supplier.Id, next.Id, next.Name, next.Unit, next.Barcode, next.UnitPrice, next.RequiresExpiry, next.Active, request.Version);
            if (changed != 1) throw new PosError(409, "trade_item_changed");
        }
        catch (PostgresException error) when (error.ConstraintName == "trade_items_barcode")
        {
            throw new PosError(409, "trade_item_barcode_in_use");
        }
        await tx.CommitAsync(ct);
        return next;
    }

    public async Task<TradeLink> RequestTradeLink(HttpContext context, RequestTradeLink request, CancellationToken ct)
    {
        var invite = request.InviteCode?.Trim() ?? "";
        if (invite.Length != 32 || !invite.All(Uri.IsHexDigit)) throw new PosError(400, "invalid_supplier_invite");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var supplier = await RequireTradeSupplier(db, tx, context, ct);
        var digest = SHA256.HashData(Convert.FromHexString(invite));
        await db.Run(tx, ct, """
            INSERT INTO trade_links (id,supplier_id,buyer_org,buyer_store)
            SELECT $1,$2,org_id,store_id FROM supplier_stock_link_codes WHERE digest=$3 AND expires_at>statement_timestamp()
            ON CONFLICT (supplier_id,buyer_org,buyer_store) DO UPDATE SET status='pending', share_stock=false,
            version=trade_links.version+1, changed_at=statement_timestamp() WHERE trade_links.status='revoked'
            """, Guid.NewGuid(), supplier.Id, digest);
        await using var command = db.Sql(tx, $"""
            SELECT {TradeLinkColumns} {TradeLinkSource}
            JOIN supplier_stock_link_codes invite ON (invite.org_id,invite.store_id)=(l.buyer_org,l.buyer_store)
            WHERE l.supplier_id=$1 AND invite.digest=$2 AND invite.expires_at>statement_timestamp()
            """, supplier.Id, digest);
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) throw new PosError(404, "supplier_invite_unavailable");
        var link = ReadTradeLink(rows);
        await rows.DisposeAsync();
        await tx.CommitAsync(ct);
        return link;
    }

    public async Task<IReadOnlyList<TradeLink>> ListTradeLinks(HttpContext context, Guid? store, int offset, CancellationToken ct)
    {
        ValidateStockOffset(offset);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var actor = store is { } buyerStore
            ? (await Access.RequireStore(db, tx, context, configuration, buyerStore, true, ct)).Organization
            : (await RequireTradeSupplier(db, tx, context, ct)).Id;
        await using var command = db.Sql(tx, $"""
            SELECT {TradeLinkColumns} {TradeLinkSource}
            WHERE ($2 AND (l.buyer_org,l.buyer_store)=($1,$3)) OR (NOT $2 AND l.supplier_id=$1)
            ORDER BY l.changed_at DESC,l.id LIMIT 25 OFFSET $4
            """, actor, store.HasValue, store ?? Guid.Empty, offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<TradeLink> result = [];
        while (await rows.ReadAsync(ct)) result.Add(ReadTradeLink(rows));
        return result;
    }

    public async Task<TradeLink> DecideTradeLink(HttpContext context, Guid store, Guid linkId, DecideTradeLink request,
        CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        var link = await BuyerTradeLink(db, tx, scope, linkId, true, ct);
        var target = request.Decision switch
        {
            "approve" => ("approved", false),
            "share" => ("approved", true),
            "hide" => ("approved", false),
            "revoke" => ("revoked", false),
            _ => throw new PosError(400, "invalid_supplier_link_decision")
        };
        var code = link.SupplierCode;
        if (request.Decision == "approve" && link.Status == "pending" && !string.IsNullOrWhiteSpace(request.SupplierCode))
            code = SupplierCode(request.SupplierCode.Trim());
        if (link.Version == (long)request.ExpectedVersion + 1 && (link.Status,link.ShareStock) == target && code == link.SupplierCode)
            return link;
        if (link.Version != request.ExpectedVersion || link.Status == "revoked" ||
            (request.Decision is "share" or "hide") && link.Status != "approved" ||
            request.Decision == "approve" && link.Status != "pending")
            throw new PosError(409, "supplier_link_changed");
        if (target.Item1 == "approved")
        {
            if (code is null)
            {
                code = "T" + linkId.ToString("N")[..31].ToUpperInvariant();
                await db.Run(tx, ct, """
                    INSERT INTO suppliers (org_id,store_id,code,name,tax_id,phone,email,payment_terms,lead_time_days,active,version)
                    VALUES ($1,$2,$3,$4,'','','','',0,true,1)
                    """, scope.Organization, store, code, link.SupplierName);
            }
            else if (await ReadSupplier(db, tx, scope, code, ct) is not { Active: true })
                throw new PosError(404, "supplier_not_found");
            if (request.Decision == "approve")
            {
                await LockOperation(db, tx, $"trade-supplier-card:{scope.Organization}:{store}:{code}", ct);
                await using var check = db.Sql(tx, """
                    SELECT 1 FROM trade_links WHERE buyer_org=$1 AND buyer_store=$2 AND supplier_code=$3
                        AND id<>$4 AND status<>'revoked'
                    """, scope.Organization, store, code, link.Id);
                if (await check.ExecuteScalarAsync(ct) is not null)
                    throw new PosError(409,"trade_supplier_card_already_linked");
            }
        }
        await db.Run(tx, ct, """
            UPDATE trade_links SET status=$2,share_stock=$3,supplier_code=NULLIF($4,''),version=version+1,changed_at=statement_timestamp()
            WHERE id=$1
            """, link.Id, target.Item1, target.Item2, code ?? "");
        await Audit(db, tx, context, scope.Organization, store, Guid.Empty, scope.Staff, "trade.link_"+request.Decision, link.Id, ct);
        await tx.CommitAsync(ct);
        return link with {Status=target.Item1, ShareStock=target.Item2, SupplierCode=code, Version=link.Version+1};
    }

    public async Task<TradeStockPage> ListTradeStock(HttpContext context, Guid linkId, int offset, CancellationToken ct)
    {
        ValidateStockOffset(offset);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var supplier = await RequireTradeSupplier(db, tx, context, ct);
        await using var command = db.Sql(tx, """
            WITH permission AS (
                SELECT l.buyer_org,l.buyer_store,s.time_zone FROM trade_links l
                JOIN stores s ON (s.org_id,s.id)=(l.buyer_org,l.buyer_store)
                WHERE l.id=$1 AND l.supplier_id=$2 AND l.status='approved' AND l.share_stock AND s.suspended_at IS NULL
            )
            SELECT data.id,data.name,data.unit,data.quantity FROM permission a LEFT JOIN LATERAL (
                SELECT item.id,item.name,item.unit,coalesce(sum(lot.quantity),0) AS quantity
                FROM trade_items item
                LEFT JOIN trade_item_mapping m ON (m.buyer_org,m.buyer_store,m.supplier_id,m.item_id)=(a.buyer_org,a.buyer_store,item.supplier_id,item.id)
                LEFT JOIN product_barcodes b ON b.org_id=a.buyer_org AND item.barcode<>'' AND b.code=item.barcode AND b.quantity_factor=1
                LEFT JOIN products p ON p.org_id=a.buyer_org AND p.id=coalesce(m.product_id,b.product_id) AND p.unit=item.unit
                LEFT JOIN store_prices sp ON (sp.org_id,sp.store_id,sp.product_id)=(a.buyer_org,a.buyer_store,p.id) AND sp.active
                LEFT JOIN stock_lots lot ON (lot.org_id,lot.store_id,lot.product_id)=(sp.org_id,sp.store_id,sp.product_id)
                    AND NOT lot.quarantined AND (lot.expiry_date >= (statement_timestamp() AT TIME ZONE a.time_zone)::date
                    OR lot.expiry_date IS NULL AND NOT p.requires_expiry)
                WHERE item.supplier_id=$2 AND item.active
                GROUP BY item.id,item.name,item.unit ORDER BY item.name,item.id LIMIT 26 OFFSET $3
            ) data ON true
            """, linkId, supplier.Id, offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) throw new PosError(404, "supplier_stock_not_shared");
        List<TradeStock> result = [];
        do { if (!rows.IsDBNull(0)) result.Add(new(rows.GetGuid(0),rows.GetString(1),rows.GetString(2),rows.GetDecimal(3))); }
        while (await rows.ReadAsync(ct));
        var next = result.Count > 25 ? offset+25 : (int?)null;
        if (next.HasValue) result.RemoveAt(25);
        return new(result, next);
    }

    private static async Task<TradeLink> BuyerTradeLink(NpgsqlConnection db, NpgsqlTransaction tx, StoreScope scope,
        Guid id, bool locked, CancellationToken ct)
    {
        await using var command = db.Sql(tx, $"""
            SELECT {TradeLinkColumns} {TradeLinkSource} WHERE l.id=$1 AND (l.buyer_org,l.buyer_store)=($2,$3)
            {(locked ? "FOR UPDATE OF l" : "")}
            """, id, scope.Organization, scope.Store);
        await using var rows = await command.ExecuteReaderAsync(ct);
        return await rows.ReadAsync(ct) ? ReadTradeLink(rows) : throw new PosError(404, "trade_link_not_found");
    }

    private static TradeLink ReadTradeLink(NpgsqlDataReader row) => new(row.GetGuid(0),row.GetGuid(1),row.GetString(2),
        row.GetGuid(3),row.GetString(4),row.IsDBNull(5)?null:row.GetString(5),row.GetString(6),row.GetBoolean(7),row.GetInt32(8));
    private static TradeItem ReadTradeItem(NpgsqlDataReader row) => new(row.GetGuid(0),row.GetString(1),row.GetString(2),
        row.GetString(3),row.GetDecimal(4),row.GetBoolean(5),row.GetBoolean(6),row.GetInt32(7));
    private static TradeOrder ReadTradeOrder(NpgsqlDataReader row) => new(row.GetGuid(0),row.GetGuid(1),row.GetString(2),
        row.GetString(3),row.GetString(4),row.GetInt32(5),row.IsDBNull(6)?null:row.GetString(6),row.IsDBNull(7)?null:row.GetString(7),
        row.GetDateTime(8),row.TimeOrNull(9),row.TimeOrNull(10),JsonSerializer.Deserialize<TradeOrderLine[]>(row.GetString(11))!);

    private static async Task<TradeItem?> FindTradeItem(NpgsqlConnection db,NpgsqlTransaction tx,Guid supplier,Guid item,CancellationToken ct)
    {
        await using var command = db.Sql(tx,$"SELECT {TradeItemColumns} FROM trade_items WHERE (supplier_id,id)=($1,$2)",supplier,item);
        await using var rows = await command.ExecuteReaderAsync(ct);
        return await rows.ReadAsync(ct) ? ReadTradeItem(rows) : null;
    }

    public async Task<IReadOnlyList<TradeOrder>> ListTradeOrders(HttpContext context, Guid? store, int offset, CancellationToken ct)
    {
        ValidateStockOffset(offset);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var actor = store is { } buyerStore
            ? (await Access.RequireStore(db, tx, context, configuration, buyerStore, true, ct)).Organization
            : (await RequireTradeSupplier(db, tx, context, ct)).Id;
        await using var command = db.Sql(tx, $"""
            SELECT {TradeOrderColumns} {TradeOrderSource}
            WHERE ($2 AND (l.buyer_org,l.buyer_store)=($1,$3)) OR (NOT $2 AND l.supplier_id=$1)
            ORDER BY o.created_at DESC,o.id LIMIT 25 OFFSET $4
            """, actor, store.HasValue, store ?? Guid.Empty, offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<TradeOrder> result = [];
        while (await rows.ReadAsync(ct)) result.Add(ReadTradeOrder(rows));
        return result;
    }

    public async Task<TradeOrder> CreateTradeOrder(HttpContext context, Guid store, CreateTradeOrder request, CancellationToken ct)
    {
        if (request.Id == Guid.Empty || request.Items is not {Length: >=1 and <=100} ||
            request.Items.Any(item=>item is null || item.ItemId==Guid.Empty || !IsQuantity(item.Quantity)) ||
            request.Items.Select(item=>item.ItemId).Distinct().Count()!=request.Items.Length)
            throw new PosError(400,"invalid_trade_order");
        var selection = JsonSerializer.Serialize(request.Items.OrderBy(item=>item.ItemId));
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        await LockOperation(db,tx,$"trade-order:{request.Id}",ct);
        var link = await BuyerTradeLink(db, tx, scope, request.LinkId, true, ct);
        await using (var existing = db.Sql(tx,"SELECT link_id=$2 AND selection=$3::jsonb FROM trade_orders WHERE id=$1",request.Id,link.Id,selection))
            if (await existing.ExecuteScalarAsync(ct) is bool replay)
            {
                if (!replay) throw new PosError(409,"trade_order_id_reused");
                return await FindTradeOrder(db,tx,request.Id,scope.Organization,store,ct);
            }
        if (link.Status != "approved") throw new PosError(409,"trade_link_not_approved");
        var lines = new List<TradeOrderLine>();
        foreach (var item in request.Items)
        {
            var card = await FindTradeItem(db,tx,link.SupplierId,item.ItemId,ct);
            if (card is not {Active:true}) throw new PosError(409,"trade_item_unavailable");
            ValidateLotQuantity(card.Unit,item.Quantity);
            lines.Add(new(card.Id,card.Name,card.Unit,card.Barcode,card.RequiresExpiry,card.UnitPrice,item.Quantity,null,null));
        }
        if (!IsMoney(lines.Sum(line=>line.Total))) throw new PosError(400,"invalid_trade_total");
        await db.Run(tx,ct,"INSERT INTO trade_orders (id,link_id,selection,items) VALUES ($1,$2,$3::jsonb,$4::jsonb)",
            request.Id,link.Id,selection,JsonSerializer.Serialize(lines));
        await Audit(db,tx,context,scope.Organization,store,Guid.Empty,scope.Staff,"trade.order_created",request.Id,ct);
        var result = await FindTradeOrder(db,tx,request.Id,scope.Organization,store,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<TradeOrder> DispatchTradeOrder(HttpContext context, Guid id, DispatchTradeOrder request, CancellationToken ct)
    {
        if (request.Payment is not ("paid" or "debt") || request.Items is not {Length:>=1 and <=100} ||
            request.Items.Any(item=>item is null || item.ItemId==Guid.Empty || !IsQuantity(item.Quantity) ||
                item.ExpiryDate is {} expiry && !IsBusinessDate(expiry)) ||
            request.Items.Select(item=>item.ItemId).Distinct().Count()!=request.Items.Length)
            throw new PosError(400,"invalid_trade_dispatch");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var supplier = await RequireTradeSupplier(db, tx, context, ct);
        await LockOperation(db,tx,$"trade-order:{id}",ct);
        var order = await FindTradeOrder(db,tx,id,supplier.Id,null,ct);
        var sent = request.Items.ToDictionary(item=>item.ItemId);
        if (sent.Keys.Any(item=>!order.Items.Any(row=>row.ItemId==item))) throw new PosError(400,"invalid_trade_dispatch");
        var items = order.Items.Select(line=>sent.TryGetValue(line.ItemId,out var item)
            ? line with {Delivered=item.Quantity,ExpiryDate=item.ExpiryDate}
            : line with {Delivered=0,ExpiryDate=null}).ToArray();
        foreach (var line in items.Where(line=>line.Delivered>0))
        {
            ValidateLotQuantity(line.Unit,line.Delivered!.Value);
            if (line.RequiresExpiry && line.ExpiryDate is null) throw new PosError(400,"receipt_expiry_invalid");
        }
        if (!IsMoney(items.Sum(line=>line.Total))) throw new PosError(400,"invalid_trade_total");
        if (order.Version==(long)request.ExpectedVersion+1 && order.Status=="offered" && order.Payment==request.Payment && order.Items.SequenceEqual(items))
            return order;
        if (order.Version!=request.ExpectedVersion || order.Status is not ("ordered" or "correction")) throw new PosError(409,"trade_order_changed");
        var (_,subject) = Access.ReadHost(context);
        var count = await db.Run(tx,ct,"""
            UPDATE trade_orders o SET status='offered',offered_by=$4,offered_at=statement_timestamp(),payment=$2,
                items=$3::jsonb,review_note=NULL,version=o.version+1
            FROM trade_links l WHERE o.id=$1 AND l.id=o.link_id AND l.status='approved'
            """,id,request.Payment,JsonSerializer.Serialize(items),subject);
        if (count!=1) throw new PosError(409,"trade_link_not_approved");
        var result = await FindTradeOrder(db,tx,id,supplier.Id,null,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<TradeOrder> ReviewTradeOrder(HttpContext context, Guid store, Guid id, ReviewTradeOrder request, CancellationToken ct)
    {
        if (!IsText(request.Reason,500)) throw new PosError(400,"invalid_review_reason");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db,tx,context,configuration,store,true,ct);
        await LockOperation(db,tx,$"trade-order:{id}",ct);
        var order = await FindTradeOrder(db,tx,id,scope.Organization,store,ct);
        var reason=request.Reason.Trim();
        if (order.Version==(long)request.ExpectedVersion+1 && order.Status=="correction" && order.ReviewNote==reason) return order;
        if (order.Version!=request.ExpectedVersion || order.Status!="offered") throw new PosError(409,"trade_order_changed");
        await db.Run(tx,ct,"UPDATE trade_orders SET status='correction',version=version+1,review_note=$2 WHERE id=$1",id,reason);
        await Audit(db,tx,context,scope.Organization,store,Guid.Empty,scope.Staff,"trade.delivery_returned",id,ct);
        await tx.CommitAsync(ct);
        return order with {Status="correction",Version=order.Version+1,ReviewNote=reason};
    }

    public async Task<TradeOrder> AcceptTradeOrder(HttpContext context, Guid store, Guid id, AcceptTradeOrder request, CancellationToken ct)
    {
        if (!request.ConfirmPayment || request.Payment is not ("paid" or "debt")) throw new PosError(400,"trade_payment_confirmation_required");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db,tx,context,configuration,store,true,ct);
        await LockOperation(db,tx,$"trade-order:{id}",ct);
        var order = await FindTradeOrder(db,tx,id,scope.Organization,store,ct);
        if (order.Version==(long)request.ExpectedVersion+1 && order.Status=="received" && order.Payment==request.Payment) return order;
        if (order.Version!=request.ExpectedVersion || order.Status!="offered" || order.Payment!=request.Payment)
            throw new PosError(409,"trade_order_changed");
        var link = await BuyerTradeLink(db,tx,scope,order.LinkId,true,ct);
        if (link.SupplierCode is not { } code || await ReadSupplier(db,tx,scope,code,ct) is not {Active:true})
            throw new PosError(409,"trade_link_not_approved");
        var today = await StoreDate(db,tx,scope,ct);
        var delivered = order.Items.Where(item=>item.Delivered>0).OrderBy(item=>item.ItemId).ToArray();
        await LockInventoryMembership(db,tx,scope.Organization,ct,shared:true);
        // Serialize new product/barcode mappings for this organization before posting stock and finance.
        await LockOperation(db,tx,$"trade-receive:{scope.Organization}",ct);
        List<ReceiptItem> receiptItems = [];
        foreach (var line in delivered)
        {
            if (line.ExpiryDate < today || line.RequiresExpiry && line.ExpiryDate is null)
                throw new PosError(409,"receipt_expiry_invalid");
            var productId = await MapTradeProduct(db,tx,context,scope,link,line,ct);
            receiptItems.Add(new(productId,Guid.NewGuid(),line.ExpiryDate,line.Delivered!.Value){ProposedUnitCost=line.UnitPrice});
        }
        await LockLotCreationProducts(db,tx,scope,receiptItems.Select(item=>item.ProductId),ct);
        await ValidateReceivingProducts(db,tx,scope,receiptItems.Select(item=>(item.ProductId,item.Quantity,item.ExpiryDate)),true,ct);
        var clock=DateTime.UtcNow;
        var now=new DateTime(clock.Ticks-clock.Ticks%10,DateTimeKind.Utc);
        var invoice="Заказ " + id.ToString("N");
        var body=JsonSerializer.Serialize(receiptItems);
        await db.Run(tx,ct,"""
            INSERT INTO receiving_documents (org_id,store_id,id,created_by,supplier_ref,invoice_number,invoice_date,draft_body,creation_body,status,posted_by,posted_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8::jsonb,$8::jsonb,'posted',$4,$9)
            """,scope.Organization,store,id,scope.Staff,code,invoice,today,body,now);
        var costs=CalculateReceiptCosts(receiptItems.ToArray(),receiptItems.Select(item=>
            new ReceiptCostItem(item.ProductId,item.LotId,item.ProposedUnitCost!.Value,0,0,0)).ToArray());
        var total=costs.Sum(line=>line.Total);
        await db.Run(tx,ct,"""
            INSERT INTO receipt_costs (org_id,store_id,receipt_id,receipt_version,updated_by,body,total)
            VALUES ($1,$2,$3,1,$4,$5::jsonb,$6)
            """,scope.Organization,store,id,scope.Staff,JsonSerializer.Serialize(costs),total);
        var byLot=costs.ToDictionary(line=>line.LotId,line=>line.Total);
        foreach (var item in receiptItems.OrderBy(item=>item.ProductId).ThenBy(item=>item.LotId))
            await ReceiveLot(db,tx,scope,id,item,byLot[item.LotId],now,invoice,ct);
        await RecordPostedCosts(db,tx,scope,new ReceiptCosts(id,1,"posted",total,costs),ct);
        if (request.Payment=="paid")
        {
            await LockSupplierAllocation(db,tx,scope,code,id,ct);
            await SaveSupplierPayment(db,tx,context,scope,code,new(id,total,today,invoice),ct);
            await AllocateSupplierPayment(db,tx,context,scope,code,new(id,id,[new(id,total)]),ct);
        }
        await db.Run(tx,ct,"UPDATE trade_orders SET status='received',version=version+1,received_by=$2,received_at=$3 WHERE id=$1",
            id,scope.Staff,now);
        await Audit(db,tx,context,scope.Organization,store,Guid.Empty,scope.Staff,"receipt.posted",id,ct);
        await Audit(db,tx,context,scope.Organization,store,Guid.Empty,scope.Staff,"trade.delivery_accepted",id,ct,code);
        await tx.CommitAsync(ct);
        return order with {Status="received",Version=order.Version+1,ReceivedAt=now};
    }

    private static async Task<Guid> MapTradeProduct(NpgsqlConnection db,NpgsqlTransaction tx,HttpContext context,
        StoreScope scope,TradeLink link,TradeOrderLine line,CancellationToken ct)
    {
        await using var mapping = db.Sql(tx,"""
            SELECT product_id FROM trade_item_mapping WHERE (buyer_org,buyer_store,supplier_id,item_id)=($1,$2,$3,$4)
            """,scope.Organization,scope.Store,link.SupplierId,line.ItemId);
        if (await mapping.ExecuteScalarAsync(ct) is Guid mapped) return mapped;
        Guid? existing=null;
        if (line.Barcode.Length>0)
        {
            await LockProductCode(db,tx,scope.Organization,line.Barcode,ct);
            await using var barcode = db.Sql(tx,"""
                SELECT p.id,p.unit,b.quantity_factor FROM product_barcodes b JOIN products p ON (p.org_id,p.id)=(b.org_id,b.product_id)
                WHERE (b.org_id,b.code)=($1,$2)
                """,scope.Organization,line.Barcode);
            await using var rows=await barcode.ExecuteReaderAsync(ct);
            if (await rows.ReadAsync(ct))
            {
                if (rows.GetString(1)!=line.Unit || rows.GetDecimal(2)!=1) throw new PosError(409,"trade_barcode_unit_conflict");
                existing=rows.GetGuid(0);
            }
        }
        var id=existing??Guid.NewGuid();
        if (existing is null)
        {
            var card=ValidateProductCard(id,new WriteProductCard(0,line.Name,line.Unit,line.RequiresExpiry,null,null,null,null,null,
                line.Barcode.Length==0?[]:[new(line.Barcode,1)]));
            await WriteCard(db,tx,context,scope,card,0,ct);
        }
        else
        {
            await db.Run(tx,ct,"INSERT INTO store_prices (org_id,store_id,product_id,unit_price,version) VALUES ($1,$2,$3,NULL,1) ON CONFLICT DO NOTHING",
                scope.Organization,scope.Store,id);
        }
        await db.Run(tx,ct,"INSERT INTO trade_item_mapping (buyer_org,buyer_store,supplier_id,item_id,product_id) VALUES ($1,$2,$3,$4,$5)",
            scope.Organization,scope.Store,link.SupplierId,line.ItemId,id);
        return id;
    }

    private static async Task<TradeOrder> FindTradeOrder(NpgsqlConnection db,NpgsqlTransaction tx,Guid id,Guid actor,Guid? store,CancellationToken ct)
    {
        await using var command=db.Sql(tx,$"""
            SELECT {TradeOrderColumns} {TradeOrderSource} WHERE o.id=$1
              AND (($3 AND (l.buyer_org,l.buyer_store)=($2,$4)) OR (NOT $3 AND l.supplier_id=$2))
            """,id,actor,store.HasValue,store??Guid.Empty);
        await using var rows=await command.ExecuteReaderAsync(ct);
        return await rows.ReadAsync(ct)?ReadTradeOrder(rows):throw new PosError(404,"trade_order_not_found");
    }
}
