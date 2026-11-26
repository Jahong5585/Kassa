using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
namespace Kasa.Api;

internal sealed partial class PlatformOperations
{
    public async Task<JsonArray> Catalog(HttpContext ctx, string? q, bool proposals, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        var result = proposals ? await Query(db, tx, """
          SELECT p.*,(SELECT jsonb_agg(jsonb_build_object('id',c.id,'name',c.name,'revision',c.revision))
            FROM common_products c JOIN common_barcodes b ON b.product_id=c.id WHERE b.code=p.barcode AND c.merged_into IS NULL) AS duplicates
          FROM common_proposals p WHERE p.status='pending' ORDER BY p.id LIMIT $1 OFFSET $2
          """, ct, page.Limit + 1, page.Offset) : await Query(db, tx, """
          SELECT c.*,coalesce((SELECT jsonb_agg(code ORDER BY code) FROM common_barcodes WHERE product_id=c.id),'[]') AS barcodes
          FROM common_products c WHERE c.merged_into IS NULL AND (c.name ILIKE $1 OR
            EXISTS(SELECT 1 FROM common_barcodes b WHERE b.product_id=c.id AND code=$2)) ORDER BY c.name,c.id LIMIT $3 OFFSET $4
          """, ct, "%" + (q ?? "") + "%", q ?? "", page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task Propose(HttpContext ctx, OpsCommon input, CancellationToken ct)
    {
        if (input.Unit is not ("piece" or "kg") || input.Barcode is not { Length: >= 3 and <= 32 } || !input.Barcode.All(char.IsAsciiDigit))
            throw new PosError(400, "invalid_catalog_proposal");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireStore(db, tx, ctx, configuration, input.StoreId, false, ct);
        await db.Run(tx, ct, """
          INSERT INTO common_proposals(id,org_id,store_id,name,barcode,unit,requires_expiry) VALUES($1,$2,$3,$4,$5,$6,$7)
          """, input.Id, scope.Organization, scope.Store, Text(input.Name, 120), input.Barcode, input.Unit, input.RequiresExpiry);
        await tx.CommitAsync(ct);
    }
    public async Task DecideProposal(HttpContext ctx, Guid id, bool approve, OpsChange input, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        await using var cmd = db.Sql(tx, "SELECT name,barcode,unit,requires_expiry FROM common_proposals WHERE id=$1 AND revision=$2 AND status='pending' FOR UPDATE", id, input.ExpectedVersion);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct))
            throw new PosError(409, "catalog_proposal_changed");
        var name = rows.GetString(0);
        var barcode = rows.GetString(1);
        var unit = rows.GetString(2);
        var expiry = rows.GetBoolean(3);
        await rows.DisposeAsync();
        if (approve)
        {
            await using var collision = db.Sql(tx, "SELECT 1 FROM common_barcodes WHERE code=$1", barcode);
            if (await collision.ExecuteScalarAsync(ct) is not null)
                throw new PosError(409, "common_barcode_exists");
            await db.Run(tx, ct, "INSERT INTO common_products(id,name,unit,requires_expiry) VALUES($1,$2,$3,$4)", id, name, unit, expiry);
            await db.Run(tx, ct, "INSERT INTO common_barcodes(code,product_id) VALUES($1,$2)", barcode, id);
        }
        await db.Run(tx, ct, "UPDATE common_proposals SET status=$2,revision=revision+1 WHERE id=$1", id, approve ? "approved" : "rejected");
        await Log(db, tx, ctx, approve ? "catalog.approved" : "catalog.rejected", input.Reason, ct);
        await tx.CommitAsync(ct);
    }
    private static async Task<JsonArray> MergeCards(NpgsqlConnection db, NpgsqlTransaction tx, Guid a, Guid b, CancellationToken ct) =>
        await Query(db, tx, """
          SELECT c.*,coalesce((SELECT jsonb_agg(code ORDER BY code) FROM common_barcodes WHERE product_id=c.id),'[]') AS barcodes
          FROM common_products c WHERE id=ANY($1) AND merged_into IS NULL ORDER BY id
          """, ct, new Guid[] { a, b });
    private static string PreviewHash(JsonArray cards) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(cards.ToJsonString())));
    public async Task<JsonObject> MergePreview(HttpContext ctx, Guid sourceId, Guid targetId, CancellationToken ct)
    {
        if (sourceId == targetId)
            throw new PosError(400, "catalog_merge_same_card");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        var cards = await MergeCards(db, tx, sourceId, targetId, ct);
        if (cards.Count != 2)
            throw new PosError(404, "common_product_not_found");
        return new()
        {
            ["cards"] = cards,
            ["previewHash"] = PreviewHash(cards)
        };
    }
    public async Task Merge(HttpContext ctx, OpsMerge input, CancellationToken ct)
    {
        if (input.SourceId == input.TargetId)
            throw new PosError(400, "catalog_merge_same_card");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        await using (var locked = db.Sql(tx, "SELECT id FROM common_products WHERE id=ANY($1) ORDER BY id FOR UPDATE", new Guid[] { input.SourceId, input.TargetId }))
        await using (var rows = await locked.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct))
            {
            }
        var cards = await MergeCards(db, tx, input.SourceId, input.TargetId, ct);
        if (cards.Count != 2 || PreviewHash(cards) != input.PreviewHash)
            throw new PosError(409, "catalog_merge_preview_changed");
        if (cards[0]!["unit"]!.ToString() != cards[1]!["unit"]!.ToString() ||
           cards[0]!["requires_expiry"]!.ToString() != cards[1]!["requires_expiry"]!.ToString())
            throw new PosError(409, "catalog_merge_incompatible");
        await db.Run(tx, ct, "UPDATE common_barcodes SET product_id=$2 WHERE product_id=$1", input.SourceId, input.TargetId);
        await db.Run(tx, ct, "UPDATE common_products SET merged_into=$2,revision=revision+1 WHERE id=$1", input.SourceId, input.TargetId);
        await db.Run(tx, ct, "UPDATE common_products SET revision=revision+1 WHERE id=$1", input.TargetId);
        await Log(db, tx, ctx, "catalog.merged", input.Reason, ct);
        await tx.CommitAsync(ct);
    }
}
