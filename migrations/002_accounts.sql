CREATE TABLE IF NOT EXISTS accounts (
    id uuid PRIMARY KEY,
    username text NOT NULL UNIQUE,
    password_hash text NOT NULL,
    is_admin boolean NOT NULL DEFAULT false
);
CREATE TABLE IF NOT EXISTS sessions (
    token_hash text PRIMARY KEY,
    account_id uuid NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    expires_at timestamptz NOT NULL
);
CREATE INDEX IF NOT EXISTS session_expiry ON sessions(expires_at);
ALTER TABLE orders ADD COLUMN IF NOT EXISTS account_id uuid REFERENCES accounts(id);
CREATE INDEX IF NOT EXISTS orders_by_account ON orders(account_id,created_at DESC);
ALTER TABLE menu_items ADD COLUMN IF NOT EXISTS available boolean NOT NULL DEFAULT true;
CREATE SEQUENCE IF NOT EXISTS menu_ids START 6;
SELECT setval('menu_ids', greatest((SELECT max(id) FROM menu_items), (SELECT last_value FROM menu_ids)), true);
