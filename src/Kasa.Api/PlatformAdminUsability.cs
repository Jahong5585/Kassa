using System.Text.Json.Nodes;
using Npgsql;
using QRCoder;

namespace Kasa.Api;

public sealed record OpsStoreLocation(decimal Latitude, decimal Longitude, string? Address,
    string Source, int ExpectedVersion, string Reason);
public sealed record OpsSupplierCredentials(string Username, bool ResetPassword, int ExpectedVersion, string Reason);

internal sealed partial class PlatformOperations
{
    public async Task<object> SupplierQr(HttpContext ctx, Guid supplierId, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        string code;
        string name;
        await using (var supplier = db.Sql(tx,
            "SELECT code,name FROM trade_suppliers WHERE id=$1", supplierId))
        await using (var row = await supplier.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) throw new PosError(404, "supplier_not_found");
            code = row.GetString(0);
            name = row.GetString(1);
        }
        var payload = $"kassa://supplier/connect?code={code}";
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        var qr = new SvgQRCode(data);
        return new { supplierCode = code, supplierName = name, payload, svg = qr.GetGraphic(8) };
    }

    public async Task StoreLocation(HttpContext ctx, Guid org, Guid store, OpsStoreLocation input, CancellationToken ct)
    {
        if (input.Latitude is < -90 or > 90 || input.Longitude is < -180 or > 180 ||
            input.Source is not ("map" or "manual" or "device"))
            throw new PosError(400, "invalid_store_location");
        var address = string.IsNullOrWhiteSpace(input.Address) ? null : Text(input.Address, 300);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        if (await db.Run(tx, ct, """
          UPDATE stores SET latitude=$4,longitude=$5,address=NULLIF($6,''),location_source=$7,
            platform_version=platform_version+1
          WHERE org_id=$1 AND id=$2 AND platform_version=$3
          """, org, store, input.ExpectedVersion, input.Latitude, input.Longitude, address ?? "", input.Source) != 1)
            throw new PosError(409, "platform_store_version_conflict");
        await Log(db, tx, ctx, "store.location_updated", input.Reason, ct, org, store);
        await tx.CommitAsync(ct);
    }

    public async Task<object> SupplierCredentials(HttpContext ctx, Guid supplierId,
        OpsSupplierCredentials input, CancellationToken ct)
    {
        string issuer;
        string subject;
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        await using (var account = db.Sql(tx, """
          SELECT a.issuer,a.subject FROM trade_suppliers s
          JOIN trade_supplier_accounts a ON a.supplier_id=s.id AND a.active
          WHERE s.id=$1 AND s.version=$2 FOR UPDATE OF s,a
          """, supplierId, input.ExpectedVersion))
        await using (var row = await account.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) throw new PosError(409, "supplier_changed");
            issuer = row.GetString(0);
            subject = row.GetString(1);
        }
        var updated = await identities.UpdateCredentials(subject, input.Username, input.ResetPassword, ct);
        await db.Run(tx, ct, "UPDATE trade_supplier_accounts SET username=$2 WHERE issuer=$1 AND subject=$3",
            issuer, updated.Username, subject);
        await db.Run(tx, ct, "UPDATE trade_suppliers SET version=version+1 WHERE id=$1", supplierId);
        await Log(db, tx, ctx, input.ResetPassword ? "supplier.credentials_reset" : "supplier.login_changed",
            input.Reason, ct);
        await tx.CommitAsync(ct);
        return new
        {
            username = updated.Username,
            temporaryPassword = updated.TemporaryPassword,
            passwordTemporary = updated.TemporaryPassword is not null,
            requiredActions = updated.TemporaryPassword is null ? Array.Empty<string>() : new[] { "UPDATE_PASSWORD" }
        };
    }

    public async Task<JsonArray> SupplierCatalog(HttpContext ctx, Guid supplierId, string? q,
        int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        await using (var supplier = db.Sql(tx, "SELECT 1 FROM trade_suppliers WHERE id=$1", supplierId))
            if (await supplier.ExecuteScalarAsync(ct) is null) throw new PosError(404, "supplier_not_found");
        var result = await Query(db, tx, """
          SELECT id,name,unit,barcode,unit_price,requires_expiry,active,version
          FROM trade_items WHERE supplier_id=$1 AND (name ILIKE $2 OR barcode=$3)
          ORDER BY active DESC,name,id LIMIT $4 OFFSET $5
          """, ct, supplierId, "%" + (q ?? "") + "%", q ?? "", page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }

    public async Task<JsonArray> StoreCatalog(HttpContext ctx, Guid store, string? q,
        int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await RequireStoreScope(db, tx, ctx, store, ["administrator", "support"], ct);
        var result = await Query(db, tx, """
          SELECT p.id,p.name,p.unit,p.category,p.brand,p.requires_expiry,p.revision,
            coalesce((SELECT jsonb_agg(b.code ORDER BY b.code) FROM product_barcodes b
              WHERE (b.org_id,b.product_id)=(p.org_id,p.id)),'[]') AS barcodes,
            sp.unit_price,sp.active AS price_active,
            coalesce((SELECT sum(l.quantity) FROM stock_lots l
              WHERE (l.org_id,l.store_id,l.product_id)=(sp.org_id,sp.store_id,sp.product_id)),0) AS quantity
          FROM store_prices sp JOIN products p ON (p.org_id,p.id)=(sp.org_id,sp.product_id)
          WHERE (sp.org_id,sp.store_id)=($1,$2) AND (p.name ILIKE $3 OR
            EXISTS(SELECT 1 FROM product_barcodes b WHERE (b.org_id,b.product_id)=(p.org_id,p.id) AND b.code=$4))
          ORDER BY sp.active DESC,p.name,p.id LIMIT $5 OFFSET $6
          """, ct, scope.Organization, store, "%" + (q ?? "") + "%", q ?? "", page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
}
