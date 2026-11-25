using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

namespace Kasa.Api;

internal sealed partial class PosService(NpgsqlDataSource source, IConfiguration configuration, InvoiceScanner invoiceScanner)
{
    private const decimal MaxMoney = 99_999_999_999_999.99m;
    private const decimal MaxQuantity = 99_999_999_999.999m;
    private const string ReceiptMark = "Тестовый • нефискальный";

    public async Task<ShiftSummary> OpenShift(HttpContext context, OpenShift request, CancellationToken ct)
    {
        if (request.ShiftId == Guid.Empty || !IsMoney(request.OpeningCash))
            throw new PosError(400, "invalid_open_shift");

        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireCashier(db, tx, context, true, ct);
        var inserted = await db.Run(tx, ct, """
            INSERT INTO shifts (org_id, store_id, register_id, cashier_id, id, opening_cash)
            VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT DO NOTHING
            """, scope.Organization, scope.Store, scope.Register, scope.Staff, request.ShiftId, request.OpeningCash);
        var shift = await ReadShift(db, tx, scope.Organization, scope.Store, scope.Register, request.ShiftId,
            scope.Staff, ct);
        if (shift is null || shift.OpeningCash != request.OpeningCash)
            throw new PosError(409, "open_shift_conflict");
        if (inserted == 1)
            await Audit(db, tx, context, scope, "shift.opened", request.ShiftId, ct);
        await tx.CommitAsync(ct);
        return shift;
    }

    public async Task<ShiftSummary> CloseShift(HttpContext context, Guid id, CloseShift request, CancellationToken ct)
    {
        if (!IsMoney(request.CountedCash))
            throw new PosError(400, "invalid_counted_cash");

        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireCashier(db, tx, context, true, ct);
        var current = await ReadShift(db, tx, scope.Organization, scope.Store, scope.Register, id, scope.Staff, ct)
            ?? throw new PosError(404, "shift_not_found");
        if (current.ClosedAt is null && current.OpenCartCount != 0)
            throw new PosError(409, "shift_has_parked_carts");
        var updated = await db.Run(tx, ct, """
            UPDATE shifts SET closed_at = now(), counted_cash = $6
            WHERE (org_id, store_id, register_id, id, cashier_id) = ($1, $2, $3, $4, $5) AND closed_at IS NULL
            """, scope.Organization, scope.Store, scope.Register, id, scope.Staff, request.CountedCash);
        var shift = await ReadShift(db, tx, scope.Organization, scope.Store, scope.Register, id, scope.Staff, ct)
            ?? throw new PosError(404, "shift_not_found");
        if (shift.CountedCash != request.CountedCash)
            throw new PosError(409, "closed_shift_conflict");
        if (updated == 1)
            await Audit(db, tx, context, scope, "shift.closed", id, ct);
        await tx.CommitAsync(ct);
        return shift;
    }

    public async Task<ShiftSummary> RecoverCloseShift(HttpContext context, Guid store, Guid register, Guid id,
        RecoverCloseShift request, CancellationToken ct)
    {
        if (!IsMoney(request.CountedCash) || !IsText(request.Reason, 500))
            throw new PosError(400, "invalid_shift_recovery");

        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct, "shift_not_found");
        await Access.LockRegister(db, tx, register, ct);
        var current = await ReadShift(db, tx, scope.Organization, store, register, id, null, ct)
            ?? throw new PosError(404, "shift_not_found");
        await using var priorRecovery = db.Sql(tx, """
            SELECT recovered_by IS NOT NULL FROM shifts
            WHERE (org_id, store_id, register_id, id) = ($1, $2, $3, $4)
            """, scope.Organization, store, register, id);
        var recovered = await priorRecovery.ExecuteScalarAsync(ct) is true;
        if (current.ClosedAt is not null)
        {
            if (recovered && current.CountedCash == request.CountedCash)
                return current;
            throw new PosError(409, "shift_recovery_conflict");
        }

