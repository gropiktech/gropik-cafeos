ALTER TABLE staff ADD COLUMN pin_hash TEXT;
CREATE TABLE maintenance_sessions(
  id INTEGER PRIMARY KEY, pc_id INTEGER NOT NULL REFERENCES pcs(id), staff_id INTEGER NOT NULL REFERENCES staff(id),
  reason TEXT NOT NULL, via TEXT NOT NULL, started_at TEXT NOT NULL, ends_at TEXT NOT NULL,
  ended_at TEXT, end_reason TEXT);
CREATE UNIQUE INDEX one_open_maintenance_per_pc ON maintenance_sessions(pc_id) WHERE ended_at IS NULL;
INSERT INTO settings(key,value,version,updated_at) VALUES
  ('maintenance_minutes','30',1,'2026-01-01T00:00:00.0000000Z'),
  ('pin_min_length','8',1,'2026-01-01T00:00:00.0000000Z');
