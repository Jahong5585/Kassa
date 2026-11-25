using System.Security.Cryptography;
using Npgsql;

namespace Kasa.Api;

public sealed record RequestSupplierStockLink(string InviteCode);
public sealed record DecideSupplierStockLink(int ExpectedVersion, string Decision);
public sealed record SupplierStockLinkCode(string Code, DateTime ExpiresAt);
public sealed record SupplierStockLink(Guid Id, string PartnerName, string Status, bool SharesStock, int Version, DateTime UpdatedAt);
public sealed record LinkedSupplierStockItem(string Name, string Unit, decimal Quantity, DateTime UpdatedAt);
public sealed record LinkedSupplierStock(IReadOnlyList<LinkedSupplierStockItem> Items, int? NextOffset);

internal sealed partial class PosService
{
    public async Task<SupplierStockLinkCode> CreateSupplierStockCode(HttpContext context, Guid store, CancellationToken ct)
    {
        var secret = RandomNumberGenerator.GetBytes(16);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        await using var command = db.Sql(tx, """
            INSERT INTO supplier_stock_link_codes (org_id, store_id, digest, expires_at)
            VALUES ($1, $2, $3, statement_timestamp() + interval '24 hours')
            ON CONFLICT (org_id, store_id) DO UPDATE SET digest=EXCLUDED.digest, expires_at=EXCLUDED.expires_at
            RETURNING expires_at
            """, scope.Organization, store, SHA256.HashData(secret));
        var expiry = (DateTime)(await command.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException());
        await tx.CommitAsync(ct);
        return new(Convert.ToHexString(secret), expiry);
    }

    public async Task<SupplierStockLink?> ReadSupplierStockLink(HttpContext context, Guid store, string code, CancellationToken ct)
    {
        code = SupplierCode(code);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        return await ReadBuyerLink(db, tx, scope, code, ct);
    }

    public async Task<SupplierStockLink> CreateSupplierStockLink(HttpContext context, Guid store, string code,
        RequestSupplierStockLink request, CancellationToken ct)
    {
        code = SupplierCode(code);
        var token = request.InviteCode?.Trim() ?? "";
        if (token.Length != 32 || !token.All(Uri.IsHexDigit))
            throw new PosError(400, "invalid_supplier_invite");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        if (await ReadSupplier(db, tx, scope, code, ct) is not { Active: true })
            throw new PosError(404, "supplier_not_found");
        await using var command = db.Sql(tx, """
            INSERT INTO supplier_stock_links (id, buyer_org_id, buyer_store_id, supplier_code, provider_org_id, provider_store_id)
            SELECT $4, $1, $2, $3, org_id, store_id FROM supplier_stock_link_codes
            WHERE digest=$5 AND expires_at>statement_timestamp() AND (org_id,store_id)<>($1,$2)
            ON CONFLICT (buyer_org_id, buyer_store_id, supplier_code) DO UPDATE SET
                provider_org_id=EXCLUDED.provider_org_id, provider_store_id=EXCLUDED.provider_store_id,
                status='pending', shares_stock=false, version=supplier_stock_links.version+1, updated_at=statement_timestamp()
            WHERE supplier_stock_links.status='revoked'
            RETURNING id
            """, scope.Organization, store, code, Guid.NewGuid(), SHA256.HashData(Convert.FromHexString(token)));
        var inserted = await command.ExecuteScalarAsync(ct);
        var link = await ReadBuyerLink(db, tx, scope, code, ct);
        if (link is null || (inserted is null && link.Status == "revoked"))
            throw new PosError(404, "supplier_invite_unavailable");
        if (inserted is Guid id)
            await Audit(db, tx, context, scope.Organization, store, Guid.Empty, scope.Staff, "supplier.stock_link_requested", id, ct, code);
        await tx.CommitAsync(ct);
        return link;
    }