        await using var recoverable = db.Sql(tx, """
            SELECT NOT r.active OR NOT (s.active AND a.active AND EXISTS (
                SELECT 1 FROM cashier_registers cr
                WHERE (cr.org_id, cr.store_id, cr.register_id, cr.staff_id) =
                      (sh.org_id, sh.store_id, sh.register_id, sh.cashier_id)))
            FROM shifts sh
            JOIN registers r ON (r.org_id, r.store_id, r.id) = (sh.org_id, sh.store_id, sh.register_id)
            JOIN staff s ON (s.org_id, s.id) = (sh.org_id, sh.cashier_id)
            JOIN staff_stores a ON (a.org_id, a.store_id, a.staff_id) = (sh.org_id, sh.store_id, sh.cashier_id)
            WHERE (sh.org_id, sh.store_id, sh.register_id, sh.id) = ($1, $2, $3, $4)
            """, scope.Organization, store, register, id);
        if (await recoverable.ExecuteScalarAsync(ct) is not true)
            throw new PosError(409, "shift_recovery_not_required");

        var reason = request.Reason.Trim();
        List<Guid> cancelledCarts = [];
        await using (var carts = db.Sql(tx, """
            UPDATE parked_carts SET status = 'cancelled', cancel_reason = $5, version = version + 1
            WHERE (org_id, store_id, register_id, shift_id) = ($1, $2, $3, $4) AND status = 'parked'
            RETURNING id
            """, scope.Organization, store, register, id, reason))
        await using (var rows = await carts.ExecuteReaderAsync(ct))
        {
            while (await rows.ReadAsync(ct))
                cancelledCarts.Add(rows.GetGuid(0));
        }
        foreach (var cart in cancelledCarts)
            await Audit(db, tx, context, scope.Organization, store, register, scope.Staff, "cart.cancelled", cart, ct);

        var updated = await db.Run(tx, ct, """
            UPDATE shifts SET closed_at = statement_timestamp(), counted_cash = $5,
                recovered_by = $6, recovery_reason = $7
            WHERE (org_id, store_id, register_id, id) = ($1, $2, $3, $4) AND closed_at IS NULL
            """, scope.Organization, store, register, id, request.CountedCash, scope.Staff, reason);
        if (updated != 1)
            throw new PosError(409, "shift_recovery_conflict");
        await Audit(db, tx, context, scope.Organization, store, register, scope.Staff, "shift.recovered", id, ct);
        var result = await ReadShift(db, tx, scope.Organization, store, register, id, null, ct)
            ?? throw new InvalidOperationException("Recovered shift missing.");
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<ShiftSummary> GetShift(HttpContext context, Guid id, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireCashier(db, tx, context, false, ct);
        return await ReadShift(db, tx, scope.Organization, scope.Store, scope.Register, id, scope.Staff, ct)
            ?? throw new PosError(404, "shift_not_found");
    }

    public async Task<ShiftSummary?> GetActiveShift(HttpContext context, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireCashier(db, tx, context, false, ct);
        return await ReadShift(db, tx, scope.Organization, scope.Store, scope.Register, null, scope.Staff, ct);
    }

