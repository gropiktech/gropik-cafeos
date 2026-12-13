CREATE TABLE staff(
  id INTEGER PRIMARY KEY, username TEXT UNIQUE NOT NULL, display_name TEXT NOT NULL,
  role TEXT NOT NULL CHECK(role IN ('owner','staff')), password_hash TEXT NOT NULL,
  active INTEGER NOT NULL DEFAULT 1, created_at TEXT NOT NULL);
CREATE TABLE staff_tokens(
  token_hash TEXT PRIMARY KEY, staff_id INTEGER NOT NULL REFERENCES staff(id), expires_at TEXT NOT NULL);
CREATE TABLE pcs(
  id INTEGER PRIMARY KEY, name TEXT UNIQUE NOT NULL, key_hash TEXT NOT NULL, mac TEXT,
  paired_at TEXT NOT NULL, last_seen TEXT);
CREATE TABLE pairing_codes(
  code TEXT PRIMARY KEY, expires_at TEXT NOT NULL, used INTEGER NOT NULL DEFAULT 0);
CREATE TABLE sessions(
  id INTEGER PRIMARY KEY, pc_id INTEGER NOT NULL REFERENCES pcs(id), mode TEXT NOT NULL,
  started_at TEXT NOT NULL, grace_minutes INTEGER NOT NULL, ended_at TEXT, end_reason TEXT,
  started_by INTEGER REFERENCES staff(id));
CREATE UNIQUE INDEX one_open_session_per_pc ON sessions(pc_id) WHERE ended_at IS NULL;
CREATE TABLE session_ledger(
  id INTEGER PRIMARY KEY, session_id INTEGER NOT NULL REFERENCES sessions(id),
  kind TEXT NOT NULL, minutes INTEGER NOT NULL, at TEXT NOT NULL, note TEXT, staff_id INTEGER);
CREATE TABLE session_pauses(
  id INTEGER PRIMARY KEY, session_id INTEGER NOT NULL REFERENCES sessions(id),
  from_at TEXT NOT NULL, to_at TEXT);
CREATE TABLE settings(
  key TEXT PRIMARY KEY, value TEXT NOT NULL, version INTEGER NOT NULL DEFAULT 1, updated_at TEXT NOT NULL);
CREATE TABLE audit_log(
  id INTEGER PRIMARY KEY, at TEXT NOT NULL, staff_id INTEGER, pc_id INTEGER,
  action TEXT NOT NULL, detail TEXT, prev_hash TEXT, hash TEXT NOT NULL);
INSERT INTO settings(key,value,version,updated_at) VALUES
  ('free_minutes','5',1,'2026-01-01T00:00:00.0000000Z'),
  ('grace_minutes','2',1,'2026-01-01T00:00:00.0000000Z'),
  ('warn_minutes','5',1,'2026-01-01T00:00:00.0000000Z');