    public async Task<IReadOnlyList<SupplierStockLink>> ListSupplierStockRequests(HttpContext context, Guid store, int offset, CancellationToken ct)
    {
        if (offset is < 0 or > 10000) throw new PosError(400, "invalid_offset");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        await using var command = db.Sql(tx, """
            SELECT l.id, s.name, l.status, l.shares_stock, l.version, l.updated_at
            FROM supplier_stock_links l JOIN stores s ON (s.org_id,s.id)=(l.buyer_org_id,l.buyer_store_id)
            WHERE (l.provider_org_id,l.provider_store_id)=($1,$2)
            ORDER BY l.updated_at DESC,l.id LIMIT 25 OFFSET $3
            """, scope.Organization, store, offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<SupplierStockLink> links = [];
        while (await rows.ReadAsync(ct)) links.Add(ReadStockLink(rows));
        return links;
    }

    public async Task<SupplierStockLink> UpdateSupplierStockLink(HttpContext context, Guid store, Guid id,
        DecideSupplierStockLink request, CancellationToken ct)
    {
        var target = request.Decision switch
        {
            "approve" => ("approved", false),
            "share" => ("approved", true),
            "revoke" => ("revoked", false),
            _ => throw new PosError(400, "invalid_supplier_link_decision")
        };
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        await using var command = db.Sql(tx, """
            UPDATE supplier_stock_links l SET status=$5, shares_stock=$6, version=version+1, updated_at=statement_timestamp()
            FROM stores s WHERE (s.org_id,s.id)=(l.buyer_org_id,l.buyer_store_id)
              AND (l.provider_org_id,l.provider_store_id,l.id)=($1,$2,$3)
              AND l.version=$4 AND l.status<>'revoked'
            RETURNING l.id, s.name, l.status, l.shares_stock, l.version, l.updated_at
            """, scope.Organization, store, id, request.ExpectedVersion, target.Item1, target.Item2);
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) throw new PosError(409, "supplier_link_changed");
        var link = ReadStockLink(rows);
        await rows.CloseAsync();
        await Audit(db, tx, context, scope.Organization, store, Guid.Empty, scope.Staff, "supplier.stock_link_decided", id, ct);
        await tx.CommitAsync(ct);
        return link;
    }

    public async Task<LinkedSupplierStock> ReadLinkedSupplierStock(HttpContext context, Guid store, string code,
        int offset, CancellationToken ct)
    {
        code = SupplierCode(code);
        if (offset is < 0 or > 10000) throw new PosError(400, "invalid_offset");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, context, configuration, store, true, ct);
        await using var command = db.Sql(tx, """
            WITH permission AS (
                SELECT l.provider_org_id, l.provider_store_id, s.time_zone
                FROM supplier_stock_links l
                JOIN stores s ON (s.org_id,s.id)=(l.provider_org_id,l.provider_store_id)
                JOIN suppliers card ON (card.org_id,card.store_id,card.code)=(l.buyer_org_id,l.buyer_store_id,l.supplier_code)
                WHERE (l.buyer_org_id,l.buyer_store_id,l.supplier_code)=($1,$2,$3)
                  AND card.active AND l.status='approved' AND l.shares_stock
            )
            SELECT items.name, items.unit, items.quantity, statement_timestamp()
            FROM permission a LEFT JOIN LATERAL (
                SELECT p.name, p.unit, sum(l.quantity) AS quantity
                FROM stock_lots l
                JOIN products p ON (p.org_id,p.id)=(l.org_id,l.product_id)
                JOIN store_prices sp ON (sp.org_id,sp.store_id,sp.product_id)=(l.org_id,l.store_id,l.product_id)
                WHERE (l.org_id,l.store_id)=(a.provider_org_id,a.provider_store_id)
                  AND l.quantity>0 AND NOT l.quarantined AND sp.active AND sp.unit_price IS NOT NULL
                  AND (l.expiry_date >= (statement_timestamp() AT TIME ZONE a.time_zone)::date
                      OR (l.expiry_date IS NULL AND NOT p.requires_expiry))
                GROUP BY p.id,p.name,p.unit ORDER BY p.name,p.id LIMIT 26 OFFSET $4
            ) items ON true
            """, scope.Organization, store, code, offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) throw new PosError(404, "supplier_stock_not_shared");
        List<LinkedSupplierStockItem> items = [];
        do
        {
            if (!rows.IsDBNull(0))
                items.Add(new(rows.GetString(0), rows.GetString(1), rows.GetDecimal(2), rows.GetDateTime(3)));
        } while (await rows.ReadAsync(ct));
        var next = items.Count > 25 ? offset + 25 : (int?)null;
        if (next.HasValue) items.RemoveAt(25);
        return new(items, next);
    }

    private static async Task<SupplierStockLink?> ReadBuyerLink(NpgsqlConnection db, NpgsqlTransaction tx,
        StoreScope scope, string code, CancellationToken ct)
    {
        await using var command = db.Sql(tx, """
            SELECT l.id, s.name, l.status, l.shares_stock, l.version, l.updated_at
            FROM supplier_stock_links l JOIN stores s ON (s.org_id,s.id)=(l.provider_org_id,l.provider_store_id)
            WHERE (l.buyer_org_id,l.buyer_store_id,l.supplier_code)=($1,$2,$3)
            """, scope.Organization, scope.Store, code);
        await using var rows = await command.ExecuteReaderAsync(ct);
        return await rows.ReadAsync(ct) ? ReadStockLink(rows) : null;
    }

    private static SupplierStockLink ReadStockLink(NpgsqlDataReader row) =>
        new(row.GetGuid(0), row.GetString(1), row.GetString(2), row.GetBoolean(3), row.GetInt32(4), row.GetDateTime(5));
}
