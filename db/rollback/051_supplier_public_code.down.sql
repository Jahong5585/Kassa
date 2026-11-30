BEGIN;

ALTER TABLE trade_suppliers
    DROP CONSTRAINT IF EXISTS trade_suppliers_code_unique,
    DROP CONSTRAINT IF EXISTS trade_suppliers_code_format,
    DROP COLUMN IF EXISTS code;

DROP SEQUENCE IF EXISTS trade_supplier_public_code_seq;

COMMIT;
