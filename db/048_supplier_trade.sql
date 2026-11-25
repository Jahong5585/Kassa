BEGIN;

CREATE TABLE trade_suppliers (
    id uuid PRIMARY KEY,
    name text NOT NULL,
    active boolean NOT NULL DEFAULT true,
    created_by_issuer text NOT NULL,
    created_by_subject text NOT NULL,
    creation_reason text NOT NULL CHECK (length(btrim(creation_reason)) BETWEEN 1 AND 500),
    created_at timestamptz NOT NULL DEFAULT statement_timestamp()
);
CREATE TABLE trade_supplier_accounts (
    issuer text NOT NULL,
    subject text NOT NULL,
    supplier_id uuid NOT NULL REFERENCES trade_suppliers,
    active boolean NOT NULL DEFAULT true,
    PRIMARY KEY (issuer, subject)
);
CREATE TABLE trade_items (
    supplier_id uuid NOT NULL REFERENCES trade_suppliers,
    id uuid NOT NULL,
    name text NOT NULL,
    unit text NOT NULL CHECK (unit IN ('piece','kg')),
    barcode text NOT NULL DEFAULT '',
    unit_price numeric(16,2) NOT NULL CHECK (unit_price > 0),
    requires_expiry boolean NOT NULL,
    active boolean NOT NULL,
    version integer NOT NULL CHECK (version > 0),
    PRIMARY KEY (supplier_id,id)
);
CREATE UNIQUE INDEX trade_items_barcode ON trade_items(supplier_id,barcode) WHERE barcode <> '';

CREATE TABLE trade_links (
    id uuid PRIMARY KEY,
    supplier_id uuid NOT NULL REFERENCES trade_suppliers,
    buyer_org uuid NOT NULL,
    buyer_store uuid NOT NULL,
    supplier_code text,
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','approved','revoked')),
    share_stock boolean NOT NULL DEFAULT false,
    version integer NOT NULL DEFAULT 1 CHECK (version > 0),
    changed_at timestamptz NOT NULL DEFAULT statement_timestamp(),
    UNIQUE (supplier_id,buyer_org,buyer_store),
    FOREIGN KEY (buyer_org,buyer_store) REFERENCES stores,
    FOREIGN KEY (buyer_org,buyer_store,supplier_code) REFERENCES suppliers,
    CHECK (status <> 'approved' OR supplier_code IS NOT NULL),
    CHECK (NOT share_stock OR status='approved')
);
CREATE INDEX trade_links_store ON trade_links(buyer_org,buyer_store);
CREATE UNIQUE INDEX trade_links_ledger ON trade_links(buyer_org,buyer_store,supplier_code)
    WHERE supplier_code IS NOT NULL AND status <> 'revoked';

CREATE TABLE trade_orders (
    id uuid PRIMARY KEY,
    link_id uuid NOT NULL REFERENCES trade_links,
    status text NOT NULL DEFAULT 'ordered' CHECK (status IN ('ordered','offered','correction','received')),
    version integer NOT NULL DEFAULT 1 CHECK (version > 0),
    selection jsonb NOT NULL,
    items jsonb NOT NULL,
    payment text CHECK (payment IN ('debt','paid')),
    offered_by text,
    offered_at timestamptz,
    review_note text,
    created_at timestamptz NOT NULL DEFAULT statement_timestamp(),
    received_at timestamptz,
    received_by uuid,
    CHECK ((status='received') = (received_at IS NOT NULL AND received_by IS NOT NULL)),
    CHECK (status NOT IN ('offered','received') OR (payment IS NOT NULL AND offered_by IS NOT NULL AND offered_at IS NOT NULL))
);
CREATE INDEX trade_orders_link ON trade_orders(link_id,created_at DESC,id);
CREATE TABLE trade_item_mapping (
    buyer_org uuid NOT NULL,
    buyer_store uuid NOT NULL,
    supplier_id uuid NOT NULL,
    item_id uuid NOT NULL,
    product_id uuid NOT NULL,
    PRIMARY KEY(buyer_org,buyer_store,supplier_id,item_id),
    FOREIGN KEY (supplier_id,item_id) REFERENCES trade_items,
    FOREIGN KEY (buyer_org,buyer_store,product_id) REFERENCES store_prices
);
GRANT SELECT, INSERT ON trade_suppliers, trade_supplier_accounts TO kasa_api;
GRANT SELECT, INSERT, UPDATE ON trade_items, trade_links, trade_orders TO kasa_api;
GRANT SELECT, INSERT ON trade_item_mapping TO kasa_api;

COMMIT;
