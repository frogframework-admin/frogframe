-- Enables semantic search for the AI assistant (plan Rev. 3, M7). Idempotent. Run as the database OWNER (or a superuser):
--
--   psql -h <host> -U <owner> -d frogframe -f deploy/sql/enable-pgvector.sql
--
-- Needs a PostgreSQL server with the pgvector extension installed (image pgvector/pgvector:pg17, or a managed service that offers it).
-- Migration 054 runs the same statements when pgvector is already available during migration; this script is for turning it on later.
-- Vectors are 1536 numbers (AI:EmbeddingDimensions must be 1536). Without this table the assistant keeps using lexical search.

CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS frogframe_ai_embeddings (
    chunk_id   BIGINT NOT NULL REFERENCES frogframe_ai_chunks(id) ON DELETE CASCADE,
    tenant_id  TEXT NOT NULL,
    model      TEXT NOT NULL,
    embedding  vector(1536) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (chunk_id, model)
);

CREATE INDEX IF NOT EXISTS idx_ai_embeddings_hnsw
    ON frogframe_ai_embeddings USING hnsw (embedding vector_cosine_ops) WITH (m = 16, ef_construction = 64);
CREATE INDEX IF NOT EXISTS idx_ai_embeddings_model ON frogframe_ai_embeddings (model, tenant_id);

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'frogframe_app') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON frogframe_ai_embeddings TO frogframe_app;
    END IF;
END $$;
