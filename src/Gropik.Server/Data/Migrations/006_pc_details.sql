CREATE TABLE pc_info(pc_id INTEGER PRIMARY KEY REFERENCES pcs(id), json TEXT NOT NULL, updated_at TEXT NOT NULL);
INSERT INTO settings(key,value,version,updated_at) VALUES
  ('remote_shell_enabled','0',1,'2026-01-01T00:00:00.0000000Z'),
  ('shell_timeout_seconds','30',1,'2026-01-01T00:00:00.0000000Z');
