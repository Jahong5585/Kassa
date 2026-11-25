namespace Kasa.Api;

public sealed record ClosedShiftReportItem(Guid ShiftId, Guid RegisterId, string RegisterName,
    Guid CashierId, string CashierSubject, DateTime OpenedAt, DateTime? ClosedAt, decimal OpeningCash,
    long SaleCount, long RefundCount, decimal CashSales, decimal ManualCashlessSales, decimal CashRefunds,
    decimal ManualCashlessRefunds, decimal CashIn, decimal CashOut, decimal ExpectedCash, decimal? CountedCash)
{
    public decimal? CashDifference => CountedCash - ExpectedCash;
    public string Status => ClosedAt is null ? "open" : "closed";
}

public sealed record CashierReportAmounts(long SaleCount, long RefundCount, decimal CashSales,
    decimal ManualCashlessSales, decimal CashRefunds, decimal ManualCashlessRefunds, decimal CashIn, decimal CashOut)
{
    public decimal NetSales => CashSales + ManualCashlessSales - CashRefunds - ManualCashlessRefunds;
}

public sealed record CashierReportItem(Guid CashierId, string Subject, long ShiftCount,
    CashierReportAmounts Amounts, decimal CashDifference);

public sealed record StoreShiftReport<T>(Guid StoreId, string TimeZone, DateOnly From, DateOnly To,
    DateTime GeneratedAt, IReadOnlyList<T> Items, int? NextOffset);

public sealed record StoreShiftRefund(Guid OperationId, Guid SourceRegisterId, Guid SaleId, Guid ShiftId,
    DateTime CreatedAt, string Method, decimal Total, string Reason);

internal sealed partial class PosService
{
    private const int ShiftReportPageSize = 25;

    private static void ValidateShiftReport(DateOnly from, DateOnly to, Guid? register, Guid? cashier, int offset)
    {
        if (!IsValidReportPeriod(from, to) || register == Guid.Empty || cashier == Guid.Empty
            || offset is < 0 or > 1_000_000)
            throw new PosError(400, "invalid_shift_report_filter");
    }

    private const string ShiftReportSource = """
        FROM shifts s
        JOIN registers r ON (r.org_id, r.store_id, r.id) = (s.org_id, s.store_id, s.register_id)
        JOIN staff a ON (a.org_id, a.id) = (s.org_id, s.cashier_id)
        """;

    private const string ShiftReportBounds = """
        (s.org_id, s.store_id) = ($1, $2)
        AND coalesce(s.closed_at, s.opened_at) >= ($4::timestamp AT TIME ZONE $3)
        AND coalesce(s.closed_at, s.opened_at) < (($5::date + 1)::timestamp AT TIME ZONE $3)
        AND ($6 OR s.register_id = $7) AND ($8 OR s.cashier_id = $9)
        """;

