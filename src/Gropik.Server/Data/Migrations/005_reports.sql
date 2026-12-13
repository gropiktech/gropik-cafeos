INSERT INTO settings(key,value,version,updated_at) VALUES ('staff_view_reports','0',1,'2026-01-01T00:00:00.0000000Z');
CREATE INDEX IF NOT EXISTS idx_sessions_started ON sessions(started_at);
CREATE INDEX IF NOT EXISTS idx_audit_action ON audit_log(action, at);
