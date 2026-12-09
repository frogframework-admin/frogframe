-- Assistant knowledge index (plan Rev. 3, M5): lexical full text first.
-- Embeddings (pgvector) are NOT created here; they ship with M7 only if lexical recall is too low, in a separate migration,
-- so this migration runs on a plain PostgreSQL image.

CREATE TABLE IF NOT EXISTS frogframe_ai_sources (
    id                BIGSERIAL PRIMARY KEY,
    tenant_id         TEXT NOT NULL,
    source_type       TEXT NOT NULL,                       -- 'doctype_doc' (tenant documents)
    source_doctype    TEXT NOT NULL,
    related_doctypes  TEXT[] NOT NULL DEFAULT '{}',
    required_roles    TEXT[] NOT NULL DEFAULT '{}',
    source_name       TEXT NOT NULL,
    title             TEXT NOT NULL,
    url               TEXT NOT NULL,
    doc_version       INT NOT NULL DEFAULT 0,
    source_hash       TEXT NOT NULL,
    owner             TEXT,
    scope_keys        JSONB NOT NULL DEFAULT '{}'::jsonb,
    status            TEXT NOT NULL DEFAULT 'ready',
    last_error        TEXT,
    indexed_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, source_type, source_doctype, source_name)
);

CREATE INDEX IF NOT EXISTS idx_ai_sources_tenant_doctype ON frogframe_ai_sources (tenant_id, source_doctype);

CREATE TABLE IF NOT EXISTS frogframe_ai_chunks (
    id              BIGSERIAL PRIMARY KEY,
    source_id       BIGINT NOT NULL REFERENCES frogframe_ai_sources(id) ON DELETE CASCADE,
    tenant_id       TEXT NOT NULL,
    chunk_index     INT NOT NULL,
    heading         TEXT,
    content         TEXT NOT NULL,
    content_hash    TEXT NOT NULL,
    -- 'simple' keeps Indonesian words intact (no English stemming).
    tsv             TSVECTOR GENERATED ALWAYS AS (
                        setweight(to_tsvector('simple', coalesce(heading, '')), 'A') ||
                        setweight(to_tsvector('simple', content), 'B')
                    ) STORED,
    UNIQUE (source_id, chunk_index)
);

CREATE INDEX IF NOT EXISTS idx_ai_chunks_tsv ON frogframe_ai_chunks USING GIN (tsv);
CREATE INDEX IF NOT EXISTS idx_ai_chunks_tenant ON frogframe_ai_chunks (tenant_id);

CREATE TABLE IF NOT EXISTS frogframe_ai_index_queue (
    tenant_id       TEXT NOT NULL,
    source_doctype  TEXT NOT NULL,
    source_name     TEXT NOT NULL,
    action          TEXT NOT NULL,                         -- 'upsert' | 'delete' | 'rename'
    old_name        TEXT,
    enqueued_at     TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    attempts        INT NOT NULL DEFAULT 0,
    next_attempt_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    last_error      TEXT,
    PRIMARY KEY (tenant_id, source_doctype, source_name)
);

CREATE INDEX IF NOT EXISTS idx_ai_index_queue_due ON frogframe_ai_index_queue (next_attempt_at);