    public async Task<StoreShiftReport<ClosedShiftReportItem>> GetStoreShiftReport(HttpContext context, Guid store,
        DateOnly from, DateOnly to, Guid? register, Guid? cashier, int offset, string? status, string? difference,
        CancellationToken ct)
    {
        ValidateShiftReport(from, to, register, cashier, offset);
        status ??= "closed";
        difference ??= "all";
        if (status is not ("closed" or "open" or "all") || difference is not ("all" or "zero" or "nonzero" or "shortage" or "overage"))
            throw new PosError(400, "invalid_shift_report_filter");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        var nameSql = "coalesce(nullif(btrim(a.display_name), ''), 'Кассир')";
        await using var command = db.Sql(tx, $"""
            SELECT s.id, s.register_id, r.name, s.cashier_id, {nameSql}, s.opened_at, s.closed_at,
                s.opening_cash, paid.count, returned.count, paid.cash, paid.cashless, returned.cash,
                returned.cashless, movements.incoming, movements.outgoing, {ShiftExpectedCashSql}, s.counted_cash
            {ShiftReportSource}
            {ShiftMoneyJoins}
            CROSS JOIN LATERAL (SELECT s.counted_cash - ({ShiftExpectedCashSql}) AS amount) diff
            WHERE {ShiftReportBounds}
              AND ($10 = 'all' OR ($10 = 'closed') = (s.closed_at IS NOT NULL))
              AND CASE $11 WHEN 'zero' THEN diff.amount = 0 WHEN 'nonzero' THEN diff.amount <> 0
                   WHEN 'shortage' THEN diff.amount < 0 WHEN 'overage' THEN diff.amount > 0 ELSE true END
            ORDER BY coalesce(s.closed_at, s.opened_at) DESC, s.register_id, s.id
            LIMIT $12 OFFSET $13
            """, scope.Organization, store, scope.TimeZone, from, to, register is null, register ?? Guid.Empty,
            cashier is null, cashier ?? Guid.Empty, status, difference, ShiftReportPageSize + 1, offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<ClosedShiftReportItem> items = [];
        while (await rows.ReadAsync(ct))
            items.Add(new(rows.GetGuid(0), rows.GetGuid(1), rows.GetString(2), rows.GetGuid(3), rows.GetString(4),
                rows.GetDateTime(5), rows.TimeOrNull(6), rows.GetDecimal(7), rows.GetInt64(8), rows.GetInt64(9),
                rows.GetDecimal(10), rows.GetDecimal(11), rows.GetDecimal(12), rows.GetDecimal(13),
                rows.GetDecimal(14), rows.GetDecimal(15), rows.GetDecimal(16), rows.DecimalOrNull(17)));
        return ShiftReportPage(scope, from, to, items, offset);
    }

    public async Task<StoreShiftReport<CashierReportItem>> GetStoreCashierReport(HttpContext context, Guid store,
        DateOnly from, DateOnly to, Guid? register, Guid? cashier, int offset, CancellationToken ct)
    {
        ValidateShiftReport(from, to, register, cashier, offset);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        await using var command = db.Sql(tx, $"""
            SELECT s.cashier_id, coalesce(nullif(btrim(a.display_name), ''), 'Кассир'), count(*),
                sum(paid.count)::bigint, sum(returned.count)::bigint, sum(paid.cash), sum(paid.cashless),
                sum(returned.cash), sum(returned.cashless), sum(movements.incoming), sum(movements.outgoing),
                coalesce(sum(s.counted_cash - ({ShiftExpectedCashSql})), 0)
            {ShiftReportSource}
            {ShiftMoneyJoins}
            WHERE {ShiftReportBounds}
            GROUP BY s.cashier_id, a.display_name
            ORDER BY 2, 1
            LIMIT $10 OFFSET $11
            """, scope.Organization, store, scope.TimeZone, from, to, register is null, register ?? Guid.Empty,
            cashier is null, cashier ?? Guid.Empty, ShiftReportPageSize + 1, offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<CashierReportItem> items = [];
        while (await rows.ReadAsync(ct))
            items.Add(new(rows.GetGuid(0), rows.GetString(1), rows.GetInt64(2),
                new(rows.GetInt64(3), rows.GetInt64(4), rows.GetDecimal(5), rows.GetDecimal(6), rows.GetDecimal(7),
                    rows.GetDecimal(8), rows.GetDecimal(9), rows.GetDecimal(10)), rows.GetDecimal(11)));
        return ShiftReportPage(scope, from, to, items, offset);
    }

    private static StoreShiftReport<T> ShiftReportPage<T>(StoreScope scope, DateOnly from, DateOnly to,
        List<T> items, int offset)
    {
        var hasNext = items.Count > ShiftReportPageSize;
        if (hasNext)
            items.RemoveAt(ShiftReportPageSize);
        return new(scope.Store, scope.TimeZone, from, to, DateTime.UtcNow, items,
            hasNext ? offset + ShiftReportPageSize : null);
    }

    public async Task<IReadOnlyList<StoreShiftRefund>> GetStoreShiftRefunds(HttpContext context, Guid store,
        Guid register, Guid shift, int offset, CancellationToken ct)
    {
        if (offset is < 0 or > 1_000_000)
            throw new PosError(400, "invalid_offset");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        await using var command = db.Sql(tx, """
            SELECT id, source_register_id, sale_id, created_at, method, total, reason
            FROM refunds WHERE (org_id, store_id, register_id, shift_id) = ($1, $2, $3, $4)
            ORDER BY created_at DESC, id LIMIT 25 OFFSET $5
            """, scope.Organization, store, register, shift, offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<StoreShiftRefund> items = [];
        while (await rows.ReadAsync(ct))
            items.Add(new(rows.GetGuid(0), rows.GetGuid(1), rows.GetGuid(2), shift, rows.GetDateTime(3), rows.GetString(4),
                rows.GetDecimal(5), rows.GetString(6)));
        return items;
    }
}
