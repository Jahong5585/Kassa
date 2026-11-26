-- Read-only preflight for migration 049. A non-empty result blocks migration.
-- Resolve each conflict with the store owner; never select or revoke a device automatically.
SELECT org_id, store_id, register_id, count(*) AS active_bindings,
       array_agg(id ORDER BY created_at, id) AS binding_ids,
       array_agg(device_id ORDER BY created_at, id) AS device_ids
FROM register_device_bindings
WHERE revoked_at IS NULL
GROUP BY org_id, store_id, register_id
HAVING count(*) > 1
ORDER BY org_id, store_id, register_id;
