-- Tidy Pro licenses, one per Paddle transaction. Apply with:
--   npx wrangler d1 execute tidy-licenses --remote --file=schema.sql

CREATE TABLE IF NOT EXISTS licenses (
  id TEXT PRIMARY KEY,          -- Paddle transaction ID (txn_...), also the key's "id"
  email TEXT NOT NULL,          -- as Paddle has it, and as it is in the key
  email_lookup TEXT NOT NULL,   -- trimmed and lowercased, for recovery
  key TEXT NOT NULL,
  created_at TEXT NOT NULL,
  emailed_at TEXT,              -- null until the purchase email went out, so a retry sends it
  revoked_at TEXT               -- set by a full refund or a chargeback
);

CREATE INDEX IF NOT EXISTS licenses_email_lookup ON licenses (email_lookup);

-- Recovery requests, so one address can't be used to flood someone's inbox. Each request
-- deletes the ones over an hour old, so this only ever holds the last hour.
CREATE TABLE IF NOT EXISTS recoveries (
  email_lookup TEXT NOT NULL,
  at TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS recoveries_email_lookup ON recoveries (email_lookup, at);
