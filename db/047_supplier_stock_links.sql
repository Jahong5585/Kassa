BEGIN;

CREATE TABLE supplier_stock_link_codes (
    org_id uuid NOT NULL,
    store_id uuid NOT NULL,
    digest bytea NOT NULL UNIQUE CHECK (octet_length(digest) = 32),
    expires_at timestamptz NOT NULL,
    PRIMARY KEY (org_id, store_id),
    FOREIGN KEY (org_id, store_id) REFERENCES stores
);

CREATE TABLE supplier_stock_links (
    id uuid PRIMARY KEY,
    buyer_org_id uuid NOT NULL,
    buyer_store_id uuid NOT NULL,
    supplier_code text NOT NULL,
    provider_org_id uuid NOT NULL,
    provider_store_id uuid NOT NULL,
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'approved', 'revoked')),
    shares_stock boolean NOT NULL DEFAULT false,
    version integer NOT NULL DEFAULT 1 CHECK (version > 0),
    updated_at timestamptz NOT NULL DEFAULT statement_timestamp(),
    CHECK (NOT shares_stock OR status = 'approved'),
    CHECK ((buyer_org_id, buyer_store_id) <> (provider_org_id, provider_store_id)),
    UNIQUE (buyer_org_id, buyer_store_id, supplier_code),
    FOREIGN KEY (buyer_org_id, buyer_store_id, supplier_code) REFERENCES suppliers,
    FOREIGN KEY (provider_org_id, provider_store_id) REFERENCES stores
);
CREATE INDEX supplier_stock_links_by_provider ON supplier_stock_links(provider_org_id, provider_store_id, updated_at DESC, id);

GRANT SELECT, INSERT, UPDATE ON supplier_stock_link_codes, supplier_stock_links TO kasa_api;
COMMIT;
