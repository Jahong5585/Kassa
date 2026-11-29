using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
namespace Kasa.Api;

public sealed record OpsRecovery(string Ticket, string Reason, CreatePlatformOwnerAccount Account);
public sealed record OpsInvite(string Code);
public sealed record OpsRecoveryRequest(Guid Id, Guid OrganizationId, Guid StoreId, string Ticket, string Reason);
public sealed record OpsRename(string Name, int ExpectedVersion, string Reason);

internal sealed partial class PlatformOperations
{
    public async Task<PlatformSystemStatus> Status(HttpContext ctx, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator", "support"], null, ct);
        var identity = "Нет свежих данных";
        var authority = configuration["Auth:Authority"];
        if (Uri.TryCreate(authority, UriKind.Absolute, out var endpoint) && endpoint.Scheme == "https")
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                using var response = await client.GetAsync(authority!.TrimEnd('/') + "/.well-known/openid-configuration", ct);
                identity = response.IsSuccessStatusCode ? "ok" : "unavailable";
            }
            catch (HttpRequestException) { identity = "unavailable"; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { identity = "unavailable"; }
        }
        return new("ok", "ok", identity, "По карточкам касс", DateTime.UtcNow);
    }
    public async Task<JsonArray> Team(HttpContext ctx, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        var result = await Query(db, tx, """
          SELECT t.issuer,t.subject,t.role,p.active,l.username,
            coalesce(l.display_name,l.username,t.subject) AS display_name
          FROM platform_team_roles t JOIN platform_staff p USING(issuer,subject)
          LEFT JOIN platform_identity_labels l USING(issuer,subject)
          ORDER BY coalesce(l.display_name,l.username,t.subject),t.role LIMIT $1 OFFSET $2
          """, ct, page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task Acknowledge(HttpContext ctx, Guid id, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var incident = db.Sql(tx, "SELECT org_id,store_id FROM platform_incidents WHERE id=$1 FOR UPDATE", id);
        await using var row = await incident.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct))
            throw new PosError(404, "incident_not_found");
        Guid? org = row.IsDBNull(0) ? null : row.GetGuid(0);
        Guid? store = row.IsDBNull(1) ? null : row.GetGuid(1);
        await row.DisposeAsync();
        if (store is null)
            await Require(db, tx, ctx, ["administrator"], null, ct);
        else
        {
            var who = await Require(db, tx, ctx, ["administrator", "support"], store, ct);
            if (!who.Roles.Contains("administrator"))
            {
                await using var scope = db.Sql(tx, """
                    SELECT 1 FROM platform_support_grants WHERE issuer=$1 AND subject=$2 AND org_id=$3 AND store_id=$4
                      AND revoked_at IS NULL AND expires_at>statement_timestamp()
                    """, who.Issuer, who.Subject, org ?? Guid.Empty, store.Value);
                if (await scope.ExecuteScalarAsync(ct) is null)
                    throw new PosError(403, "support_scope_expired");
            }
        }
        await db.Run(tx, ct, "UPDATE platform_incidents SET acknowledged_at=statement_timestamp() WHERE id=$1", id);
        await Log(db, tx, ctx, "incident.acknowledged", "Сбой принят в работу", ct, org: org, store: store);
        await tx.CommitAsync(ct);
    }
    public async Task<JsonArray> AccessRequests(HttpContext ctx, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        var result = await Query(db, tx, """
          SELECT r.*,o.name AS organization_name,s.name AS store_name,
            coalesce(l.display_name,l.username,r.requested_by) AS requested_by_name
          FROM platform_access_requests r
          JOIN organizations o ON o.id=r.org_id
          JOIN stores s ON (s.org_id,s.id)=(r.org_id,r.store_id)
          LEFT JOIN platform_identity_labels l ON l.subject=r.requested_by
          ORDER BY r.created_at DESC,r.id DESC LIMIT $1 OFFSET $2
          """, ct, page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task RecordRecoveryRequest(HttpContext ctx, OpsRecoveryRequest input, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var who = await Require(db, tx, ctx, ["administrator"], null, ct);
        await db.Run(tx, ct, "INSERT INTO platform_access_requests(id,org_id,store_id,ticket,requested_by) VALUES($1,$2,$3,$4,$5)",
          input.Id, input.OrganizationId, input.StoreId, Text(input.Ticket, 120), who.Subject);
        await Log(db, tx, ctx, "recovery.request_verified", input.Reason, ct, input.OrganizationId, input.StoreId);
        await tx.CommitAsync(ct);
    }
    public async Task RequestRecovery(HttpContext ctx, Guid store, string ticket, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var who = await Access.ReadRolesForStore(db, tx, ctx, store, ct);
        if (!who.Owner)
            throw new PosError(403, "owner_required");
        var (_, subject) = Access.ReadHost(ctx);
        await db.Run(tx, ct, "INSERT INTO platform_access_requests(id,org_id,store_id,ticket,requested_by) VALUES($1,$2,$3,$4,$5)",
          Guid.NewGuid(), who.Organization, store, Text(ticket, 120), subject);
        await tx.CommitAsync(ct);
    }
    public async Task InviteSupplier(HttpContext ctx, Guid id, CancellationToken ct)
    {
        // Invitations use the existing authenticated supplier provisioning path.
        // The supplier accepts with its own OIDC subject, never by subject entered in a form.
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        await using (var supplier = db.Sql(tx, "SELECT 1 FROM trade_suppliers WHERE id=$1 AND active", id))
            if (await supplier.ExecuteScalarAsync(ct) is null)
                throw new PosError(404, "supplier_not_found");
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        await db.Run(tx, ct, "INSERT INTO platform_invites(id,supplier_id,token_digest,expires_at) VALUES($1,$2,$3,statement_timestamp()+interval '24 hours')",
          Guid.NewGuid(), id, SHA256.HashData(Encoding.UTF8.GetBytes(code)));
        ctx.Items["supplierInviteCode"] = code;
        await Log(db, tx, ctx, "supplier.invited", "Приглашение поставщика", ct);
        await tx.CommitAsync(ct);
    }
    public async Task AcceptInvite(HttpContext ctx, OpsInvite input, CancellationToken ct)
    {
        if (input.Code.Length != 48)
            throw new PosError(400, "invalid_invite");
        var (issuer, subject) = Access.ReadHost(ctx);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await db.Run(tx, ct, """
          UPDATE platform_invites i SET consumed_at=statement_timestamp() FROM trade_supplier_accounts a,trade_suppliers s
          WHERE i.token_digest=$1 AND i.supplier_id=a.supplier_id AND s.id=i.supplier_id AND s.active AND a.active
            AND a.issuer=$2 AND a.subject=$3 AND i.consumed_at IS NULL AND i.expires_at>statement_timestamp()
          """, SHA256.HashData(Encoding.UTF8.GetBytes(input.Code)), issuer, subject) != 1)
            throw new PosError(404, "invite_not_available");
        await tx.CommitAsync(ct);
    }
    public async Task RenameCommon(HttpContext ctx, Guid id, OpsRename input, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        if (await db.Run(tx, ct, "UPDATE common_products SET name=$3,revision=revision+1 WHERE id=$1 AND revision=$2 AND merged_into IS NULL",
          id, input.ExpectedVersion, Text(input.Name, 120)) != 1)
            throw new PosError(409, "common_product_changed");
        await Log(db, tx, ctx, "catalog.renamed", input.Reason, ct);
        await tx.CommitAsync(ct);
    }
}
internal sealed partial class PlatformService
{
    internal async Task<PlatformOwnerAccount> RecoverOwner(HttpContext ctx, Guid org, Guid store, OpsRecovery input, CancellationToken ct)
    {
        // A request is consumed before external provisioning, and released on failure.
        Guid requestId;
        await using (var db = await source.OpenConnectionAsync(ct))
        await using (var tx = await db.BeginTransactionAsync(ct))
        {
            await Require(db, tx, ctx, true, ct);
            await using var cmd = db.Sql(tx, "UPDATE platform_access_requests SET used_at=statement_timestamp() WHERE org_id=$1 AND store_id=$2 AND ticket=$3 AND used_at IS NULL RETURNING id", org, store, TextReason(input));
            if (await cmd.ExecuteScalarAsync(ct) is not Guid id)
                throw new PosError(409, "recovery_request_required");
            requestId = id;
            await tx.CommitAsync(ct);
        }
        try
        {
            return await CreateOwnerAccount(ctx, org, store, input.Account with
            {
                Reason = input.Reason
            }, ct, true);
        }
        catch
        {
            await using var db = await source.OpenConnectionAsync(CancellationToken.None);
            await using var cmd = new NpgsqlCommand("UPDATE platform_access_requests SET used_at=NULL WHERE id=$1", db);
            cmd.Parameters.AddWithValue(requestId);
            await cmd.ExecuteNonQueryAsync(CancellationToken.None);
            throw;
        }
    }
    private static string TextReason(OpsRecovery input) => PlatformOperations.Text(input.Ticket, 120);
}
