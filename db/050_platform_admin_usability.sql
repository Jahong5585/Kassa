BEGIN;

ALTER TABLE stores
  ADD COLUMN latitude numeric(9,6),
  ADD COLUMN longitude numeric(9,6),
  ADD COLUMN address text,
  ADD COLUMN location_source text,
  ADD CONSTRAINT stores_location_pair CHECK ((latitude IS NULL) = (longitude IS NULL)),
  ADD CONSTRAINT stores_latitude_range CHECK (latitude IS NULL OR latitude BETWEEN -90 AND 90),
  ADD CONSTRAINT stores_longitude_range CHECK (longitude IS NULL OR longitude BETWEEN -180 AND 180),
  ADD CONSTRAINT stores_location_source_check CHECK (location_source IS NULL OR location_source IN ('map','manual','device')),
  ADD CONSTRAINT stores_address_length CHECK (address IS NULL OR length(btrim(address)) BETWEEN 1 AND 300);

ALTER TABLE trade_suppliers
  ADD COLUMN phone text,
  ADD COLUMN version int NOT NULL DEFAULT 1,
  ADD CONSTRAINT trade_suppliers_phone_check CHECK (phone IS NULL OR phone ~ '^\+[1-9][0-9]{7,14}$'),
  ADD CONSTRAINT trade_suppliers_version_check CHECK (version > 0);

ALTER TABLE trade_supplier_accounts
  ADD COLUMN username text,
  ADD CONSTRAINT trade_supplier_accounts_username_check CHECK (
    username IS NULL OR username ~ '^[A-Za-z0-9][A-Za-z0-9._-]{2,63}$');
CREATE UNIQUE INDEX trade_supplier_account_username
  ON trade_supplier_accounts(lower(username)) WHERE username IS NOT NULL;

CREATE TABLE platform_identity_labels (
  issuer text NOT NULL,
  subject text NOT NULL,
  username text,
  display_name text NOT NULL,
  updated_at timestamptz NOT NULL DEFAULT statement_timestamp(),
  PRIMARY KEY(issuer,subject),
  CHECK(length(display_name) BETWEEN 1 AND 200),
  CHECK(username IS NULL OR length(username) BETWEEN 1 AND 100)
);

CREATE TABLE common_product_sources (
  org_id uuid NOT NULL,
  product_id uuid NOT NULL,
  common_product_id uuid NOT NULL REFERENCES common_products,
  PRIMARY KEY(org_id,product_id),
  FOREIGN KEY(org_id,product_id) REFERENCES products(org_id,id) ON DELETE CASCADE
);
CREATE INDEX common_product_sources_card ON common_product_sources(common_product_id);

-- Existing tenant products become shared attribute cards only. Prices, costs,
-- stocks, suppliers and tenant identifiers remain outside the shared catalog.
WITH cards AS (
  SELECT p.org_id,p.id AS product_id,gen_random_uuid() AS common_id,p.name,p.unit,p.requires_expiry
  FROM products p
), inserted AS (
  INSERT INTO common_products(id,name,unit,requires_expiry)
  SELECT common_id,name,unit,requires_expiry FROM cards
  RETURNING id
)
INSERT INTO common_product_sources(org_id,product_id,common_product_id)
SELECT org_id,product_id,common_id FROM cards;

INSERT INTO common_barcodes(code,product_id)
SELECT b.code,s.common_product_id
FROM product_barcodes b
JOIN common_product_sources s ON (s.org_id,s.product_id)=(b.org_id,b.product_id)
ON CONFLICT(code) DO NOTHING;

