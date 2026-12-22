-- FrogFrame: generic accounting dimensions (JSONB) on append-only general ledger entries.
-- Backward-compatible: DEFAULT '{}'::jsonb is metadata-only in PostgreSQL 11+ and does not rewrite rows
-- or trigger trg_gl_no_update_delete; existing rows keep their exact SHA-256 entry_hash.
ALTER TABLE frogframe_gl_entries
	ADD COLUMN IF NOT EXISTS dimensions jsonb NOT NULL DEFAULT '{}'::jsonb;

CREATE INDEX IF NOT EXISTS ix_gl_dimensions
	ON frogframe_gl_entries USING gin (dimensions jsonb_path_ops);
