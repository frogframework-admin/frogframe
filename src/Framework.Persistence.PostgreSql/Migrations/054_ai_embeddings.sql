-- Semantic search for the assistant (plan Rev. 3, M7). Optional: on a server without pgvector this migration only logs a notice
-- and the assistant stays lexical-only. To turn it on later run deploy/sql/enable-pgvector.sql as the database owner.

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'vector') THEN
        BEGIN
            CREATE EXTENSION IF NOT EXISTS vector;
        EXCEPTION WHEN insufficient_privilege THEN
            RAISE NOTICE 'pgvector is installed but this role may not create the extension; run deploy/sql/enable-pgvector.sql as a superuser.';
        END;
    ELSE
        RAISE NOTICE 'pgvector is not installed on this server; the assistant uses lexical search only (deploy/sql/enable-pgvector.sql enables vectors later).';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'vector') THEN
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
    END IF;
END $$;
