using System.Text.Json.Serialization;

namespace Kasa.Api;

public sealed record PlatformSystemStatus(string Api, string Database, string Identity,
    string Synchronization, DateTime CheckedAt);

public sealed record PlatformRegisterCard(
    [property: JsonPropertyName("org_id")] Guid OrganizationId,
    [property: JsonPropertyName("store_id")] Guid StoreId,
    Guid Id,
    string Name,
    bool Active,
    [property: JsonPropertyName("binding_id")] Guid? BindingId,
    [property: JsonPropertyName("device_id")] Guid? DeviceId,
    [property: JsonPropertyName("device_name")] string? DeviceName,
    [property: JsonPropertyName("binding_version")] int? BindingVersion,
    [property: JsonPropertyName("binding_last_seen")] DateTime? BindingLastSeen,
    string? Platform,
    [property: JsonPropertyName("client_version")] string? ClientVersion,
    [property: JsonPropertyName("telemetry_at")] DateTime? TelemetryAt,
    [property: JsonPropertyName("pending_count")] int? PendingCount,
    [property: JsonPropertyName("oldest_pending_at")] DateTime? OldestPendingAt,
    [property: JsonPropertyName("error_code")] string? ErrorCode,
    [property: JsonPropertyName("request_id")] string? RequestId,
    [property: JsonPropertyName("update_error")] string? UpdateError,
    [property: JsonPropertyName("shift_id")] Guid? ShiftId,
    [property: JsonPropertyName("opened_at")] DateTime? OpenedAt,
    string Occupancy,
    [property: JsonPropertyName("shift_status")] string ShiftStatus,
    string Freshness);

public sealed record PlatformIncidentCard(
    Guid Id,
    [property: JsonPropertyName("org_id")] Guid? OrganizationId,
    [property: JsonPropertyName("store_id")] Guid? StoreId,
    [property: JsonPropertyName("register_id")] Guid? RegisterId,
    [property: JsonPropertyName("device_id")] Guid? DeviceId,
    string Kind,
    [property: JsonPropertyName("opened_at")] DateTime OpenedAt,
    [property: JsonPropertyName("last_signal_at")] DateTime LastSignalAt,
    [property: JsonPropertyName("resolved_at")] DateTime? ResolvedAt,
    [property: JsonPropertyName("acknowledged_at")] DateTime? AcknowledgedAt,
    string? Name,
    [property: JsonPropertyName("binding_last_seen")] DateTime? BindingLastSeen,
    [property: JsonPropertyName("telemetry_at")] DateTime? TelemetryAt,
    [property: JsonPropertyName("client_version")] string? ClientVersion,
    string? Platform,
    [property: JsonPropertyName("shift_status")] string? ShiftStatus,
    [property: JsonPropertyName("pending_count")] int? PendingCount,
    [property: JsonPropertyName("oldest_pending_at")] DateTime? OldestPendingAt,
    [property: JsonPropertyName("error_code")] string? ErrorCode,
    [property: JsonPropertyName("request_id")] string? RequestId,
    string Freshness);

public sealed record PlatformInstallation(
    [property: JsonPropertyName("store_id")] Guid StoreId,
    Guid Id,
    string Name,
    string? Platform,
    [property: JsonPropertyName("client_version")] string? ClientVersion,
    [property: JsonPropertyName("update_error")] string? UpdateError,
    [property: JsonPropertyName("telemetry_at")] DateTime? TelemetryAt,
    string Freshness);
