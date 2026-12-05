-- Migration 048: Optional expiration and temporary elevated write access on document shares
ALTER TABLE frogframe_doc_shares
    ADD COLUMN IF NOT EXISTS expires_at TIMESTAMPTZ NULL,
    ADD COLUMN IF NOT EXISTS elevated_write BOOLEAN NOT NULL DEFAULT FALSE;

CREATE INDEX IF NOT EXISTS ix_frogframe_doc_shares_expires
    ON frogframe_doc_shares (expires_at)
    WHERE expires_at IS NOT NULL;
