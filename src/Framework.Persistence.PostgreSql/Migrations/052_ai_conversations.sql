-- AI assistant chats (plan Rev. 3, M4). Owned by (tenant_id, user_id); every query filters on both.
CREATE TABLE IF NOT EXISTS frogframe_ai_conversations (
    id              text PRIMARY KEY,
    tenant_id       text NOT NULL,
    user_id         text NOT NULL,
    title           text NOT NULL,
    summary         text,
    summary_up_to   int NOT NULL DEFAULT 0,
    turn_count      int NOT NULL DEFAULT 0,
    created_at      timestamptz NOT NULL DEFAULT now(),
    updated_at      timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS idx_ai_conv_tenant_user_updated
    ON frogframe_ai_conversations (tenant_id, user_id, updated_at DESC);

CREATE TABLE IF NOT EXISTS frogframe_ai_messages (
    id              bigserial PRIMARY KEY,
    conversation_id text NOT NULL REFERENCES frogframe_ai_conversations(id) ON DELETE CASCADE,
    tenant_id       text NOT NULL,
    seq             int NOT NULL,
    role            text NOT NULL,
    content         text NOT NULL,
    page_url        text,
    proposals_json  text,
    feedback        smallint,
    prompt_tokens   int,
    output_tokens   int,
    latency_ms      int,
    created_at      timestamptz NOT NULL DEFAULT now(),
    UNIQUE (conversation_id, seq)
);

CREATE INDEX IF NOT EXISTS idx_ai_msg_conv_seq ON frogframe_ai_messages (conversation_id, seq);
