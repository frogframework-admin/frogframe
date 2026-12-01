-- Soft delete support (Recycle Bin / Trash) for frogframe_documents
ALTER TABLE frogframe_documents
    ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS deleted_by TEXT NULL;

CREATE INDEX IF NOT EXISTS ix_documents_deleted
    ON frogframe_documents (tenant_id, deleted_at DESC)
    WHERE deleted_at IS NOT NULL;
