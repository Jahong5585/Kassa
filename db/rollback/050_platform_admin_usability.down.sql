BEGIN;

DROP TRIGGER IF EXISTS product_barcodes_common_catalog ON product_barcodes;
DROP FUNCTION IF EXISTS sync_common_product_barcode();
DROP TRIGGER IF EXISTS products_common_catalog ON products;
DROP FUNCTION IF EXISTS sync_common_product_card();
DROP TABLE IF EXISTS common_product_sources;
DROP TABLE IF EXISTS platform_identity_labels;

ALTER TABLE platform_releases DROP COLUMN IF EXISTS file_size,DROP COLUMN IF EXISTS signature_status;
DROP INDEX IF EXISTS trade_supplier_account_username;
ALTER TABLE trade_supplier_accounts DROP COLUMN IF EXISTS username;
ALTER TABLE trade_suppliers DROP COLUMN IF EXISTS version,DROP COLUMN IF EXISTS phone;
ALTER TABLE stores DROP COLUMN IF EXISTS location_source,DROP COLUMN IF EXISTS address,
  DROP COLUMN IF EXISTS longitude,DROP COLUMN IF EXISTS latitude;

COMMIT;