CREATE FUNCTION sync_common_product_card() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE card_id uuid;
BEGIN
  IF TG_OP='INSERT' THEN
    card_id := gen_random_uuid();
    INSERT INTO common_products(id,name,unit,requires_expiry)
      VALUES(card_id,NEW.name,NEW.unit,NEW.requires_expiry);
    INSERT INTO common_product_sources(org_id,product_id,common_product_id)
      VALUES(NEW.org_id,NEW.id,card_id);
    RETURN NEW;
  ELSIF TG_OP='UPDATE' THEN
    SELECT common_product_id INTO card_id FROM common_product_sources
      WHERE (org_id,product_id)=(NEW.org_id,NEW.id);
    IF card_id IS NOT NULL AND
       (SELECT count(*) FROM common_product_sources WHERE common_product_id=card_id)=1 THEN
      UPDATE common_products SET name=NEW.name,unit=NEW.unit,requires_expiry=NEW.requires_expiry,
        revision=revision+1 WHERE id=card_id AND merged_into IS NULL AND
        (name,unit,requires_expiry) IS DISTINCT FROM (NEW.name,NEW.unit,NEW.requires_expiry);
    END IF;
    RETURN NEW;
  END IF;
  RETURN OLD;
END $$;

CREATE TRIGGER products_common_catalog
AFTER INSERT OR UPDATE OF name,unit,requires_expiry ON products
FOR EACH ROW EXECUTE FUNCTION sync_common_product_card();

CREATE FUNCTION sync_common_product_barcode() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE source_card uuid; existing_card uuid;
BEGIN
  IF TG_OP IN ('DELETE','UPDATE') THEN
    IF NOT EXISTS(SELECT 1 FROM product_barcodes WHERE code=OLD.code) THEN
      DELETE FROM common_barcodes WHERE code=OLD.code;
    END IF;
  END IF;
  IF TG_OP IN ('INSERT','UPDATE') THEN
    SELECT common_product_id INTO source_card FROM common_product_sources
      WHERE (org_id,product_id)=(NEW.org_id,NEW.product_id);
    SELECT product_id INTO existing_card FROM common_barcodes WHERE code=NEW.code;
    IF existing_card IS NULL THEN
      INSERT INTO common_barcodes(code,product_id) VALUES(NEW.code,source_card)
        ON CONFLICT(code) DO NOTHING;
    ELSIF existing_card<>source_card THEN
      UPDATE common_product_sources SET common_product_id=existing_card
        WHERE (org_id,product_id)=(NEW.org_id,NEW.product_id);
      INSERT INTO common_barcodes(code,product_id)
        SELECT b.code,existing_card FROM product_barcodes b
        WHERE (b.org_id,b.product_id)=(NEW.org_id,NEW.product_id)
        ON CONFLICT(code) DO NOTHING;
      IF NOT EXISTS(SELECT 1 FROM common_product_sources WHERE common_product_id=source_card) THEN
        UPDATE common_products SET merged_into=existing_card,revision=revision+1
          WHERE id=source_card AND merged_into IS NULL;
      END IF;
    END IF;
  END IF;
  IF TG_OP='DELETE' THEN
    RETURN OLD;
  END IF;
  RETURN NEW;
END $$;

CREATE TRIGGER product_barcodes_common_catalog
AFTER INSERT OR DELETE OR UPDATE OF code,product_id ON product_barcodes
FOR EACH ROW EXECUTE FUNCTION sync_common_product_barcode();

ALTER TABLE platform_releases
  ADD COLUMN signature_status text NOT NULL DEFAULT 'verified',
  ADD COLUMN file_size bigint,
  ADD CONSTRAINT platform_release_signature_status_check CHECK (signature_status IN ('verified','unsigned_test')),
  ADD CONSTRAINT platform_release_file_size_check CHECK (file_size IS NULL OR file_size BETWEEN 1 AND 524288000);

GRANT SELECT,INSERT,UPDATE ON platform_identity_labels,common_product_sources TO kasa_api;
GRANT SELECT(latitude,longitude,address,location_source),
  UPDATE(latitude,longitude,address,location_source) ON stores TO kasa_api;
GRANT SELECT(phone,version),UPDATE(phone,version) ON trade_suppliers TO kasa_api;
GRANT SELECT(username),UPDATE(username) ON trade_supplier_accounts TO kasa_api;
GRANT SELECT(signature_status,file_size),UPDATE(signature_status,file_size) ON platform_releases TO kasa_api;

COMMIT;
