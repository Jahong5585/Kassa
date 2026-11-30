using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Kasa.Api;

public sealed record OpsChange(int ExpectedVersion, string Reason);
public sealed record OpsStore(Guid OrganizationId, string OrganizationName, Guid StoreId, string StoreName, bool IsTest, string Reason,
    decimal? Latitude = null, decimal? Longitude = null, string? Address = null, string? LocationSource = null);
public sealed record OpsSupport(Guid Id, string Issuer, string Subject, Guid OrganizationId, Guid StoreId, string Ticket, DateTime ExpiresAt, string Reason);
public sealed record OpsHeartbeat(Guid DeviceId, string Platform, string ClientVersion, int PendingCount, DateTime? OldestPendingAt, string? ErrorCode, string? RequestId, string? UpdateError);
public sealed record OpsBackup(Guid Id, string Kind, bool Succeeded, string CheckedDatabase, string Checksum, string? ErrorCode);
public sealed record OpsCommon(Guid Id, Guid StoreId, string Name, string Barcode, string Unit, bool RequiresExpiry);
public sealed record OpsMerge(Guid SourceId, Guid TargetId, string PreviewHash, string Reason);
public sealed record OpsRelease(Guid Id, string Platform, string Version, string FileName, string Sha256, string Signature, string SignerKeyId, int ApiMin, int ApiMax, string Changes,
    bool AllowUnsignedTest = false);
public sealed record OpsRollout(int ExpectedVersion, string Channel, Guid[] Stores, string Reason);

