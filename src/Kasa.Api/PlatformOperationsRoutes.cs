namespace Kasa.Api;

internal static class PlatformOperationsRoutes
{
    internal static void MapPlatformOperations(this RouteGroupBuilder api)
    {
        var ops = api.MapGroup("/platform/operations").WithTags("Platform operations");
        ops.AddEndpointFilter(async (context, next) =>
        {
            foreach (var argument in context.Arguments)
            {
                if (argument is null)
                    continue;
                var type = argument.GetType();
                if (!type.Name.StartsWith("Ops", StringComparison.Ordinal))
                    continue;
                var nullable = new System.Reflection.NullabilityInfoContext();
                foreach (var property in type.GetProperties())
                {
                    if (!property.PropertyType.IsValueType &&
                      nullable.Create(property).ReadState == System.Reflection.NullabilityState.NotNull &&
                      property.GetValue(argument) is null)
                        throw new PosError(400, "invalid_platform_input");
                }
            }

            try
            {
                return await next(context);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                var http = context.HttpContext;
                var (issuer, subject) = Access.ReadHost(http);
                var source = http.RequestServices.GetRequiredService<Npgsql.NpgsqlDataSource>();
                try
                {
                    await using var connection = await source.OpenConnectionAsync(CancellationToken.None);
                    await using var tx = await connection.BeginTransactionAsync(CancellationToken.None);
                    await connection.Run(tx, CancellationToken.None,
                      "INSERT INTO platform_audit(issuer,subject,action,result,reason,request_id) VALUES($1,$2,$3,$4,$5,$6)",
                      issuer, subject, http.Request.Method + " " + http.Request.Path,
                      error is PosError { Status: 401 or 403 } ? "denied" : "failed",
                      error is PosError problem ? problem.Code : "platform_operation_failed", http.TraceIdentifier);
                    await tx.CommitAsync(CancellationToken.None);
                }
                catch (Exception)
                {
                    http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("PlatformAudit")
                        .LogWarning("Platform audit persistence unavailable");
                }
                throw;
            }
        });

        ops.MapPost("/scan", async (PlatformOperations s, Npgsql.NpgsqlDataSource db,
            IConfiguration configuration, HttpContext c, CancellationToken ct) =>
        {
            await s.Me(c, ct);
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            await s.Require(connection, tx, c, ["administrator"], null, ct);
            await PlatformMonitoring.Scan(db, PlatformMonitoringOptions.Read(configuration), ct);
            return TypedResults.NoContent();
        }).WithName("RefreshPlatformIncidents");
        ops.MapGet("/status", async (PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Status(c, ct))).WithName("PlatformSystemStatus");
        ops.MapGet("/team", async (int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Team(c, offset, limit, ct))).WithName("PlatformTeamRoles");
        ops.MapPost("/access-requests", async (OpsRecoveryRequest body, PlatformOperations s, HttpContext c, CancellationToken ct) =>
        {
            await s.RecordRecoveryRequest(c, body, ct);
            return TypedResults.NoContent();
        }).WithName("RecordVerifiedRecoveryRequest");
        ops.MapGet("/access-requests", async (int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.AccessRequests(c, offset, limit, ct))).WithName("PlatformAccessRequests");
        ops.MapPost("/incidents/{id:guid}/acknowledge", async (Guid id, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.Acknowledge(c, id, ct); return TypedResults.NoContent(); }).WithName("AcknowledgePlatformIncident");
        ops.MapPut("/catalog/{id:guid}/name", async (Guid id, OpsRename body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.RenameCommon(c, id, body, ct); return TypedResults.NoContent(); }).WithName("RenameCommonProduct");
        ops.MapPost("/organizations/{org:guid}/stores/{store:guid}/owner-account", async (Guid org, Guid store, CreatePlatformOwnerAccount body, PlatformService s, HttpContext c, CancellationToken ct) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await s.CreateOwnerAccount(c, org, store, body, ct, true));
        }).WithName("AssignPlatformOwnerAccount");
        ops.MapPost("/organizations/{org:guid}/stores/{store:guid}/recovery", async (Guid org, Guid store, OpsRecovery body, PlatformService s, HttpContext c, CancellationToken ct) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await s.RecoverOwner(c, org, store, body, ct));
        }).WithName("RecoverPlatformOwnerByRequest");
        ops.MapPost("/suppliers/{id:guid}/invite", async (Guid id, PlatformOperations s, HttpContext c, CancellationToken ct) =>
        {
            await s.InviteSupplier(c, id, ct);
            c.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new
            {
                code = c.Items["supplierInviteCode"],
                expiresInHours = 24
            });
        }).WithName("InvitePlatformSupplier");
        api.MapPost("/supplier-trade/accept-invite", async (OpsInvite body, PlatformOperations s, HttpContext c, CancellationToken ct) =>
        {
            await s.AcceptInvite(c, body, ct);
            return TypedResults.NoContent();
        }).WithName("AcceptSupplierInvitation");
        api.MapPost("/stores/{store:guid}/access-recovery-requests", async (Guid store, OpsInvite body, PlatformOperations s, HttpContext c, CancellationToken ct) =>
        {
            await s.RequestRecovery(c, store, body.Code, ct);
            return TypedResults.NoContent();
        }).WithName("RequestStoreAccessRecovery");

        ops.MapGet("/installations", async (int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Installations(c, offset, limit, ct))).WithName("InstalledClientVersions");
        ops.MapPost("/stores/{store:guid}/registers/{register:guid}/transfer", async (Guid store, Guid register, OpsTransfer body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.TransferDevice(c, store, register, body, ct); return TypedResults.NoContent(); }).WithName("AuthorizeRegisterDeviceTransfer");
        ops.MapGet("/me", async (PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Me(c, ct))).WithName("PlatformOperationsIdentity");
        ops.MapGet("/stores", async (string? q, int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Stores(c, q, offset, limit, ct))).WithName("PlatformOrganizationStores");
        ops.MapPost("/stores", async (OpsStore body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.CreateStore(c, body, ct); return TypedResults.NoContent(); }).WithName("CreateOrganizationStore");
        ops.MapPost("/organizations/{org:guid}/stores/{store:guid}/status", async (Guid org, Guid store, bool suspended, OpsChange body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.StoreStatus(c, org, store, suspended, body, ct); return TypedResults.NoContent(); }).WithName("ChangePlatformStoreStatus");
        ops.MapPut("/organizations/{org:guid}/stores/{store:guid}/name", async (Guid org, Guid store, OpsRename body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.RenameStore(c, org, store, body, ct); return TypedResults.NoContent(); }).WithName("RenameOrganizationStore");
        ops.MapPut("/organizations/{org:guid}/stores/{store:guid}/location", async (Guid org, Guid store, OpsStoreLocation body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.StoreLocation(c, org, store, body, ct); return TypedResults.NoContent(); }).WithName("UpdateOrganizationStoreLocation");
        ops.MapGet("/stores/{store:guid}/registers", async (Guid store, int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Registers(c, store, offset, limit, ct))).WithName("PlatformRegisterCards");
        ops.MapGet("/stores/{store:guid}/catalog", async (Guid store, string? q, int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.StoreCatalog(c, store, q, offset, limit, ct))).WithName("PlatformStoreCatalog");
        ops.MapPost("/stores/{store:guid}/registers/{register:guid}/revoke", async (Guid store, Guid register, OpsChange body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.RevokeDevice(c, store, register, body, ct); return TypedResults.NoContent(); }).WithName("PlatformRevokeLostDevice");
        ops.MapGet("/incidents", async (Guid? store, string? clientPlatform, string? version, Guid? register, int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Incidents(c, store, clientPlatform, version, register, offset, limit, ct))).WithName("PlatformIncidentCards");
        ops.MapGet("/support", async (int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Support(c, offset, limit, ct))).WithName("PlatformSupportGrants");
        ops.MapPost("/support", async (OpsSupport body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.GrantSupport(c, body, ct); return TypedResults.NoContent(); }).WithName("GrantScopedSupport");
        ops.MapPost("/support/{id:guid}/revoke", async (Guid id, OpsChange body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.RevokeSupport(c, id, body, ct); return TypedResults.NoContent(); }).WithName("RevokeScopedSupport");
        ops.MapGet("/suppliers", async (int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Suppliers(c, offset, limit, ct))).WithName("PlatformSupplierAccounts");
        ops.MapPost("/suppliers/{id:guid}/status", async (Guid id, bool active, OpsChange body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.SupplierStatus(c, id, active, body, ct); return TypedResults.NoContent(); }).WithName("PlatformSupplierStatus");
        ops.MapPost("/suppliers/{id:guid}/credentials", async (Guid id, OpsSupplierCredentials body, PlatformOperations s, HttpContext c, CancellationToken ct) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await s.SupplierCredentials(c, id, body, ct));
        }).WithName("ResetPlatformSupplierCredentials");
        ops.MapGet("/suppliers/{id:guid}/catalog", async (Guid id, string? q, int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.SupplierCatalog(c, id, q, offset, limit, ct))).WithName("PlatformSupplierCatalog");
        ops.MapGet("/suppliers/{id:guid}/qr", async (Guid id, PlatformOperations s, HttpContext c, CancellationToken ct) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await s.SupplierQr(c, id, ct));
        }).WithName("PlatformSupplierQrCode");
        ops.MapGet("/backups", async (int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Backups(c, offset, limit, ct))).WithName("PlatformBackupResults");
        ops.MapPost("/backups", async (OpsBackup body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.Backup(c, body, ct); return TypedResults.NoContent(); }).WithName("RecordPlatformBackupResult");
        ops.MapGet("/audit", async (Guid? store, string? actor, string? action, string? result, DateTime? from, DateTime? to, Guid? device, Guid? register, int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Audit(c, store, actor, action, result, from, to, offset, limit, ct, device, register))).WithName("PlatformOperationsAudit");
        ops.MapGet("/catalog", async (string? q, int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Catalog(c, q, false, offset, limit, ct))).WithName("PlatformCommonCatalog");
        ops.MapGet("/catalog/proposals", async (int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Catalog(c, null, true, offset, limit, ct))).WithName("PlatformCommonProposals");
        ops.MapPost("/catalog/proposals/{id:guid}", async (Guid id, bool approve, OpsChange body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.DecideProposal(c, id, approve, body, ct); return TypedResults.NoContent(); }).WithName("DecideCommonProposal");
        ops.MapGet("/catalog/merge-preview", async (Guid sourceId, Guid targetId, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.MergePreview(c, sourceId, targetId, ct))).WithName("PreviewCommonMerge");
        ops.MapPost("/catalog/merge", async (OpsMerge body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.Merge(c, body, ct); return TypedResults.NoContent(); }).WithName("ConfirmCommonMerge");
        ops.MapGet("/releases", async (int? offset, int? limit, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.Releases(c, offset, limit, ct))).WithName("PlatformReleaseCards");
        ops.MapPost("/releases", async (OpsRelease body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.CreateRelease(c, body, ct); return TypedResults.NoContent(); }).WithName("CreateSignedRelease");
        ops.MapPut("/releases/{id:guid}/file", async (Guid id, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.UploadRelease(c, id, ct); return TypedResults.NoContent(); }).DisableAntiforgery().WithName("VerifyReleaseArtifact");
        ops.MapPost("/releases/{id:guid}/rollout", async (Guid id, OpsRollout body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.Rollout(c, id, body, ct); return TypedResults.NoContent(); }).WithName("ChangeReleaseRollout");
        api.MapPost("/register/heartbeat", async (OpsHeartbeat body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.Heartbeat(c, body, ct); return TypedResults.NoContent(); }).WithName("ReportDeviceHeartbeat");
        api.MapPost("/common-catalog/proposals", async (OpsCommon body, PlatformOperations s, HttpContext c, CancellationToken ct) => { await s.Propose(c, body, ct); return TypedResults.NoContent(); }).WithName("ProposeCommonProduct");
        api.MapGet("/stores/{store:guid}/updates", async (Guid store, string clientPlatform, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.Ok(await s.AvailableReleases(c, store, clientPlatform, ct))).WithName("AssignedClientUpdates");
        api.MapGet("/stores/{store:guid}/updates/{id:guid}/file", async (Guid store, Guid id, string clientPlatform, PlatformOperations s, HttpContext c, CancellationToken ct) => TypedResults.PhysicalFile(await s.DownloadRelease(c, store, id, clientPlatform, ct), "application/octet-stream")).WithName("DownloadAssignedUpdate");
    }
}
