namespace Kasa.Api;

internal sealed partial class PosService
{
    public async Task<SupplierSettlementReport> GetSupplierPeriodReport(HttpContext context, Guid store,
        string? code, int offset, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (!IsValidReportPeriod(from, to) || offset is < 0 or > 1_000_000)
            throw new PosError(400, "invalid_supplier_report_period");
        if (code is not null) code = SupplierCode(code);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        await using var cmd = db.Sql(tx, """
            WITH bounds AS (
                SELECT ($4::timestamp AT TIME ZONE $3) AS start_at,
                    LEAST(statement_timestamp(), (($5::date+1)::timestamp AT TIME ZONE $3)) AS end_at,
                    LEAST($5::date, (statement_timestamp() AT TIME ZONE $3)::date) AS as_of
            ), cards AS (
                SELECT org_id,store_id,code,name,active FROM suppliers
                WHERE (org_id,store_id)=($1,$2) AND ($6='' OR code=$6)
                ORDER BY code LIMIT 26 OFFSET $7
            ), payments AS (
                SELECT p.* FROM supplier_payments p JOIN cards c
                  ON (c.org_id,c.store_id,c.code)=(p.org_id,p.store_id,p.supplier_code)
                CROSS JOIN bounds b WHERE p.payment_date<=b.as_of AND p.created_at<b.end_at
            ), allocations AS (
                SELECT a.* FROM supplier_payment_allocations a JOIN payments p
                    ON (p.org_id,p.store_id,p.supplier_code,p.id)=(a.org_id,a.store_id,a.supplier_code,a.payment_id)
                CROSS JOIN bounds b
                LEFT JOIN supplier_payment_allocation_reversals r
                  ON (r.org_id,r.store_id,r.supplier_code,r.allocation_id)=(a.org_id,a.store_id,a.supplier_code,a.id)
                     AND r.reversed_at<b.end_at
                WHERE a.allocated_at<b.end_at AND r.id IS NULL
            ), allocation_lines AS (
                SELECT a.payment_id, a.supplier_code, l.receipt_id, l.amount
                FROM allocations a JOIN supplier_payment_allocation_lines l
                  ON (l.org_id,l.store_id,l.supplier_code,l.allocation_id)=(a.org_id,a.store_id,a.supplier_code,a.id)
            ), posted AS (
                SELECT r.org_id,r.store_id,r.id,c.code,r.posted_at FROM receiving_documents r JOIN cards c
                  ON (c.org_id,c.store_id,c.code)=(r.org_id,r.store_id,upper(r.supplier_ref))
                CROSS JOIN bounds b WHERE r.status='posted' AND r.posted_at<b.end_at
            ), credits AS (
                SELECT p.code, p.id, sr.credit_amount, op.created_at
                FROM posted p JOIN supplier_returns sr ON (sr.org_id,sr.store_id,sr.receipt_id)=(p.org_id,p.store_id,p.id)
                JOIN stock_operations op ON (op.org_id,op.store_id,op.id)=(sr.org_id,sr.store_id,sr.id)
                CROSS JOIN bounds b WHERE op.created_at<b.end_at
            ), transfers AS (
                SELECT c.* FROM supplier_credit_transfers c
                JOIN cards s ON (s.org_id,s.store_id,s.code)=(c.org_id,c.store_id,c.supplier_code)
                CROSS JOIN bounds b LEFT JOIN supplier_credit_transfer_reversals r
                  ON (r.org_id,r.store_id,r.supplier_code,r.transfer_id)=(c.org_id,c.store_id,c.supplier_code,c.id)
                    AND r.reversed_at<b.end_at
                WHERE c.recorded_at<b.end_at AND r.id IS NULL
            ), invoice_value AS (
                SELECT p.code,p.posted_at, b.start_at,b.as_of,t.due_date,cost.amount AS invoiced,
                    cost.amount - refund.amount - allocation.amount + movement.amount AS balance
                FROM posted p CROSS JOIN bounds b
                LEFT JOIN supplier_invoice_terms t ON (t.org_id,t.store_id,t.receipt_id)=(p.org_id,p.store_id,p.id)
                CROSS JOIN LATERAL (SELECT sum(total) AS amount FROM receiving_movement_costs
                  WHERE (org_id,store_id,receipt_id)=(p.org_id,p.store_id,p.id)) cost
                CROSS JOIN LATERAL (SELECT CASE WHEN count(*)=count(credit_amount)
                  THEN coalesce(sum(credit_amount),0) END AS amount FROM credits WHERE id=p.id) refund
                CROSS JOIN LATERAL (SELECT coalesce(sum(amount),0) AS amount FROM allocation_lines
                  WHERE receipt_id=p.id AND supplier_code=p.code) allocation
                CROSS JOIN LATERAL (SELECT coalesce(sum(amount) FILTER (WHERE source_receipt_id=p.id),0) -
                  coalesce(sum(amount) FILTER (WHERE target_receipt_id=p.id),0) AS amount
                  FROM transfers WHERE supplier_code=p.code) movement
            ), invoice_totals AS (
                SELECT code, sum(invoiced) FILTER (WHERE posted_at>=start_at) AS invoiced,
                  sum(balance) FILTER (WHERE balance>0) AS outstanding,
                  sum(balance) FILTER (WHERE balance>0 AND due_date<as_of) AS overdue,
                  count(*) FILTER (WHERE invoiced IS NULL AND posted_at>=start_at) AS unpriced_invoices,
                  count(*) FILTER (WHERE balance IS NULL) AS unpriced_settlements,
                  count(*) FILTER (WHERE balance IS NULL AND due_date<as_of) AS unpriced_overdue
                FROM invoice_value GROUP BY code
            ), credit_totals AS (
                SELECT code,sum(credit_amount) AS credits,count(*) FILTER (WHERE credit_amount IS NULL) AS unpriced_returns
                FROM credits CROSS JOIN bounds WHERE created_at>=start_at GROUP BY code
            ), payment_totals AS (
                SELECT p.supplier_code,sum(p.amount) FILTER (WHERE p.payment_date >= $4) AS paid,
                  sum(p.amount-a.amount) AS advance FROM payments p CROSS JOIN LATERAL (
                    SELECT coalesce(sum(l.amount),0) AS amount FROM allocation_lines l
                    WHERE (l.payment_id,l.supplier_code)=(p.id,p.supplier_code)
                  ) a GROUP BY p.supplier_code
            )
            SELECT b.as_of,c.code,c.name,c.active,coalesce(i.invoiced,0),coalesce(r.credits,0),
                coalesce(p.paid,0),coalesce(p.advance,0),coalesce(i.outstanding,0),coalesce(i.overdue,0),
                coalesce(i.unpriced_invoices,0),coalesce(r.unpriced_returns,0),
                coalesce(i.unpriced_settlements,0),coalesce(i.unpriced_overdue,0)
            FROM bounds b LEFT JOIN cards c ON true
            LEFT JOIN invoice_totals i ON i.code=c.code LEFT JOIN credit_totals r ON r.code=c.code
            LEFT JOIN payment_totals p ON p.supplier_code=c.code ORDER BY c.code
            """, scope.Organization, store, scope.TimeZone, from, to, code ?? "", offset);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        await rows.ReadAsync(ct);
        var date = rows.GetFieldValue<DateOnly>(0);
        List<SupplierSettlementSummary> items = [];
        int? next = null;
        do
        {
            if (rows.IsDBNull(1)) break;
            if (items.Count == 25) { next = offset + 25; break; }
            items.Add(new(rows.GetString(1), rows.GetString(2), rows.GetBoolean(3), rows.GetDecimal(4), rows.GetDecimal(5),
                rows.GetDecimal(6), rows.GetDecimal(7), rows.GetDecimal(8), rows.GetDecimal(9), rows.GetInt64(10),
                rows.GetInt64(11), rows.GetInt64(12), rows.GetInt64(13)));
        } while (await rows.ReadAsync(ct));
        return new(store, scope.TimeZone, date, code, items, next);
    }
}
