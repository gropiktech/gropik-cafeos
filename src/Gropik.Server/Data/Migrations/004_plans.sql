CREATE TABLE plans(
  id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE,
  kind TEXT NOT NULL CHECK(kind IN ('timed','open')),
  minutes INTEGER, price_minor INTEGER NOT NULL DEFAULT 0,
  rate_per_hour_minor INTEGER NOT NULL DEFAULT 0, min_minutes INTEGER NOT NULL DEFAULT 0,
  free_minutes INTEGER, grace_minutes INTEGER,
  active INTEGER NOT NULL DEFAULT 1, sort_order INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);
ALTER TABLE sessions ADD COLUMN plan_id INTEGER;
ALTER TABLE sessions ADD COLUMN plan_name TEXT;
ALTER TABLE sessions ADD COLUMN rate_per_hour_minor INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN min_minutes INTEGER NOT NULL DEFAULT 0;
ALTER TABLE sessions ADD COLUMN final_amount_minor INTEGER;
ALTER TABLE session_ledger ADD COLUMN amount_minor INTEGER NOT NULL DEFAULT 0;
INSERT INTO settings(key,value,version,updated_at) VALUES ('currency_symbol','₹',1,'2026-01-01T00:00:00.0000000Z');
-- Starting examples only. Edit, disable or add your own on the Plans page.
INSERT INTO plans(name,kind,minutes,price_minor,sort_order,created_at) VALUES
  ('1 Hour','timed',60,1000,10,'2026-01-01T00:00:00.0000000Z'),
  ('Open timer','open',NULL,0,90,'2026-01-01T00:00:00.0000000Z');
