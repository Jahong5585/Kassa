using Npgsql;
namespace Kasa.Api;

internal sealed record PlatformMonitoringOptions(int ScanIntervalSeconds, int OfflineAfterMinutes,
    int StaleAfterMinutes, int PendingCountThreshold, int PendingAgeMinutes)
{
    internal static PlatformMonitoringOptions Read(IConfiguration configuration)
    {
        static int ReadBounded(IConfiguration configuration, string key, int fallback, int minimum, int maximum)
        {
            var value = configuration.GetValue(key, fallback);
            if (value < minimum || value > maximum)
                throw new InvalidOperationException($"{key} must be between {minimum} and {maximum}.");
            return value;
        }

        return new(
            ReadBounded(configuration, "Platform:Monitoring:ScanIntervalSeconds", 60, 5, 3600),
            ReadBounded(configuration, "Platform:Monitoring:OfflineAfterMinutes", 15, 1, 1440),
            ReadBounded(configuration, "Platform:Monitoring:StaleAfterMinutes", 5, 1, 1440),
            ReadBounded(configuration, "Platform:Monitoring:PendingCountThreshold", 10, 1, 1_000_000),
            ReadBounded(configuration, "Platform:Monitoring:PendingAgeMinutes", 5, 1, 1440));
    }
}

internal sealed class PlatformMonitoring(NpgsqlDataSource source, IConfiguration configuration,
    ILogger<PlatformMonitoring> logger) : BackgroundService
{
    internal static async Task Scan(NpgsqlDataSource source, PlatformMonitoringOptions options,
        CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        // One current row per underlying condition. Repeated scans keep the incident identity.
        await db.Run(tx, ct, """
          CREATE TEMP TABLE current_platform_signals ON COMMIT DROP AS
          SELECT c.org_id,c.store_id,c.id AS register_id,c.device_id,'offline'::text AS kind
          FROM platform_register_cards c WHERE c.binding_id IS NOT NULL AND
            coalesce(c.binding_last_seen,'epoch') < statement_timestamp()-($1*interval '1 minute')
          UNION ALL
          SELECT h.org_id,h.store_id,h.register_id,h.device_id,'pending' FROM platform_device_health h
          WHERE h.pending_count>0 AND
            (h.pending_count >= $2 OR h.oldest_pending_at < statement_timestamp()-($3*interval '1 minute'))
          UNION ALL
          SELECT NULL::uuid,NULL::uuid,NULL::uuid,NULL::uuid,'backup'
          WHERE (SELECT NOT succeeded FROM platform_backup_checks WHERE kind='backup' ORDER BY completed_at DESC LIMIT 1)
          """, options.OfflineAfterMinutes, options.PendingCountThreshold, options.PendingAgeMinutes);
        await db.Run(tx, ct, """
          UPDATE platform_incidents i SET resolved_at=statement_timestamp() WHERE resolved_at IS NULL
            AND NOT EXISTS(SELECT 1 FROM current_platform_signals s WHERE
               (s.kind,s.store_id,s.register_id,s.device_id) IS NOT DISTINCT FROM
               (i.kind,i.store_id,i.register_id,i.device_id));
          INSERT INTO platform_incidents(id,org_id,store_id,register_id,device_id,kind)
          SELECT gen_random_uuid(),org_id,store_id,register_id,device_id,kind FROM current_platform_signals
          ON CONFLICT DO NOTHING;
          UPDATE platform_incidents i SET last_signal_at=statement_timestamp()
          FROM current_platform_signals s WHERE i.resolved_at IS NULL AND
               (s.kind,s.store_id,s.register_id,s.device_id) IS NOT DISTINCT FROM
               (i.kind,i.store_id,i.register_id,i.device_id);
          """);
        await tx.CommitAsync(ct);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = PlatformMonitoringOptions.Read(configuration);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Scan(source, options, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Platform monitoring scan failed"); }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(options.ScanIntervalSeconds), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
        }
    }
}
