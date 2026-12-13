ALTER TABLE pcs ADD COLUMN last_heartbeat TEXT;
ALTER TABLE pcs ADD COLUMN run_id TEXT;
ALTER TABLE session_pauses ADD COLUMN reason TEXT;
INSERT INTO settings(key,value,version,updated_at) VALUES
  ('outage_auto_resume','1',1,'2026-01-01T00:00:00.0000000Z'),
  ('outage_max_credit_minutes','120',1,'2026-01-01T00:00:00.0000000Z');