internal sealed partial class PlatformOperations(NpgsqlDataSource source, PlatformService platform, IConfiguration configuration,
    IdentityProvisioningService identities)
{
    internal sealed record StoreOperationScope(string Issuer, string Subject, string[] Roles, Guid Organization);

    internal static string Text(string? value, int max = 500)
    {
        var text = value?.Trim() ?? "";
        if (text.Length < 1 || text.Length > max || text.Any(char.IsControl))
            throw new PosError(400, "invalid_platform_input");
        return text;
    }
    internal static string? Phone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var phone = value.Trim().Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "");
        if (!System.Text.RegularExpressions.Regex.IsMatch(phone, "^\\+[1-9][0-9]{7,14}$"))
            throw new PosError(400, "invalid_phone");
        return phone;
    }
    internal async Task<(string Issuer, string Subject, string[] Roles)> Require(NpgsqlConnection db, NpgsqlTransaction tx,
        HttpContext ctx, string[] roles, Guid? store, CancellationToken ct)
    {
        var who = await platform.Require(db, tx, ctx, false, ct, operations: true);
        var username = ctx.User.FindFirst("preferred_username")?.Value?.Trim();
        var displayName = ctx.User.FindFirst("name")?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(displayName)) displayName = username;
        if (string.IsNullOrWhiteSpace(displayName)) displayName = who.Subject;
        if (displayName.Length > 200) displayName = displayName[..200];
        if (username?.Length > 100) username = username[..100];
        await db.Run(tx, ct, """
          INSERT INTO platform_identity_labels(issuer,subject,username,display_name)
          VALUES($1,$2,NULLIF($3,''),$4)
          ON CONFLICT(issuer,subject) DO UPDATE SET username=excluded.username,
            display_name=excluded.display_name,updated_at=statement_timestamp()
          """, who.Issuer, who.Subject, username ?? "", displayName);
        await using var cmd = db.Sql(tx, "SELECT role FROM platform_team_roles WHERE issuer=$1 AND subject=$2", who.Issuer, who.Subject);
        List<string> assigned = [];
        await using (var rows = await cmd.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct))
                assigned.Add(rows.GetString(0));
        if (!roles.Any(assigned.Contains))
            throw new PosError(403, "platform_role_denied");
        if (ctx.Request.Method is not ("GET" or "HEAD") && roles.Length == 1 && roles[0] == "administrator" && !who.Write)
            throw new PosError(403, "platform_write_denied");
        if (store is not null && !assigned.Contains("administrator"))
        {
            await using var scope = db.Sql(tx, """
              SELECT 1 FROM platform_support_grants WHERE issuer=$1 AND subject=$2 AND store_id=$3
                AND revoked_at IS NULL AND expires_at>statement_timestamp()
              """, who.Issuer, who.Subject, store.Value);
            if (await scope.ExecuteScalarAsync(ct) is null)
                throw new PosError(403, "support_scope_expired");
        }
        return (who.Issuer, who.Subject, assigned.ToArray());
    }
    internal static async Task<JsonArray> Query(NpgsqlConnection db, NpgsqlTransaction tx, string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = db.Sql(tx, "SELECT row_to_json(__platform_record)::text FROM (" + sql + ") __platform_record", args);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        JsonArray result = [];
        while (await rows.ReadAsync(ct))
            result.Add(JsonNode.Parse(rows.GetString(0)));
        return result;
    }

    internal static (int Offset, int Limit) Page(int? offset, int? limit)
    {
        var pageOffset = offset ?? 0;
        var pageLimit = limit ?? 100;
        if (pageOffset < 0 || pageLimit is < 1 or > 200)
            throw new PosError(400, "invalid_pagination");
        return (pageOffset, pageLimit);
    }

    internal static IReadOnlyList<T> CompletePage<T>(HttpContext context, List<T> items, int offset, int limit)
    {
        if (items.Count > limit)
        {
            items.RemoveAt(items.Count - 1);
            context.Response.Headers["X-Next-Offset"] = checked(offset + limit).ToString();
        }
        return items;
    }

    internal static JsonArray CompletePage(HttpContext context, JsonArray items, int offset, int limit)
    {
        if (items.Count > limit)
        {
            items.RemoveAt(items.Count - 1);
            context.Response.Headers["X-Next-Offset"] = checked(offset + limit).ToString();
        }
        return items;
    }

    internal async Task<StoreOperationScope> RequireStoreScope(NpgsqlConnection db, NpgsqlTransaction tx,
        HttpContext context, Guid store, string[] roles, CancellationToken ct)
    {
        var who = await Require(db, tx, context, roles, null, ct);
        var organizations = new List<Guid>(2);
        NpgsqlCommand command;
        if (who.Roles.Contains("administrator", StringComparer.Ordinal))
        {
            command = db.Sql(tx, "SELECT org_id FROM stores WHERE id=$1 ORDER BY org_id LIMIT 2", store);
        }
        else
        {
            command = db.Sql(tx, """
                SELECT s.org_id FROM stores s
                JOIN platform_support_grants g ON (g.org_id, g.store_id) = (s.org_id, s.id)
                WHERE s.id=$1 AND g.issuer=$2 AND g.subject=$3
                  AND g.revoked_at IS NULL AND g.expires_at>statement_timestamp()
                ORDER BY s.org_id LIMIT 2
                """, store, who.Issuer, who.Subject);
        }
        await using (command)
        await using (var rows = await command.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct))
                organizations.Add(rows.GetGuid(0));
        if (organizations.Count == 0)
            throw new PosError(who.Roles.Contains("administrator", StringComparer.Ordinal) ? 404 : 403,
                who.Roles.Contains("administrator", StringComparer.Ordinal) ? "store_not_found" : "support_scope_expired");
        if (organizations.Count > 1)
            throw new PosError(409, "platform_store_ambiguous");
        return new(who.Issuer, who.Subject, who.Roles, organizations[0]);
    }

    private static Guid? NullableGuid(NpgsqlDataReader rows, int ordinal) =>
        rows.IsDBNull(ordinal) ? null : rows.GetGuid(ordinal);
    private static DateTime? NullableDateTime(NpgsqlDataReader rows, int ordinal) =>
        rows.IsDBNull(ordinal) ? null : rows.GetDateTime(ordinal);
    private static int? NullableInt32(NpgsqlDataReader rows, int ordinal) =>
        rows.IsDBNull(ordinal) ? null : rows.GetInt32(ordinal);
    private static string? NullableString(NpgsqlDataReader rows, int ordinal) =>
        rows.IsDBNull(ordinal) ? null : rows.GetString(ordinal);
    internal static async Task Log(NpgsqlConnection db, NpgsqlTransaction tx, HttpContext ctx, string action, string reason, CancellationToken ct,
        Guid? org = null, Guid? store = null, Guid? register = null, Guid? device = null)
    {
        var (issuer, subject) = Access.ReadHost(ctx);
        await db.Run(tx, ct, """
          INSERT INTO platform_audit(issuer,subject,action,reason,result,org_id,store_id,register_id,device_id,request_id)
          VALUES($1,$2,$3,$4,'succeeded',NULLIF($5,$9),NULLIF($6,$9),NULLIF($7,$9),NULLIF($8,$9),$10)
          """, issuer, subject, action, Text(reason), org ?? Guid.Empty, store ?? Guid.Empty, register ?? Guid.Empty, device ?? Guid.Empty,
          Guid.Empty, ctx.TraceIdentifier);
    }
    public async Task<JsonObject> Me(HttpContext ctx, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var who = await Require(db, tx, ctx, ["administrator", "support", "release"], null, ct);
        return new()
        {
            ["roles"] = JsonSerializer.SerializeToNode(who.Roles)
        };
    }
    public async Task<JsonArray> Stores(HttpContext ctx, string? q, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var who = await Require(db, tx, ctx, ["administrator", "support"], null, ct);
        var result = await Query(db, tx, """
          SELECT o.id AS organization_id,o.name AS organization_name,s.id AS store_id,s.name AS store_name,
            s.is_test,s.platform_version AS version,s.latitude,s.longitude,s.address,s.location_source,
            CASE WHEN $2 THEN (SELECT st.subject FROM staff st JOIN staff_stores ss ON (ss.org_id,ss.staff_id)=(st.org_id,st.id)
               JOIN staff_store_roles sr ON (sr.org_id,sr.store_id,sr.staff_id)=(ss.org_id,ss.store_id,ss.staff_id)
               WHERE ss.org_id=s.org_id AND ss.store_id=s.id AND ss.active AND st.active AND sr.role='owner' LIMIT 1) END AS owner_subject,
            CASE WHEN s.suspended_at IS NOT NULL OR o.suspended_at IS NOT NULL THEN 'suspended' ELSE 'active' END AS status
          FROM organizations o JOIN stores s ON s.org_id=o.id
          WHERE (o.name ILIKE $1 OR s.name ILIKE $1)
            AND ($2 OR EXISTS(SELECT 1 FROM platform_support_grants g WHERE g.issuer=$3 AND g.subject=$4
                 AND g.store_id=s.id AND g.org_id=s.org_id AND g.revoked_at IS NULL AND g.expires_at>statement_timestamp()))
          ORDER BY o.name,s.name,o.id,s.id LIMIT $5 OFFSET $6
          """, ct, "%" + (q ?? "") + "%", who.Roles.Contains("administrator"), who.Issuer, who.Subject,
          page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task CreateStore(HttpContext ctx, OpsStore input, CancellationToken ct)
    {
        if (input.OrganizationId == Guid.Empty || input.StoreId == Guid.Empty ||
            input.Latitude.HasValue != input.Longitude.HasValue || input.Latitude is < -90 or > 90 ||
            input.Longitude is < -180 or > 180 || input.LocationSource is not (null or "map" or "manual" or "device"))
            throw new PosError(400, "invalid_platform_input");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        await db.Run(tx, ct, "INSERT INTO organizations(id,name,is_test) VALUES($1,$2,$3) ON CONFLICT DO NOTHING",
          input.OrganizationId, Text(input.OrganizationName, 120), input.IsTest);
        await using (var existing = db.Sql(tx, "SELECT 1 FROM organizations WHERE id=$1 AND name=$2 AND is_test=$3 AND suspended_at IS NULL",
          input.OrganizationId, input.OrganizationName.Trim(), input.IsTest))
            if (await existing.ExecuteScalarAsync(ct) is null)
                throw new PosError(409, "organization_conflict");
        var address = string.IsNullOrWhiteSpace(input.Address) ? null : Text(input.Address, 300);
        var inserted = await db.Run(tx, ct, """
          INSERT INTO stores(org_id,id,name,time_zone,is_test,platform_version,latitude,longitude,address,location_source)
          VALUES($1,$2,$3,'Asia/Tashkent',$4,1,$5,$6,NULLIF($7,''),NULLIF($8,'')) ON CONFLICT DO NOTHING
          """, input.OrganizationId, input.StoreId, Text(input.StoreName, 120), input.IsTest,
          input.Latitude.HasValue ? input.Latitude.Value : DBNull.Value,
          input.Longitude.HasValue ? input.Longitude.Value : DBNull.Value, address ?? "", input.LocationSource ?? "");
        if (inserted == 0)
        {
            await using var replay = db.Sql(tx, "SELECT 1 FROM stores WHERE org_id=$1 AND id=$2 AND name=$3 AND is_test=$4",
                input.OrganizationId, input.StoreId, input.StoreName.Trim(), input.IsTest);
            if (await replay.ExecuteScalarAsync(ct) is null) throw new PosError(409, "store_id_conflict");
            await tx.CommitAsync(ct);
            return;
        }
        await Log(db, tx, ctx, "store.created", input.Reason, ct, input.OrganizationId, input.StoreId);
        await tx.CommitAsync(ct);
    }
    public async Task StoreStatus(HttpContext ctx, Guid org, Guid store, bool suspended, OpsChange input, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        var changed = await db.Run(tx, ct, """
          UPDATE stores SET suspended_at=CASE WHEN $4 THEN statement_timestamp() ELSE NULL END,
             platform_version=platform_version+1 WHERE org_id=$1 AND id=$2 AND platform_version=$3
          """, org, store, input.ExpectedVersion, suspended);
        if (changed != 1)
            throw new PosError(409, "platform_store_version_conflict");
        await Log(db, tx, ctx, suspended ? "store.suspended" : "store.resumed", input.Reason, ct, org, store);
        await tx.CommitAsync(ct);
    }
    public async Task RenameStore(HttpContext ctx, Guid org, Guid store, OpsRename input, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        if (await db.Run(tx, ct, "UPDATE stores SET name=$4,platform_version=platform_version+1 WHERE org_id=$1 AND id=$2 AND platform_version=$3",
            org, store, input.ExpectedVersion, Text(input.Name, 120)) != 1)
            throw new PosError(409, "platform_store_version_conflict");
        await Log(db, tx, ctx, "store.renamed", input.Reason, ct, org, store);
        await tx.CommitAsync(ct);
    }
    public async Task<IReadOnlyList<PlatformRegisterCard>> Registers(HttpContext ctx, Guid store,
        int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await RequireStoreScope(db, tx, ctx, store, ["administrator", "support"], ct);
        var staleAfter = PlatformMonitoringOptions.Read(configuration).StaleAfterMinutes;
        await using var command = db.Sql(tx, """
            SELECT c.org_id,c.store_id,c.id,c.name,c.active,c.binding_id,c.device_id,c.device_name,
              c.binding_version,c.binding_last_seen,c.platform,c.client_version,c.telemetry_at,c.pending_count,
              c.oldest_pending_at,c.error_code,c.request_id,c.update_error,c.shift_id,c.opened_at,
              c.occupancy,c.shift_status,
              CASE WHEN c.telemetry_at IS NULL OR c.telemetry_at < statement_timestamp()-($3*interval '1 minute')
                   THEN 'Нет свежих данных' ELSE 'Актуально' END
            FROM platform_register_cards c
            WHERE (c.org_id,c.store_id)=($1,$2)
            ORDER BY lower(c.name),c.id LIMIT $4 OFFSET $5
            """, scope.Organization, store, staleAfter, page.Limit + 1, page.Offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<PlatformRegisterCard> result = [];
        while (await rows.ReadAsync(ct))
            result.Add(new(rows.GetGuid(0), rows.GetGuid(1), rows.GetGuid(2), rows.GetString(3), rows.GetBoolean(4),
                NullableGuid(rows, 5), NullableGuid(rows, 6), NullableString(rows, 7), NullableInt32(rows, 8),
                NullableDateTime(rows, 9), NullableString(rows, 10), NullableString(rows, 11),
                NullableDateTime(rows, 12), NullableInt32(rows, 13), NullableDateTime(rows, 14),
                NullableString(rows, 15), NullableString(rows, 16), NullableString(rows, 17), NullableGuid(rows, 18),
                NullableDateTime(rows, 19), rows.GetString(20), rows.GetString(21), rows.GetString(22)));
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task RevokeDevice(HttpContext ctx, Guid store, Guid register, OpsChange input, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var storeScope = await RequireStoreScope(db, tx, ctx, store, ["administrator"], ct);
        var who = (storeScope.Issuer, storeScope.Subject, storeScope.Roles);
        await Access.LockRegister(db, tx, register, ct);
        await using var cmd = db.Sql(tx, """
          UPDATE register_device_bindings SET revoked_at=statement_timestamp(),platform_revoked_by=$4,
            revoked_reason=$5,version=version+1 WHERE store_id=$1 AND register_id=$2 AND version=$3
            AND revoked_at IS NULL RETURNING org_id,device_id
          """, store, register, input.ExpectedVersion, who.Subject, Text(input.Reason));
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct))
            throw new PosError(409, "register_binding_changed");
        var org = rows.GetGuid(0);
        var device = rows.GetGuid(1);
        await rows.DisposeAsync();
        if (org != storeScope.Organization)
            throw new PosError(404, "register_not_found");
        await Log(db, tx, ctx, "device.revoked", input.Reason, ct, org, store, register, device);
        await tx.CommitAsync(ct);
    }
    public async Task Heartbeat(HttpContext ctx, OpsHeartbeat input, CancellationToken ct)
    {
        if (input.Platform is not ("Desktop" or "Android") || input.PendingCount < 0 || input.PendingCount > 1000000 ||
          input.OldestPendingAt > DateTime.UtcNow.AddMinutes(1))
            throw new PosError(400, "invalid_heartbeat");
        var version = Text(input.ClientVersion, 64);
        foreach (var value in new[] { input.ErrorCode, input.RequestId, input.UpdateError })
            if (value is not null)
                Text(value, 100);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await Access.RequireRegisterHeartbeat(db, tx, ctx, input.DeviceId, ct);
        await db.Run(tx, ct, """
          INSERT INTO platform_device_health(org_id,store_id,register_id,device_id,platform,client_version,pending_count,
             oldest_pending_at,error_code,request_id,update_error)
          VALUES($1,$2,$3,$4,$5,$6,$7,CASE WHEN $7=0 THEN NULL ELSE NULLIF($8,'0001-01-01'::timestamptz) END,
             NULLIF($9,''),NULLIF($10,''),NULLIF($11,''))
          ON CONFLICT(org_id,store_id,register_id,device_id) DO UPDATE SET platform=excluded.platform,
             client_version=excluded.client_version,pending_count=excluded.pending_count,
             oldest_pending_at=excluded.oldest_pending_at,error_code=excluded.error_code,
             request_id=excluded.request_id,update_error=excluded.update_error,received_at=statement_timestamp()
          """, scope.Organization, scope.Store, scope.Register, input.DeviceId, input.Platform, version, input.PendingCount,
          input.OldestPendingAt ?? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), input.ErrorCode ?? "", input.RequestId ?? "", input.UpdateError ?? "");
        await tx.CommitAsync(ct);
    }
    public async Task<IReadOnlyList<PlatformIncidentCard>> Incidents(HttpContext ctx, Guid? store,
        string? clientPlatform, string? version, Guid? register, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var who = await Require(db, tx, ctx, ["administrator", "support"], store, ct);
        var staleAfter = PlatformMonitoringOptions.Read(configuration).StaleAfterMinutes;
        await using var command = db.Sql(tx, """
          SELECT i.id,i.org_id,i.store_id,i.register_id,i.device_id,i.kind,i.opened_at,i.last_signal_at,
             i.resolved_at,i.acknowledged_at,c.name,b.last_seen_at AS binding_last_seen,
             h.received_at AS telemetry_at,h.client_version,h.platform,c.shift_status,
             h.pending_count,h.oldest_pending_at,coalesce(h.error_code,bc.error_code) AS error_code,h.request_id,
             CASE WHEN coalesce(h.received_at,bc.completed_at)<statement_timestamp()-($8*interval '1 minute')
                  OR coalesce(h.received_at,bc.completed_at) IS NULL THEN 'Нет свежих данных' ELSE 'Актуально' END AS freshness
          FROM platform_incidents i LEFT JOIN platform_register_cards c
            ON (c.org_id,c.store_id,c.id)=(i.org_id,i.store_id,i.register_id)
          LEFT JOIN platform_device_health h ON (h.org_id,h.store_id,h.register_id,h.device_id)=(i.org_id,i.store_id,i.register_id,i.device_id)
          LEFT JOIN LATERAL (SELECT last_seen_at FROM register_device_bindings rb WHERE
             (rb.org_id,rb.store_id,rb.register_id,rb.device_id)=(i.org_id,i.store_id,i.register_id,i.device_id)
             ORDER BY created_at DESC LIMIT 1) b ON true
          LEFT JOIN LATERAL (SELECT completed_at,error_code FROM platform_backup_checks WHERE kind='backup'
             ORDER BY completed_at DESC LIMIT 1) bc ON i.kind='backup'
          WHERE ($1 OR EXISTS(SELECT 1 FROM platform_support_grants g WHERE g.issuer=$2 AND g.subject=$3
             AND g.store_id=i.store_id AND g.org_id=i.org_id AND g.revoked_at IS NULL AND g.expires_at>statement_timestamp()))
          AND ($4='00000000-0000-0000-0000-000000000000'::uuid OR i.store_id=$4) AND ($5='' OR h.platform=$5)
          AND ($6='' OR h.client_version=$6) AND ($7='00000000-0000-0000-0000-000000000000'::uuid OR i.register_id=$7)
          ORDER BY i.opened_at DESC,i.id DESC LIMIT $9 OFFSET $10
          """, who.Roles.Contains("administrator"), who.Issuer, who.Subject, store ?? Guid.Empty,
             clientPlatform ?? "", version ?? "", register ?? Guid.Empty, staleAfter, page.Limit + 1, page.Offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<PlatformIncidentCard> incidents = [];
        while (await rows.ReadAsync(ct))
            incidents.Add(new(rows.GetGuid(0), NullableGuid(rows, 1), NullableGuid(rows, 2),
                NullableGuid(rows, 3), NullableGuid(rows, 4), rows.GetString(5), rows.GetDateTime(6),
                rows.GetDateTime(7), NullableDateTime(rows, 8), NullableDateTime(rows, 9), NullableString(rows, 10),
                NullableDateTime(rows, 11), NullableDateTime(rows, 12), NullableString(rows, 13),
                NullableString(rows, 14), NullableString(rows, 15), NullableInt32(rows, 16),
                NullableDateTime(rows, 17), NullableString(rows, 18), NullableString(rows, 19), rows.GetString(20)));
        return CompletePage(ctx, incidents, page.Offset, page.Limit);
    }
    public async Task<JsonArray> Support(HttpContext ctx, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var who = await Require(db, tx, ctx, ["administrator", "support"], null, ct);
        var result = await Query(db, tx, """
          SELECT g.id,g.issuer,g.subject,g.org_id,g.store_id,g.ticket,g.expires_at,g.revoked_at,g.version,
            coalesce(l.display_name,l.username,g.subject) AS display_name,l.username,
            o.name AS organization_name,s.name AS store_name
          FROM platform_support_grants g
          JOIN organizations o ON o.id=g.org_id
          JOIN stores s ON (s.org_id,s.id)=(g.org_id,g.store_id)
          LEFT JOIN platform_identity_labels l ON (l.issuer,l.subject)=(g.issuer,g.subject)
          WHERE $1 OR (g.issuer=$2 AND g.subject=$3) ORDER BY g.expires_at DESC,g.id DESC LIMIT $4 OFFSET $5
          """, ct, who.Roles.Contains("administrator"), who.Issuer, who.Subject, page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task GrantSupport(HttpContext ctx, OpsSupport input, CancellationToken ct)
    {
        var maximumHours = Math.Clamp(configuration.GetValue<int?>("Platform:SupportMaximumHours") ?? 24, 1, 168);
        if (input.ExpiresAt <= DateTime.UtcNow || input.ExpiresAt > DateTime.UtcNow.AddHours(maximumHours))
            throw new PosError(400, "support_expiry_invalid");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        await using (var account = db.Sql(tx, "SELECT 1 FROM platform_team_roles WHERE issuer=$1 AND subject=$2 AND role='support'", input.Issuer, input.Subject))
            if (await account.ExecuteScalarAsync(ct) is null)
                throw new PosError(400, "support_account_required");
        await db.Run(tx, ct, "INSERT INTO platform_support_grants(id,issuer,subject,org_id,store_id,ticket,expires_at) VALUES($1,$2,$3,$4,$5,$6,$7)",
            input.Id, Text(input.Issuer), Text(input.Subject, 256), input.OrganizationId, input.StoreId, Text(input.Ticket, 120), input.ExpiresAt);
        await Log(db, tx, ctx, "support.granted", input.Reason, ct, input.OrganizationId, input.StoreId);
        await tx.CommitAsync(ct);
    }
    public async Task RevokeSupport(HttpContext ctx, Guid id, OpsChange input, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        if (await db.Run(tx, ct, "UPDATE platform_support_grants SET revoked_at=statement_timestamp(),version=version+1 WHERE id=$1 AND version=$2 AND revoked_at IS NULL", id, input.ExpectedVersion) != 1)
            throw new PosError(409, "support_grant_changed");
        await Log(db, tx, ctx, "support.revoked", input.Reason, ct);
        await tx.CommitAsync(ct);
    }
    public async Task<JsonArray> Suppliers(HttpContext ctx, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        var result = await Query(db, tx, """
            SELECT s.id,s.code AS supplier_code,s.name,s.phone,s.active,s.created_at,s.version,a.username,a.subject,
              (SELECT count(*) FROM trade_items i WHERE i.supplier_id=s.id) AS catalog_count
            FROM trade_suppliers s
            LEFT JOIN LATERAL (SELECT username,subject FROM trade_supplier_accounts
              WHERE supplier_id=s.id AND active ORDER BY subject LIMIT 1) a ON true
            ORDER BY s.name,s.id LIMIT $1 OFFSET $2
            """, ct,
            page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task SupplierStatus(HttpContext ctx, Guid id, bool active, OpsChange input, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        if (await db.Run(tx, ct, "UPDATE trade_suppliers SET active=$2,version=version+1 WHERE id=$1 AND version=$3", id, active, input.ExpectedVersion) != 1)
            throw new PosError(409, "supplier_changed");
        await db.Run(tx, ct, "UPDATE trade_supplier_accounts SET active=$2 WHERE supplier_id=$1", id, active);
        await Log(db, tx, ctx, active ? "supplier.resumed" : "supplier.suspended", input.Reason, ct);
        await tx.CommitAsync(ct);
    }
    public async Task<JsonArray> Backups(HttpContext ctx, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        var result = await Query(db, tx,
            "SELECT * FROM platform_backup_checks ORDER BY completed_at DESC,id DESC LIMIT $1 OFFSET $2", ct,
            page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task Backup(HttpContext ctx, OpsBackup input, CancellationToken ct)
    {
        if (input.Kind is not ("backup" or "restore") || input.Checksum.Length != 64 || !input.Checksum.All(Uri.IsHexDigit))
            throw new PosError(400, "invalid_backup_result");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["administrator"], null, ct);
        await db.Run(tx, ct, "INSERT INTO platform_backup_checks(id,kind,succeeded,checked_database,checksum,error_code) VALUES($1,$2,$3,$4,$5,NULLIF($6,''))",
          input.Id, input.Kind, input.Succeeded, Text(input.CheckedDatabase, 120), input.Checksum, input.ErrorCode is null ? "" : Text(input.ErrorCode, 100));
        await Log(db, tx, ctx, "backup." + input.Kind, "Результат задания резервного копирования", ct);
        await tx.CommitAsync(ct);
    }
    public async Task<JsonArray> Audit(HttpContext ctx, Guid? store, string? actor, string? action, string? result,
        DateTime? from, DateTime? to, int? offset, int? limit, CancellationToken ct, Guid? device = null,
        Guid? register = null)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var who = await Require(db, tx, ctx, ["administrator", "support"], store, ct);
        var resultRows = await Query(db, tx, """
          SELECT a.*,coalesce(l.display_name,l.username,a.subject) AS actor_display_name,l.username AS actor_username,
            s.name AS store_name,r.name AS register_name
          FROM platform_audit a
          LEFT JOIN platform_identity_labels l ON (l.issuer,l.subject)=(a.issuer,a.subject)
          LEFT JOIN stores s ON (s.org_id,s.id)=(a.org_id,a.store_id)
          LEFT JOIN registers r ON (r.org_id,r.store_id,r.id)=(a.org_id,a.store_id,a.register_id)
          WHERE
            ($1 OR EXISTS(SELECT 1 FROM platform_support_grants g WHERE g.issuer=$2 AND g.subject=$3 AND
             g.store_id=a.store_id AND g.org_id=a.org_id AND g.revoked_at IS NULL AND g.expires_at>statement_timestamp()))
            AND ($4='00000000-0000-0000-0000-000000000000'::uuid OR a.store_id=$4)
            AND ($5='' OR a.subject=$5) AND ($6='' OR a.action=$6) AND ($7='' OR a.result=$7)
            AND a.occurred_at BETWEEN $8 AND $9
            AND ($10='00000000-0000-0000-0000-000000000000'::uuid OR a.device_id=$10)
            AND ($11='00000000-0000-0000-0000-000000000000'::uuid OR a.register_id=$11)
            ORDER BY a.occurred_at DESC,a.id DESC LIMIT $12 OFFSET $13
          """, ct, who.Roles.Contains("administrator"), who.Issuer, who.Subject, store ?? Guid.Empty, actor ?? "", action ?? "", result ?? "",
          from ?? DateTime.UtcNow.AddDays(-30), to ?? DateTime.UtcNow, device ?? Guid.Empty, register ?? Guid.Empty,
          page.Limit + 1, page.Offset);
        return CompletePage(ctx, resultRows, page.Offset, page.Limit);
    }
}
