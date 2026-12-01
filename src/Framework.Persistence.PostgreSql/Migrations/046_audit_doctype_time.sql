-- Migration 046: audit trail by DocType and time, for process mining (event logs of many documents in one query).
-- On a very large frogframe_audit, consider creating this index CONCURRENTLY by hand before upgrading.
CREATE INDEX IF NOT EXISTS ix_audit_doctype_at ON frogframe_audit (tenant_id, doctype, at);
