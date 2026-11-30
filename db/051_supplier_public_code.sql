BEGIN;

CREATE SEQUENCE trade_supplier_public_code_seq
    AS integer
    MINVALUE 1
    MAXVALUE 99999
    NO CYCLE;

ALTER TABLE trade_suppliers
    ADD COLUMN code text;

WITH numbered AS (
    SELECT id, row_number() OVER (ORDER BY created_at, id) AS number
    FROM trade_suppliers
)
UPDATE trade_suppliers supplier
SET code = lpad(numbered.number::text, 5, '0')
FROM numbered
WHERE numbered.id = supplier.id;

DO $$
DECLARE
    last_code integer := coalesce((SELECT max(code::integer) FROM trade_suppliers), 0);
BEGIN
    IF last_code > 99999 THEN
        RAISE EXCEPTION 'Five digit supplier code space is exhausted';
    ELSIF last_code = 0 THEN
        PERFORM setval('trade_supplier_public_code_seq', 1, false);
    ELSE
        PERFORM setval('trade_supplier_public_code_seq', last_code, true);
    END IF;
END $$;

ALTER TABLE trade_suppliers
    ALTER COLUMN code SET DEFAULT lpad(nextval('trade_supplier_public_code_seq')::text, 5, '0'),
    ALTER COLUMN code SET NOT NULL,
    ADD CONSTRAINT trade_suppliers_code_format CHECK (code ~ '^[0-9]{5}$'),
    ADD CONSTRAINT trade_suppliers_code_unique UNIQUE (code);

GRANT USAGE, SELECT ON SEQUENCE trade_supplier_public_code_seq TO kasa_api;
GRANT SELECT(code), INSERT(code) ON trade_suppliers TO kasa_api;

COMMIT;
