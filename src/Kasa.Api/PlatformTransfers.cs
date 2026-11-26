using Npgsql;
using System.Text.Json.Nodes;
namespace Kasa.Api;

public sealed record OpsTransfer(int ExpectedVersion, Guid DeviceId, string Reason);
internal sealed partial class PlatformOperations
{
    public async Task TransferDevice(HttpContext ctx, Guid store, Guid register, OpsTransfer input, CancellationToken ct)
    {
        if (input.DeviceId == Guid.Empty)
            throw new PosError(400, "invalid_transfer_device");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var scope = await RequireStoreScope(db, tx, ctx, store, ["administrator"], ct);
        await Access.LockRegister(db, tx, register, ct);
        await using var binding = db.Sql(tx, "SELECT org_id,device_id FROM register_device_bindings WHERE org_id=$1 AND store_id=$2 AND register_id=$3 AND version=$4 AND revoked_at IS NULL FOR UPDATE", scope.Organization, store, register, input.ExpectedVersion);
        await using var rows = await binding.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct))
            throw new PosError(409, "register_binding_changed");
        var org = rows.GetGuid(0);
        var old = rows.GetGuid(1);
        await rows.DisposeAsync();
        if (old == input.DeviceId)
            throw new PosError(400, "same_transfer_device");
        await db.Run(tx, ct, "UPDATE register_device_bindings SET revoked_at=statement_timestamp(),platform_revoked_by=$4,revoked_reason=$5,version=version+1 WHERE org_id=$1 AND store_id=$2 AND register_id=$3 AND revoked_at IS NULL",
          org, store, register, scope.Subject, Text(input.Reason));
        await db.Run(tx, ct, """
          INSERT INTO platform_register_transfers(org_id,store_id,register_id,device_id,expires_at) VALUES($1,$2,$3,$4,statement_timestamp()+interval '30 minutes')
          ON CONFLICT(org_id,store_id,register_id) DO UPDATE SET device_id=excluded.device_id,expires_at=excluded.expires_at,consumed_at=NULL
          """, org, store, register, input.DeviceId);
        await Log(db, tx, ctx, "device.transfer_authorized", input.Reason, ct, org, store, register, input.DeviceId);
        await tx.CommitAsync(ct);
    }
    public async Task<IReadOnlyList<PlatformInstallation>> Installations(HttpContext ctx, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["release"], null, ct);
        var staleAfter = PlatformMonitoringOptions.Read(configuration).StaleAfterMinutes;
        await using var command = db.Sql(tx, """
            SELECT store_id,id,name,platform,client_version,update_error,telemetry_at,
              CASE WHEN telemetry_at IS NULL OR telemetry_at<statement_timestamp()-($1*interval '1 minute')
                   THEN 'Нет свежих данных' ELSE 'Актуально' END
            FROM platform_register_cards ORDER BY store_id,lower(name),id LIMIT $2 OFFSET $3
            """, staleAfter, page.Limit + 1, page.Offset);
        await using var rows = await command.ExecuteReaderAsync(ct);
        List<PlatformInstallation> result = [];
        while (await rows.ReadAsync(ct))
            result.Add(new(rows.GetGuid(0), rows.GetGuid(1), rows.GetString(2), NullableString(rows, 3),
                NullableString(rows, 4), NullableString(rows, 5), NullableDateTime(rows, 6), rows.GetString(7)));
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
}
