-- The log store's one table: npx wrangler d1 execute rdr2coop-logs --remote --file schema.sql
CREATE TABLE IF NOT EXISTS logs (
  key TEXT PRIMARY KEY,      -- logs/<day>/<version>/<name>-<install>-<time>.<kind>.log (src/logic.js)
  uploaded TEXT NOT NULL,    -- ISO time; the daily cron deletes rows older than KEEP_DAYS
  size INTEGER NOT NULL,
  name TEXT, version TEXT, build TEXT, why TEXT, derived TEXT,
  body TEXT NOT NULL,        -- the scrubbed log (at most MAX_BYTES)
  install TEXT, kind TEXT    -- one row is kept per install and kind: the newest
);
CREATE INDEX IF NOT EXISTS logs_uploaded ON logs (uploaded);
CREATE INDEX IF NOT EXISTS logs_install ON logs (install, kind);