    public async Task<ShiftSummary> GetAdminShift(HttpContext context, Guid store, Guid register, Guid id, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct, "shift_not_found");
        return await ReadShift(db, tx, scope.Organization, store, register, id, null, ct)
            ?? throw new PosError(404, "shift_not_found");
    }

    private const string ShiftExpectedCashSql = "s.opening_cash + paid.cash - returned.cash + movements.incoming - movements.outgoing";

    private const string ShiftMoneyJoins = """
            CROSS JOIN LATERAL (
                SELECT coalesce(sum(total) FILTER (WHERE method = 'cash'), 0) AS cash,
                       coalesce(sum(total) FILTER (WHERE method = 'manualCashless'), 0) AS cashless,
                       count(*) AS count
                FROM sales
                WHERE (org_id, store_id, register_id, shift_id) = (s.org_id, s.store_id, s.register_id, s.id)
            ) paid
            CROSS JOIN LATERAL (
                SELECT coalesce(sum(total) FILTER (WHERE method = 'cash'), 0) AS cash,
                       coalesce(sum(total) FILTER (WHERE method = 'manualCashless'), 0) AS cashless,
                       count(*) AS count
                FROM refunds
                WHERE (org_id, store_id, register_id, shift_id) = (s.org_id, s.store_id, s.register_id, s.id)
            ) returned
            CROSS JOIN LATERAL (
                SELECT coalesce(sum(amount) FILTER (WHERE direction = 'in'), 0) AS incoming,
                       coalesce(sum(amount) FILTER (WHERE direction = 'out'), 0) AS outgoing
                FROM cash_movements
                WHERE (org_id, store_id, register_id, shift_id) = (s.org_id, s.store_id, s.register_id, s.id)
            ) movements
            """;

    private static async Task<ShiftSummary?> ReadShift(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid organization, Guid store, Guid register, Guid? id, Guid? cashier, CancellationToken ct)
    {
        await using var command = db.Sql(tx, $"""
            SELECT s.opened_at, s.closed_at, s.opening_cash, s.counted_cash,
                   paid.cash, paid.cashless, paid.count, returned.cash, returned.cashless, returned.count,
                   movements.incoming, movements.outgoing, pending.count, {ShiftExpectedCashSql}, s.id,
                   nullif(btrim(c.display_name), ''), r.name
            FROM shifts s
            JOIN staff c ON (c.org_id,c.id)=(s.org_id,s.cashier_id)
            JOIN registers r ON (r.org_id,r.store_id,r.id)=(s.org_id,s.store_id,s.register_id)
            {ShiftMoneyJoins}
            CROSS JOIN LATERAL (
                SELECT count(*) AS count FROM parked_carts
                WHERE (org_id, store_id, register_id, shift_id) = (s.org_id, s.store_id, s.register_id, s.id)
                    AND status = 'parked' AND expires_at > statement_timestamp()
            ) pending
            WHERE (s.org_id, s.store_id, s.register_id) = ($1, $2, $3)
              AND CASE WHEN $7 THEN s.closed_at IS NULL ELSE s.id = $4 END
              AND ($5 OR s.cashier_id = $6)
            """, organization, store, register, id ?? Guid.Empty, cashier is null, cashier ?? Guid.Empty, id is null);
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct))
            return null;
        var opening = rows.GetDecimal(2);
        var counted = rows.DecimalOrNull(3);
        var cash = rows.GetDecimal(4);
        var cashRefunds = rows.GetDecimal(7);
        var cashIn = rows.GetDecimal(10);
        var cashOut = rows.GetDecimal(11);
        var expected = rows.GetDecimal(13);
        var showCash = cashier is null || counted.HasValue;
        return new ShiftSummary(rows.GetGuid(14), rows.GetDateTime(0), rows.TimeOrNull(1), opening, showCash ? cash : null,
            rows.GetDecimal(5), showCash ? expected : null, counted, counted - expected, rows.GetInt64(6))
        {
            CashRefunds = showCash ? cashRefunds : null,
            ManualCashlessRefunds = rows.GetDecimal(8),
            RefundCount = rows.GetInt64(9),
            CashIn = showCash ? cashIn : null,
            CashOut = showCash ? cashOut : null,
            OpenCartCount = rows.GetInt64(12),
            CashierName = rows.IsDBNull(15) ? null : rows.GetString(15),
            RegisterName = rows.GetString(16)
        };
    }

    public async Task<SaleResult> CreateSale(HttpContext context, CreateSale request, CancellationToken ct)
    {
        var items = ValidateSale(request);
        var discount = ValidateManualDiscount(request.Discount);
        var checkout = new
        {
            request.ShiftId,
            request.Method,
            Tendered = request.Tendered?.ToString("G29", CultureInfo.InvariantCulture),
            Items = items.Select(item => new
            {
                item.ProductId, item.LotId, item.PriceVersion,
                Quantity = item.Quantity.ToString("G29", CultureInfo.InvariantCulture)
            })
        };
        var fingerprint = discount is null && request.CartId is null
            ? JsonSerializer.SerializeToUtf8Bytes(checkout)
            : JsonSerializer.SerializeToUtf8Bytes(new
            {
                checkout, request.CartId, request.CartVersion,
                Discount = discount is null ? null : new
                {
                    discount.Kind, discount.Reason,
                    Value = discount.Value.ToString("G29", CultureInfo.InvariantCulture)
                }
            });
        // Keep the historical fingerprint byte-for-byte for requests without a promotion.
        if (items.Any(item => item.PromotionVersion.HasValue))
            fingerprint = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Checkout = Convert.ToHexString(SHA256.HashData(fingerprint)),
                PromotionVersions = items.Select(item => item.PromotionVersion)
            });
        if (items.Any(item => item.LotPriceVersion.HasValue))
            fingerprint = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Checkout = Convert.ToHexString(SHA256.HashData(fingerprint)),
                LotPriceVersions = items.Select(item => item.LotPriceVersion)
            });
        if (items.Any(item => item.PriceLabelId.HasValue))
            fingerprint = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Checkout = Convert.ToHexString(SHA256.HashData(fingerprint)),
                PriceLabelIds = items.Select(item => item.PriceLabelId)
            });
        var digest = SHA256.HashData(fingerprint);

        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireCashier(db, tx, context, true, ct);
        var existing = await ReadSale(db, tx, scope.Organization, scope.Store, scope.Register, scope.Staff,
            request.OperationId, ct);
        if (existing is not null)
        {
            if (!CryptographicOperations.FixedTimeEquals(existing.Value.Digest, digest))
                throw new PosError(409, "operation_id_reused");
            return existing.Value.Sale;
        }

        await RequireOpenShift(db, tx, scope, request.ShiftId, ct);
        if (request.CartId is { } cartId)
            await RequireCheckoutCart(db, tx, scope, request.ShiftId, cartId, request.CartVersion!.Value, items, ct);

        // The order is shared across registers so that two sales lock the same lots in the same order.
        var lines = new List<SaleLine>(items.Length);
        foreach (var item in items)
            lines.Add(await DebitLot(db, tx, scope, item, ct));

        var promotionalDiscount = ApplyQuantityPromotions(lines);
        if (discount is not null && promotionalDiscount > 0)
            throw new PosError(409, "quantity_promotion_discount_conflict");
        if (discount is not null)
            ApplyManualDiscount(lines, discount);
        var discountReason = discount?.Reason ?? (promotionalDiscount > 0 ? "2+1" : null);
        var total = lines.Sum(line => line.LineTotal);
        if (!IsMoney(total) || total == 0)
            throw new PosError(400, "invalid_sale_total");
        if (request.Tendered < total)
            throw new PosError(400, "cash_tendered_below_total");
        var change = request.Tendered - total;
        var created = DateTime.UtcNow;
        // PostgreSQL timestamps have microsecond precision. Return the same timestamp on a retry.
        created = created.AddTicks(-(created.Ticks % 10));
        var inserted = await db.Run(tx, ct, """
            INSERT INTO sales (org_id, store_id, register_id, id, shift_id, cashier_id, method,
                               total, tendered, change_due, request_digest, created_at, discount_reason)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, NULLIF($13, ''))
            ON CONFLICT DO NOTHING
            """, scope.Organization, scope.Store, scope.Register, request.OperationId, request.ShiftId,
            scope.Staff, request.Method, total, request.Tendered, change, digest, created, discountReason ?? "");
        if (inserted != 1)
            throw new PosError(409, "operation_id_reused");

        foreach (var line in lines)
        {
            await db.Run(tx, ct, """
                INSERT INTO sale_lines (org_id, store_id, register_id, sale_id, product_id, lot_id,
                                        name, unit, quantity, unit_price, line_total, discount_amount, price_version,
                                        inventory_cost, promotion_version, lot_price_version)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16)
                """, scope.Organization, scope.Store, scope.Register, request.OperationId, line.ProductId,
                line.LotId, line.Name, line.Unit, line.Quantity, line.UnitPrice, line.LineTotal,
                line.DiscountAmount, line.PriceVersion, line.InventoryCost, line.PromotionVersion, line.LotPriceVersion);
        }
        foreach (var item in items.Where(item => item.PriceLabelId.HasValue))
        {
            var consumed = await db.Run(tx, ct, """
                UPDATE weighed_price_labels SET sold_register_id = $4, sold_sale_id = $5
                WHERE (org_id, store_id, id) = ($1, $2, $3) AND sold_sale_id IS NULL
                """, scope.Organization, scope.Store, item.PriceLabelId, scope.Register, request.OperationId);
            if (consumed != 1)
                throw new PosError(409, "weighed_price_label_unavailable");
        }
        if (request.CartId is { } soldCart)
            await MarkCartSold(db, tx, context, scope, request.ShiftId, soldCart, request.OperationId, ct);
        await Audit(db, tx, context, scope, "sale.committed", request.OperationId, ct);
        await tx.CommitAsync(ct);
        return new SaleResult(request.OperationId, request.ShiftId, request.Method, total, request.Tendered,
            change, created, lines, ReceiptMark) { DiscountReason = discountReason };
    }

    private static SaleItem[] ValidateSale(CreateSale request)
    {
        if (request.OperationId == Guid.Empty || request.ShiftId == Guid.Empty ||
            (request.CartId is null) != (request.CartVersion is null) || request.CartId == Guid.Empty ||
            request.CartVersion is <= 0 or int.MaxValue ||
            request.Method is not ("cash" or "manualCashless"))
            throw new PosError(400, "invalid_sale");
        if (request.Method == "cash" ? request.Tendered is not decimal tendered || !IsMoney(tendered)
            : request.Tendered is not null)
            throw new PosError(400, "invalid_tendered_for_method");

        return ValidateBasketItems(request.Items);
    }

    private static SaleItem[] ValidateBasketItems(SaleItem[] items)
    {
        if (items is not { Length: >= 1 and <= 100 })
            throw new PosError(400, "invalid_sale_item");
        var distinct = new HashSet<(Guid, Guid)>();
        foreach (var item in items)
        {
            if (item is null || item.ProductId == Guid.Empty || item.LotId == Guid.Empty || item.PriceVersion < 1 ||
                item.PromotionVersion is <= 0 || item.LotPriceVersion is <= 0 || item.PriceLabelId == Guid.Empty ||
                !IsQuantity(item.Quantity) ||
                !distinct.Add((item.ProductId, item.LotId)))
                throw new PosError(400, "invalid_sale_item");
        }
        return items.OrderBy(item => item.ProductId).ThenBy(item => item.LotId).ToArray();
    }

    private static async Task<SaleLine> DebitLot(NpgsqlConnection db, NpgsqlTransaction tx, RegisterScope scope,
        SaleItem item, CancellationToken ct)
    {
        await LockProduct(db, tx, scope.Organization, item.ProductId, false, ct);
        await using var command = db.Sql(tx, """
            SELECT p.name, p.unit, p.requires_expiry, coalesce(markdown.unit_price, sp.unit_price), sp.version,
                   CASE WHEN markdown.version IS NULL AND promo.enabled AND p.unit = 'piece' THEN promo.version END,
                   markdown.version, label.weight, label.printed_total, label.sold_sale_id IS NOT NULL
            FROM products p JOIN store_prices sp ON (sp.org_id, sp.product_id) = (p.org_id, p.id)
            LEFT JOIN store_quantity_promotions promo ON (promo.org_id, promo.store_id, promo.product_id) =
                                                        (sp.org_id, sp.store_id, sp.product_id)
            LEFT JOIN active_lot_markdowns markdown ON (markdown.org_id, markdown.store_id, markdown.product_id, markdown.lot_id) =
                                                       (sp.org_id, sp.store_id, sp.product_id, $4)
            LEFT JOIN weighed_price_labels label ON (label.org_id, label.store_id, label.product_id, label.lot_id, label.id) =
                                                   (sp.org_id, sp.store_id, sp.product_id, $4, $5)
            WHERE (p.org_id, sp.store_id, p.id) = ($1, $2, $3) AND sp.active
            """, scope.Organization, scope.Store, item.ProductId, item.LotId, item.PriceLabelId ?? Guid.Empty);
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct))
            throw new PosError(404, "product_not_found");
        var name = rows.GetString(0);
        var unit = rows.GetString(1);
        var requiresExpiry = rows.GetBoolean(2);
        if (rows.IsDBNull(3))
            throw new PosError(409, "sale_price_not_set");
        var price = rows.GetDecimal(3);
        if (rows.GetInt32(4) != item.PriceVersion)
            throw new PosError(409, "price_changed");
        var lotPriceVersion = rows.IsDBNull(6) ? (int?)null : rows.GetInt32(6);
        if (lotPriceVersion != item.LotPriceVersion)
            throw new PosError(409, "lot_price_changed");
        var promotion = rows.IsDBNull(5) ? (int?)null : rows.GetInt32(5);
        if (promotion != item.PromotionVersion)
            throw new PosError(409, "quantity_promotion_changed");
        var lineTotal = GetCheckoutLineTotal(unit, price, item.Quantity);
        ValidateCheckoutPriceLabel(item, unit, lineTotal, rows.DecimalOrNull(7), rows.DecimalOrNull(8), rows.GetBoolean(9));
        await rows.CloseAsync();

        await using var debit = db.Sql(tx, """
            WITH target AS (
                SELECT quantity + quarantine_quantity AS before_quantity,
                       kasa_weighted_cost_delta(inventory_value, quantity + quarantine_quantity, -$5) AS cost_delta
                FROM stock_lots WHERE (org_id, store_id, product_id, id) = ($1, $2, $3, $4)
                  AND quantity >= $5 AND NOT quarantined
                  AND (NOT $6 OR expiry_date IS NOT NULL)
                  AND (expiry_date IS NULL OR expiry_date >= (statement_timestamp() AT TIME ZONE $7)::date)
                FOR UPDATE
            )
            UPDATE stock_lots l
            SET quantity = l.quantity - $5,
                inventory_value = kasa_stock_value_after(l.inventory_value, t.before_quantity,
                    t.before_quantity - $5, t.cost_delta)
            FROM target t WHERE (l.org_id, l.store_id, l.product_id, l.id) = ($1, $2, $3, $4)
            RETURNING -t.cost_delta
            """, scope.Organization, scope.Store, item.ProductId, item.LotId, item.Quantity, requiresExpiry,
            scope.TimeZone);
        await using var debitRows = await debit.ExecuteReaderAsync(ct);
        if (!await debitRows.ReadAsync(ct))
            throw new PosError(409, "lot_not_sellable_or_insufficient_stock");
        return new SaleLine(item.ProductId, item.LotId, name, unit, item.Quantity, price, lineTotal)
            {
                PriceVersion = item.PriceVersion, InventoryCost = debitRows.DecimalOrNull(0),
                PromotionVersion = promotion, LotPriceVersion = lotPriceVersion, PriceLabelId = item.PriceLabelId
            };
    }

    public async Task<SaleResult> GetSale(HttpContext context, Guid id, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireCashier(db, tx, context, false, ct);
        var saved = await ReadSale(db, tx, scope.Organization, scope.Store, scope.Register, scope.Staff, id, ct)
            ?? throw new PosError(404, "sale_not_found");
        return saved.Sale;
    }

    private static async Task<(SaleResult Sale, byte[] Digest)?> ReadSale(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid org, Guid store, Guid register, Guid? cashier, Guid id, CancellationToken ct)
    {
        await using var command = db.Sql(tx, """
            SELECT p.shift_id, p.method, p.total, p.tendered, p.change_due, p.created_at, p.request_digest,
                   l.product_id, l.lot_id, l.name, l.unit, l.quantity, l.unit_price, l.line_total,
                   l.discount_amount, l.price_version, p.discount_reason, l.promotion_version, l.lot_price_version, label.id
            FROM sales p JOIN sale_lines l ON (l.org_id, l.store_id, l.register_id, l.sale_id) =
                                             (p.org_id, p.store_id, p.register_id, p.id)
            LEFT JOIN weighed_price_labels label
                ON (label.org_id, label.store_id, label.sold_register_id, label.sold_sale_id, label.product_id, label.lot_id) =
                    (l.org_id, l.store_id, l.register_id, l.sale_id, l.product_id, l.lot_id)
            WHERE (p.org_id, p.store_id, p.register_id, p.id) = ($1, $2, $3, $4)
              AND ($5 OR p.cashier_id = $6)
            """, org, store, register, id, cashier is null, cashier ?? Guid.Empty);
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct))
            return null;
        List<SaleLine> lines = [];
        var sale = new SaleResult(id, rows.GetGuid(0), rows.GetString(1), rows.GetDecimal(2), rows.DecimalOrNull(3),
            rows.DecimalOrNull(4), rows.GetDateTime(5), lines, ReceiptMark)
            { DiscountReason = rows.IsDBNull(16) ? null : rows.GetString(16) };
        var digest = rows.GetFieldValue<byte[]>(6);
        do
        {
            lines.Add(new SaleLine(rows.GetGuid(7), rows.GetGuid(8), rows.GetString(9), rows.GetString(10),
                rows.GetDecimal(11), rows.GetDecimal(12), rows.GetDecimal(13))
            {
                DiscountAmount = rows.GetDecimal(14), PriceVersion = rows.IsDBNull(15) ? null : rows.GetInt32(15),
                PromotionVersion = rows.IsDBNull(17) ? null : rows.GetInt32(17),
                LotPriceVersion = rows.IsDBNull(18) ? null : rows.GetInt32(18),
                PriceLabelId = rows.IsDBNull(19) ? null : rows.GetGuid(19)
            });
        } while (await rows.ReadAsync(ct));
        return (sale with { Lines = lines.OrderBy(line => line.ProductId).ThenBy(line => line.LotId).ToArray() }, digest);
    }

    private static async Task RequireOpenShift(NpgsqlConnection db, NpgsqlTransaction tx, RegisterScope scope,
        Guid shiftId, CancellationToken ct)
    {
        await using var open = db.Sql(tx, """
            SELECT 1 FROM shifts
            WHERE (org_id, store_id, register_id, id, cashier_id) = ($1, $2, $3, $4, $5) AND closed_at IS NULL
            """, scope.Organization, scope.Store, scope.Register, shiftId, scope.Staff);
        if (await open.ExecuteScalarAsync(ct) is null)
            throw new PosError(409, "active_shift_required");
    }

    private static bool IsText(string? value, int limit) =>
        value?.Trim() is { Length: > 0 } trimmed && trimmed.Length <= limit && !trimmed.Contains('\0');

    private static bool IsQuantity(decimal value) =>
        value > 0 && value <= MaxQuantity && value == decimal.Round(value, 3);

    private static bool IsMoney(decimal value) => value >= 0 && value <= MaxMoney && value == decimal.Round(value, 2);

    private static Task<int> Audit(NpgsqlConnection db, NpgsqlTransaction tx, HttpContext context,
        RegisterScope scope, string action, Guid id, CancellationToken ct) =>
        Audit(db, tx, context, scope.Organization, scope.Store, scope.Register, scope.Staff, action, id, ct);

    private static Task<int> Audit(NpgsqlConnection db, NpgsqlTransaction tx, HttpContext context,
        Guid org, Guid store, Guid register, Guid staff, string action, Guid id, CancellationToken ct, string objectCode = "") =>
        Audit(db, tx, context.TraceIdentifier, org, store, register, staff, action, id, ct, objectCode);

    private static Task<int> Audit(NpgsqlConnection db, NpgsqlTransaction tx, string requestId,
        Guid org, Guid store, Guid register, Guid staff, string action, Guid id, CancellationToken ct, string objectCode = "") =>
        db.Run(tx, ct, """
            INSERT INTO audit_events (org_id, store_id, register_id, staff_id, action, object_id, request_id, object_code)
            VALUES ($1, $2, NULLIF($3, '00000000-0000-0000-0000-000000000000'::uuid), $4, $5, $6, $7, NULLIF($8, ''))
            """, org, store, register, staff, action, id, requestId, objectCode);
}
