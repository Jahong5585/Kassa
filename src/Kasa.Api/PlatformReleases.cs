using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
namespace Kasa.Api;

internal sealed partial class PlatformOperations
{
    private string ReleaseDirectory => Path.GetFullPath(configuration["Platform:ReleaseDirectory"] ??
        Path.Combine(AppContext.BaseDirectory, "platform-releases"));
    public async Task<JsonArray> Releases(HttpContext ctx, int? offset, int? limit, CancellationToken ct)
    {
        var page = Page(offset, limit);
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["release"], null, ct);
        var result = await Query(db, tx, "SELECT * FROM platform_releases ORDER BY created_at DESC,id DESC LIMIT $1 OFFSET $2", ct, page.Limit + 1, page.Offset);
        return CompletePage(ctx, result, page.Offset, page.Limit);
    }
    public async Task CreateRelease(HttpContext ctx, OpsRelease input, CancellationToken ct)
    {
        var unsignedTest = input.AllowUnsignedTest && input.Platform == "Desktop" &&
            string.IsNullOrWhiteSpace(input.Signature) && string.IsNullOrWhiteSpace(input.SignerKeyId);
        if (input.Id == Guid.Empty || input.Platform is not ("Desktop" or "Android") ||
           input.ApiMin < 1 || input.ApiMax < input.ApiMin || input.Sha256.Length != 64 || !input.Sha256.All(Uri.IsHexDigit) ||
           Path.GetFileName(input.FileName) != input.FileName ||
           !input.FileName.EndsWith(input.Platform == "Desktop" ? ".exe" : ".apk", StringComparison.OrdinalIgnoreCase) ||
           (!unsignedTest && (string.IsNullOrWhiteSpace(input.Signature) || string.IsNullOrWhiteSpace(input.SignerKeyId))))
            throw new PosError(400, "invalid_release");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["release"], null, ct);
        var keys = configuration.GetSection("Platform:ReleaseSignerKeys").Get<Dictionary<string, string>>() ?? [];
        if (!unsignedTest && !keys.ContainsKey(input.SignerKeyId))
            throw new PosError(400, "release_signer_not_trusted");
        await db.Run(tx, ct, """
          INSERT INTO platform_releases(id,platform,version,file_name,sha256,signature,signer_key_id,api_min,api_max,changes,signature_status)
          VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
          """, input.Id, input.Platform, Text(input.Version, 40), Text(input.FileName, 120), input.Sha256.ToLowerInvariant(),
          unsignedTest ? "" : Text(input.Signature, 1500), unsignedTest ? "" : Text(input.SignerKeyId, 120),
          input.ApiMin, input.ApiMax, Text(input.Changes, 4000), unsignedTest ? "unsigned_test" : "verified");
        await Log(db, tx, ctx, "release.created", unsignedTest ? "Неподписанный тестовый черновик" : "Подготовка подписанного выпуска", ct);
        await tx.CommitAsync(ct);
    }
    private async Task VerifyArtifact(NpgsqlConnection db, NpgsqlTransaction tx, Guid id, string path, CancellationToken ct)
    {
        await using var cmd = db.Sql(tx, "SELECT sha256,signature,signer_key_id,signature_status FROM platform_releases WHERE id=$1 FOR UPDATE", id);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct))
            throw new PosError(404, "release_not_found");
        var expected = rows.GetString(0);
        var signature = rows.GetString(1);
        var keyId = rows.GetString(2);
        var signatureStatus = rows.GetString(3);
        await rows.DisposeAsync();
        await using var file = File.OpenRead(path);
        var digest = await SHA256.HashDataAsync(file, ct);
        if (!Convert.ToHexStringLower(digest).Equals(expected, StringComparison.Ordinal))
            throw new PosError(400, "release_checksum_invalid");
        if (signatureStatus == "unsigned_test") return;
        var pem = configuration[$"Platform:ReleaseSignerKeys:{keyId}"] ?? throw new PosError(409, "release_signer_not_trusted");
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            if (!rsa.VerifyHash(digest, Convert.FromBase64String(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new PosError(400, "release_signature_invalid");
        }
        catch (FormatException) { throw new PosError(400, "release_signature_invalid"); }
        catch (CryptographicException) { throw new PosError(400, "release_signature_invalid"); }
    }
    public async Task UploadRelease(HttpContext ctx, Guid id, CancellationToken ct)
    {
        if (ctx.Request.ContentLength is not > 0 or > 524288000)
            throw new PosError(400, "invalid_release_size");
        var requestLimit = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (requestLimit is { IsReadOnly: false })
            requestLimit.MaxRequestBodySize = 524288000;
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["release"], null, ct);
        Directory.CreateDirectory(ReleaseDirectory);
        var staging = Path.Combine(ReleaseDirectory, Guid.NewGuid() + ".tmp");
        try
        {
            await using (var file = File.Create(staging))
                await ctx.Request.Body.CopyToAsync(file, ct);
            if (new FileInfo(staging).Length != ctx.Request.ContentLength)
                throw new PosError(400, "invalid_release_size");
            await VerifyArtifact(db, tx, id, staging, ct);
            await using (var state = db.Sql(tx, "SELECT channel FROM platform_releases WHERE id=$1", id))
                if (await state.ExecuteScalarAsync(ct) as string != "draft")
                    throw new PosError(409, "release_not_draft");
            File.Move(staging, Path.Combine(ReleaseDirectory, id.ToString()), true);
            await db.Run(tx, ct, "UPDATE platform_releases SET file_size=$2 WHERE id=$1", id, new FileInfo(Path.Combine(ReleaseDirectory, id.ToString())).Length);
            await Log(db, tx, ctx, "release.verified", "Файл и SHA-256 проверены; подпись обязательна перед рабочим распространением", ct);
            await tx.CommitAsync(ct);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
    public async Task Rollout(HttpContext ctx, Guid id, OpsRollout input, CancellationToken ct)
    {
        if (input.Channel is not ("test" or "groups" or "stopped") || input.Stores.Length > 1000)
            throw new PosError(400, "invalid_release_channel");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Require(db, tx, ctx, ["release"], null, ct);
        await using (var locked = db.Sql(tx, "SELECT channel,signature_status FROM platform_releases WHERE id=$1 AND revision=$2 FOR UPDATE", id, input.ExpectedVersion))
        {
            await using var row = await locked.ExecuteReaderAsync(ct);
            if (!await row.ReadAsync(ct)) throw new PosError(409, "release_changed");
            var current = row.GetString(0);
            var signatureStatus = row.GetString(1);
            if (input.Channel == "groups" && current is not ("test" or "groups"))
                throw new PosError(409, "test_rollout_required");
            if (input.Channel == "groups" && signatureStatus != "verified")
                throw new PosError(409, "release_signature_required");
        }
        if (input.Channel != "stopped")
        {
            var path = Path.Combine(ReleaseDirectory, id.ToString());
            if (!File.Exists(path))
                throw new PosError(409, "release_file_missing");
            await VerifyArtifact(db, tx, id, path, ct);
        }
        if (input.Channel == "groups" && input.Stores.Length == 0)
            throw new PosError(400, "release_group_required");
        await db.Run(tx, ct, "DELETE FROM platform_release_groups WHERE release_id=$1", id);
        foreach (var store in input.Stores.Distinct())
        {
            if (await db.Run(tx, ct, "INSERT INTO platform_release_groups SELECT $1,org_id,id FROM stores WHERE id=$2", id, store) != 1)
                throw new PosError(400, "store_not_found");
        }
        await db.Run(tx, ct, "UPDATE platform_releases SET channel=$2,revision=revision+1 WHERE id=$1", id, input.Channel);
        await Log(db, tx, ctx, "release." + input.Channel, input.Reason, ct);
        await tx.CommitAsync(ct);
    }
    public async Task<JsonArray> AvailableReleases(HttpContext ctx, Guid store, string clientPlatform, CancellationToken ct)
    {
        if (clientPlatform is not ("Desktop" or "Android"))
            throw new PosError(400, "invalid_client_platform");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        // Release discovery is available to all assigned operational users, including cashier-only staff.
        var scope = await Access.ReadRolesForStore(db, tx, ctx, store, ct);
        return await Query(db, tx, """
          SELECT r.id,r.platform,r.version,r.file_name,r.sha256,r.signature,r.signer_key_id,r.api_min,r.api_max,r.changes
          FROM platform_releases r JOIN stores s ON (s.org_id,s.id)=($1,$2)
          WHERE r.platform=$3 AND ((r.channel='test' AND s.is_test) OR
           (r.channel='groups' AND EXISTS(SELECT 1 FROM platform_release_groups g WHERE
             (g.release_id,g.org_id,g.store_id)=(r.id,s.org_id,s.id))))
          ORDER BY r.created_at DESC LIMIT 10
          """, ct, scope.Organization, store, clientPlatform);
    }
    public async Task<string> DownloadRelease(HttpContext ctx, Guid store, Guid id, string clientPlatform, CancellationToken ct)
    {
        var rows = await AvailableReleases(ctx, store, clientPlatform, ct);
        if (!rows.Any(row => row?["id"]?.GetValue<Guid>() == id))
            throw new PosError(404, "release_not_available");
        var path = Path.Combine(ReleaseDirectory, id.ToString());
        return File.Exists(path) ? path : throw new PosError(404, "release_file_missing");
    }
}
