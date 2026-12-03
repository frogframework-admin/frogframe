# FrogFrame Assistant: Next-Generation Conversational Architecture (Streaming, `pgvector` Hybrid RAG, and MCP)

## 1. Executive Summary

This document defines the technical design and step-by-step implementation plan to evolve **FrogFrame Assistant** from a stateless, in-memory keyword-backed, read-only helper into a production-grade, enterprise ERP conversational platform featuring:

1. **Streaming Responses, Persistent Conversations, and Auto-Compaction** — eliminates blank wait times, preserves chat history across page navigation/reloads, and removes the hard 12-turn wall via automatic history summarization.
2. **Hybrid RAG using PostgreSQL `pgvector` + Full-Text Search (`tsvector`)** — upgrades `AiKnowledgeIndex` with semantic + lexical retrieval directly inside the existing PostgreSQL database, preserving strict multi-tenant and RBAC boundaries in SQL.
3. **Bidirectional Model Context Protocol (MCP)**:
   - **MCP Server**: Exposes FrogFrame's permission-enforced ERP tools to external AI clients (VS Code, Cursor, Claude Desktop, internal agents) using FrogFrame API Keys.
   - **MCP Client**: Connects FrogFrame Assistant to external tenant-configured tools (SharePoint, Google Drive, Jira, GitHub, internal microservices) with SSRF protection, role allowlists, and Human-in-the-Loop (HITL) approval.
4. **Actionable Drafts (Safe Human-in-the-Loop Writes)** — allows the assistant to prepare validated document drafts (e.g., Leave Application, Expense Claim, Case, IT Incident) that the user reviews and confirms before anything is persisted.
5. **AI Observability & Evaluation** — instruments latency, token consumption, tool errors, RAG hit quality, and user feedback through the existing OpenTelemetry + Prometheus + Grafana stack.

---

## 2. Current Architecture Baseline

The existing implementation resides in `src/Framework.Web/AI/` and `src/Framework.Web/Components/`:

| Component | Current File | Current Behavior & Limitation |
|---|---|---|
| Configuration | `src/Framework.Web/AI/AiOptions.cs` | Single chat deployment (`AI:Deployment`), `MaxConversationTurns = 12`, no embedding or MCP settings. |
| Client Provider | `src/Framework.Web/AI/AiChatClientProvider.cs` | Provides `IChatClient` (`Microsoft.Extensions.AI`) with Gemini thought-signature handling. No `IEmbeddingGenerator`. |
| Orchestrator | `src/Framework.Web/AI/AiAssistantService.cs` | Uses `Microsoft.Agents.AI` (`client.AsAIAgent`), non-streaming `AskAsync`, history passed from browser memory on every turn. |
| Tools | `src/Framework.Web/AI/AiAssistantTools.cs` | Read-only tools (`inspect_document`, `search_knowledge`, `explain_error`, navigation/diagnostics) enforcing `PermissionService` and tenant isolation. |
| Knowledge Index | `src/Framework.Web/AI/AiKnowledgeIndex.cs` | In-memory keyword/synonym search over bundled Markdown guides, XML doc rules, and `AiErrorCatalog`. Does not index tenant SOPs, `ITKnowledgeArticle`, or uploaded PDF/DOCX attachments. |
| Drawer UI | `src/Framework.Web/Components/AiAssistantDrawer.razor` | Holds `messages` and `conversation` in component RAM (lost on refresh), waits for full response, displays `Read-only · N turns left`. |
| Database | `src/Framework.Persistence.PostgreSql/Migrations/` | Latest migration is `047_soft_delete.sql`. Standard PostgreSQL without `pgvector`. |

---

## 3. Target Architecture

```mermaid
flowchart TD
    UI["AiAssistantDrawer (Blazor Streaming UI)"] --> SVC["AiAssistantService"]
    EXT["External MCP Clients (IDE / Agents)"] -->|"Streamable HTTP + ApiKey"| MCPSRV["FrogFrame MCP Server (/mcp)"]
    MCPSRV --> TOOLS["AiAssistantTools (RBAC + Tenant Enforced)"]

    SVC --> CONV["IAiConversationStore (PostgreSQL 048)"]
    SVC --> COMP["Conversation Compactor"]
    SVC --> TOOLS
    SVC --> MCPCLI["Tenant MCP Client Manager (050)"]
    SVC --> LLM["IChatClient (Streaming + Tool Calling)"]

    TOOLS --> RAG["HybridRagRetriever (pgvector + tsvector RRF)"]
    TOOLS --> DOCS["DocumentService + PermissionService"]
    TOOLS --> DRAFT["Draft Proposal Builder (HITL)"]

    RAG --> PG[("PostgreSQL + pgvector (049)")]
    INGEST["AiKnowledgeIndexJob (Background Worker)"] -->|"Chunk + Embed"| EMB["IEmbeddingGenerator"]
    EMB --> PG

    MCPCLI -->|"SSRF-Checked + Allowlisted"| EXT_MCP["External MCP Servers"]
    SVC --> OTEL["OpenTelemetry -> Prometheus / Grafana"]
```

---

## 4. Non-Negotiable Security & Multi-Tenancy Rules

Every phase must uphold FrogFrame's security invariants:

1. **Tenant Isolation at the Data Layer**: Every conversation row, vector chunk, and MCP server configuration MUST carry `tenant_id` and filter by `user.TenantId` in SQL (`WHERE tenant_id = @tenantId`).
2. **RBAC, `RowScope`, and `RestrictAdmin` Enforcement**:
   - All document inspection, search, and draft proposals MUST flow through `DocumentService` and `IPermissionService`.
   - DocTypes with `document.restrictAdmin = true` (such as `Payslip`) MUST remain inaccessible to `Administrator`/`System Manager` unless the user holds an explicit permitted role.
   - Fields with `permLevel > 0` (confidential salary/bank fields) MUST NEVER be indexed into shared vector chunks.
3. **Prompt Injection Defense**:
   - Retrieved RAG chunks, document payloads, and external MCP tool outputs MUST be wrapped as untrusted data blocks, never merged into system instructions.
4. **No Silent Writes**:
   - External MCP write tools and internal ERP document creation MUST require an explicit user confirmation action in the UI (never auto-executed by the model).
5. **SSRF & Secret Protection**:
   - External MCP server URLs MUST pass the same SSRF validator used by webhooks (blocking loopback, link-local, RFC1918 private ranges unless explicitly allowlisted).
   - MCP bearer tokens / headers MUST be encrypted at rest using `SecretProtector`.

---

## 5. Phase 1: Streaming, Conversation Persistence & Auto-Compaction

### Goal
Deliver immediate UX improvements: token-by-token streaming, persistent multi-chat history per user, and automatic history compaction so long troubleshooting sessions never hit a hard turn wall.

### Step 1.1 — Database Migration (`048_ai_conversations.sql`)
Create `src/Framework.Persistence.PostgreSql/Migrations/048_ai_conversations.sql`:

```sql
CREATE TABLE IF NOT EXISTS frogframe_ai_conversations (
    id              TEXT PRIMARY KEY,
    tenant_id       TEXT NOT NULL,
    user_id         TEXT NOT NULL,
    title           TEXT NOT NULL,
    summary         TEXT,
    summary_up_to   INT NOT NULL DEFAULT 0,
    turn_count      INT NOT NULL DEFAULT 0,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_ai_conv_tenant_user_updated
    ON frogframe_ai_conversations (tenant_id, user_id, updated_at DESC);

CREATE TABLE IF NOT EXISTS frogframe_ai_messages (
    id              BIGSERIAL PRIMARY KEY,
    conversation_id TEXT NOT NULL REFERENCES frogframe_ai_conversations(id) ON DELETE CASCADE,
    tenant_id       TEXT NOT NULL,
    seq             INT NOT NULL,
    role            TEXT NOT NULL, -- 'user' | 'assistant' | 'tool_summary'
    content         TEXT NOT NULL,
    page_url        TEXT,
    citations_json  JSONB,
    feedback        SMALLINT,      -- -1 = down, 1 = up, NULL = none
    prompt_tokens   INT,
    output_tokens   INT,
    latency_ms      INT,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (conversation_id, seq)
);

CREATE INDEX IF NOT EXISTS idx_ai_msg_conv_seq
    ON frogframe_ai_messages (conversation_id, seq);
```

### Step 1.2 — Store Abstraction & Implementations
Create `src/Framework.Core/AI/AiConversationStore.cs` (or under `src/Framework.Web/AI/` if AI remains web-scoped):
- Define records: `AiConversation`, `AiStoredMessage`, `AiCitation(string Title, string Url, string SourceType)`.
- Define `IAiConversationStore`:
  - `CreateAsync(tenantId, userId, title, ct)`
  - `ListByUserAsync(tenantId, userId, take = 20, ct)`
  - `GetWithMessagesAsync(tenantId, userId, conversationId, ct)` (strictly enforces `tenant_id` + `user_id` ownership!)
  - `AppendMessageAsync(tenantId, userId, conversationId, message, ct)`
  - `UpdateSummaryAsync(tenantId, userId, conversationId, summary, summaryUpToSeq, ct)`
  - `SetFeedbackAsync(tenantId, userId, messageId, feedback, ct)`
  - `DeleteAsync(tenantId, userId, conversationId, ct)`
- Implement `InMemoryAiConversationStore` (for unit tests) and `PostgresAiConversationStore` (registered in `Hosting.cs` / `PostgreSqlServiceExtensions`).

### Step 1.3 — Streaming & Compaction in `AiAssistantService`
Update `src/Framework.Web/AI/AiAssistantService.cs`:
1. Add `AskStreamingAsync(...)` returning `IAsyncEnumerable<AiStreamChunk>`:
   - `AiStreamChunk` discriminated union / record:
     - `ToolStarted(string ToolName, string Label)` (lets the UI show *"Checking LeaveApplication..."*)
     - `TextDelta(string Text)`
     - `Completed(string ConversationId, long MessageId, IReadOnlyList<AiCitation> Citations, int TurnsUsed)`
2. Replace `agent.RunAsync(...)` with streaming (`agent.RunStreamingAsync(...)` or `IChatClient.GetStreamingResponseAsync(...)` with `FunctionInvokingChatClient`).
3. **Auto-Compaction Logic**:
   - Add `AiOptions.CompactAfterMessages` (default `16`) and `AiOptions.KeepRecentMessages` (default `6`).
   - When `messages.Count > CompactAfterMessages`:
     - Summarize messages `[summary_up_to .. count - KeepRecentMessages]` using a lightweight prompt (`"Summarize the user's goal, key document IDs, findings, and open questions in <= 250 words."`).
     - Store `summary` and `summary_up_to` in `frogframe_ai_conversations`.
     - Send `[System Instructions, Conversation Summary (if any), Recent Messages, New User Message]` to the model.
   - Keep `MaxConversationTurns` as a soft safety cap (e.g., raise default to `50` or per-hour rate limit via `AiRequestRateLimiter`).

### Step 1.4 — Drawer UI Updates (`AiAssistantDrawer.razor`)
1. Add a compact **Recent Chats** dropdown/popover in the drawer header (`New Chat`, list of recent chats, delete chat).
2. Render streaming tokens incrementally using `await InvokeAsync(StateHasChanged)` throttled every ~50 ms to avoid Blazor SignalR flooding.
3. Show subtle live tool-activity pills while tools execute (e.g., `Searching knowledge base...`, `Inspecting PSL-2026-000005...`).
4. Add a **Cancel** button during streaming (cancels `CancellationTokenSource`).
5. Add **Thumbs Up / Thumbs Down** buttons on assistant messages calling `SetFeedbackAsync`.

### Step 1.5 — Phase 1 Verification
- Unit tests in `tests/Framework.Tests/AiConversationTests.cs`:
  - User A cannot read, append to, or delete User B's conversation (same tenant or different tenant).
  - Auto-compaction triggers when message count exceeds threshold and preserves recent messages + summary.
  - Streaming yields deltas in order and persists the final message to `IAiConversationStore`.

---

## 6. Phase 2: Hybrid RAG with PostgreSQL `pgvector`

### Goal
Enable semantic + lexical search over FrogFrame guides, `ITKnowledgeArticle`, `Announcement`, DocType/workflow rules, and uploaded SOP documents (PDF/DOCX/TXT) with strict tenant & role filtering inside PostgreSQL.

### Step 2.1 — Enable `pgvector` in PostgreSQL & Docker
1. Update `docker-compose.yml`:
   - Change `postgres` image from `postgres:17` (or current tag) to `pgvector/pgvector:pg17` (binary-compatible drop-in replacement for official PostgreSQL 17 with `pgvector` preinstalled).
2. Add migration `src/Framework.Persistence.PostgreSql/Migrations/049_ai_knowledge_vectors.sql`:

```sql
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS frogframe_ai_chunks (
    id              BIGSERIAL PRIMARY KEY,
    tenant_id       TEXT NOT NULL,          -- '*' for global bundled docs, or specific tenant_id
    source_type     TEXT NOT NULL,          -- 'guide' | 'rule' | 'doctype_doc' | 'attachment'
    source_doctype  TEXT,                   -- e.g. 'ITKnowledgeArticle', 'Announcement', NULL for guides
    source_name     TEXT NOT NULL,          -- file path or document Name
    chunk_index     INT NOT NULL,
    title           TEXT NOT NULL,
    url             TEXT NOT NULL,          -- deep link, e.g. '/app/ITKnowledgeArticle/KB-0001'
    content         TEXT NOT NULL,
    content_hash    TEXT NOT NULL,          -- SHA-256 to skip unchanged chunks on re-index
    required_roles  TEXT[] NOT NULL DEFAULT '{}', -- empty = all authenticated users in tenant
    metadata_json   JSONB NOT NULL DEFAULT '{}'::jsonb,
    tsv             TSVECTOR GENERATED ALWAYS AS (
                        setweight(to_tsvector('simple', coalesce(title, '')), 'A') ||
                        setweight(to_tsvector('simple', coalesce(content, '')), 'B')
                    ) STORED,
    embedding       vector(1536),           -- matches text-embedding-3-small / gemini-embedding-001 (output_dim=1536)
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, source_type, source_name, chunk_index)
);

CREATE INDEX IF NOT EXISTS idx_ai_chunks_tenant_source
    ON frogframe_ai_chunks (tenant_id, source_type, source_doctype);

CREATE INDEX IF NOT EXISTS idx_ai_chunks_tsv
    ON frogframe_ai_chunks USING GIN (tsv);

CREATE INDEX IF NOT EXISTS idx_ai_chunks_embedding_hnsw
    ON frogframe_ai_chunks USING hnsw (embedding vector_cosine_ops)
    WITH (m = 16, ef_construction = 64);
```

> **Note on `frogframe_app` DB role**: Ensure migration grants `SELECT, INSERT, UPDATE, DELETE` on `frogframe_ai_chunks` (and sequence usage) to `frogframe_app`, and `SELECT` to `frogframe_ro` if reporting is needed.

### Step 2.2 — Embedding Configuration & Client
1. Extend `src/Framework.Web/AI/AiOptions.cs`:
   - `EmbeddingDeployment` (e.g., `text-embedding-3-small` or `gemini-embedding-001`)
   - `EmbeddingDimensions` (default `1536`)
   - `RagEnabled` (default `true` when `EmbeddingDeployment` is configured)
   - `RagTopK` (default `6`)
   - `RagChunkSizeChars` (default `1400`, overlap `200`)
2. Add env vars in `.env.example` and `docker-compose.yml`:
   - `FROGFRAME_AI_EMBEDDING_DEPLOYMENT=`
   - `FROGFRAME_AI_EMBEDDING_DIMENSIONS=1536`
3. Extend `IAiChatClientProvider` (or add `IAiEmbeddingProvider`) in `src/Framework.Web/AI/AiChatClientProvider.cs`:
   - Expose `IEmbeddingGenerator<string, Embedding<float>>? GetEmbeddingGenerator()`.
   - When `EmbeddingDeployment` is blank, gracefully fall back to `tsvector`-only lexical search + existing `AiKnowledgeIndex`.

### Step 2.3 — Document Chunker & Text Extraction
Create `src/Framework.Web/AI/AiDocumentChunker.cs`:
1. **Markdown-aware chunker** for `docs/`, `rules/*.md`, and rich-text fields:
   - Splits on `##` / `###` headings first, preserving the heading breadcrumb (`# Payroll > ## PPh 21 TER`) at the top of each chunk.
   - Sub-splits long sections on paragraph boundaries up to `RagChunkSizeChars` with `200`-char overlap.
2. **Attachment text extractor**:
   - Reuse the XML/text extraction logic from `src/Framework.Core/Files/FilePreview.cs` for `.docx`, `.txt`, `.csv`, `.md` (and add PDF text extraction if indexing PDF SOPs).
   - Enforce a strict per-file text budget (e.g., max 200 KB extracted text per attachment) and skip binary/image files.

### Step 2.4 — Indexing Pipeline & Background Worker
Create `src/Framework.Web/AI/AiKnowledgeIndexer.cs` and scheduled job `AiKnowledgeIndexJob`:
1. **Global Knowledge Sync** (on startup or manual trigger by System Manager):
   - Indexes `docs/**/*.md` and compiled `KnowledgeBase/rules/*.md` with `tenant_id = '*'`.
   - Computes SHA-256 `content_hash` per chunk; skips embedding API calls for unchanged chunks.
2. **Tenant Document Sync** (event-driven via outbox/hook + hourly reconciliation job):
   - Allowlisted indexable DocTypes (configurable, default):
     - `ITKnowledgeArticle` (only published/active articles; `required_roles` derived from DocType read permissions).
     - `Announcement` (active announcements).
     - `Case` / `ITIncident` (optional, title + resolution summary only; **never** internal PermLevel > 0 fields).
   - **Never index** sensitive DocTypes (`Payslip`, `SalaryAssignment`, `Employee` bank/salary fields, `UserAccount`).
   - On document delete / soft-delete (Trash) / cancel: immediately delete corresponding chunks from `frogframe_ai_chunks`.
3. **Batch Embedding**:
   - Send up to 32 chunks per embedding API request with retry/backoff and rate-limit awareness.

### Step 2.5 — Hybrid Search Query (BM25 + Vector via RRF)
Create `src/Framework.Web/AI/HybridRagRetriever.cs`:

1. Expand user query with existing Indonesian-to-English ERP synonym helper from `AiKnowledgeIndex`.
2. Generate query embedding `float[] qVec` via `IEmbeddingGenerator` (if enabled).
3. Execute a single PostgreSQL Reciprocal Rank Fusion (RRF, `k = 60`) query:

```sql
WITH lexical AS (
    SELECT id,
           ROW_NUMBER() OVER (ORDER BY ts_rank_cd(tsv, plainto_tsquery('simple', @query)) DESC) AS r_lex
    FROM frogframe_ai_chunks
    WHERE (tenant_id = '*' OR tenant_id = @tenantId)
      AND (cardinality(required_roles) = 0 OR required_roles && @userRoles::text[])
      AND tsv @@ plainto_tsquery('simple', @query)
    LIMIT 25
),
semantic AS (
    SELECT id,
           ROW_NUMBER() OVER (ORDER BY embedding <=> @queryVector::vector) AS r_vec
    FROM frogframe_ai_chunks
    WHERE (tenant_id = '*' OR tenant_id = @tenantId)
      AND (cardinality(required_roles) = 0 OR required_roles && @userRoles::text[])
      AND embedding IS NOT NULL
    ORDER BY embedding <=> @queryVector::vector
    LIMIT 25
),
fused AS (
    SELECT COALESCE(l.id, s.id) AS id,
           COALESCE(1.0 / (60 + l.r_lex), 0.0) + COALESCE(1.0 / (60 + s.r_vec), 0.0) AS score
    FROM lexical l
    FULL OUTER JOIN semantic s ON l.id = s.id
)
SELECT c.source_type, c.source_doctype, c.source_name, c.title, c.url, c.content, f.score
FROM fused f
JOIN frogframe_ai_chunks c ON c.id = f.id
ORDER BY f.score DESC
LIMIT @topK;
```

4. **Post-retrieval RBAC Verification**:
   - For any chunk with `source_doctype IS NOT NULL`, verify `IPermissionService.Can(user, meta, DocActions.Read)` and `RowScope` before returning it to the LLM.
5. Wire `HybridRagRetriever` into `AiAssistantTools.SearchKnowledgeAsync`, returning structured snippets with `title`, `url`, and `excerpt` so the assistant renders clickable Markdown citations.

### Step 2.6 — Phase 2 Verification
- Unit tests (`tests/Framework.Tests/HybridRagTests.cs`):
  - Chunker preserves Markdown heading breadcrumbs and respects max chunk size.
  - Content hash deduplication skips unchanged chunks.
  - Tenant A chunks are never returned to Tenant B; role-restricted chunks are filtered out.
  - Fallback to lexical-only search works when `EmbeddingDeployment` is empty.
- PostgreSQL integration test (`[PgTest]`):
  - Verifies RRF SQL query ranks exact document IDs/error codes high via `tsv` and paraphrased Indonesian questions high via `embedding`.

---

## 7. Phase 3: Model Context Protocol (MCP) — Server & Client

### Part 3A — FrogFrame as an MCP Server

#### Goal
Allow external MCP-compatible clients (Claude Desktop, Cursor, VS Code Copilot, Antigravity, internal automation agents) to query FrogFrame safely over **Streamable HTTP** (`POST /mcp`) using FrogFrame's existing API Key & RBAC infrastructure.

#### Step 3A.1 — Package & Configuration
- Add NuGet package `ModelContextProtocol.AspNetCore` (official C# MCP SDK) to `src/Framework.Web/Framework.Web.csproj` (or implement minimal JSON-RPC 2.0 `initialize`, `tools/list`, `tools/call`, `resources/list`, `resources/read` if zero-dependency is preferred; official SDK is recommended for protocol compliance).
- Add `McpServerOptions` under `AI:McpServer`:
  - `Enabled` (default `false` — explicit opt-in)
  - `Path` (default `"/mcp"`)
  - `RequireApiKeyScope` (default `"mcp:read"`)
  - `MaxToolCallsPerMinute` (default `60`)

#### Step 3A.2 — Authentication, Scopes & Audit
1. Reuse FrogFrame's existing API Key middleware (`Authorization: ApiKey <key>`) and Bearer token authentication.
2. Require the API key to have scope `mcp:read` (and per-DocType scopes `doc:{doctype}:read` when calling `inspect_document` / `list_documents`).
3. Every `tools/call` invocation writes an audit entry (user, tenant, tool name, arguments hash, duration, success/denied) and increments OTel counter `frogframe.mcp.server.calls`.

#### Step 3A.3 — Exposed MCP Tools & Resources
Reuse `AiAssistantTools.ForUser(sp, user)` directly so there is **one single source of truth** for permissions:
- **Tools**:
  - `search_knowledge` (backed by Phase 2 Hybrid RAG)
  - `list_doctypes` (filtered by `PermissionService.Can(Read)`)
  - `get_doctype_schema` (omits fields where `CanReadField` is false)
  - `list_documents` (enforces `RowScope` & `RestrictAdmin`)
  - `inspect_document` (enforces `RowScope`, `RestrictAdmin`, and `PermLevel`)
  - `explain_error` (matches `AiErrorCatalog` + rules)
  - `run_report` (enforces `DocActions.Report`)
- **Resources** (read-only URIs):
  - `frogframe://doctypes` — list of readable DocTypes
  - `frogframe://doctype/{name}/schema` — DocType schema
  - `frogframe://docs/{slug}` — bundled guides

#### Step 3A.4 — Documentation
- Document client setup snippets for VS Code / Cursor / Claude Desktop in `docs/guides/mcp-server.md` and link it in `docs/toc.yml`.

---

### Part 3B — FrogFrame Assistant as an MCP Client

#### Goal
Let tenant administrators connect FrogFrame Assistant to external MCP servers (e.g., corporate SharePoint/Confluence, Jira, GitHub, Logistics/Tax APIs) with strict governance.

#### Step 3B.1 — Database Migration (`050_mcp_servers.sql`)
Create `src/Framework.Persistence.PostgreSql/Migrations/050_mcp_servers.sql`:

```sql
CREATE TABLE IF NOT EXISTS frogframe_mcp_servers (
    id                  TEXT PRIMARY KEY,
    tenant_id           TEXT NOT NULL,
    name                TEXT NOT NULL,
    transport           TEXT NOT NULL DEFAULT 'http', -- 'http' (Streamable HTTP); disallow 'stdio' in multi-tenant cloud
    endpoint_url        TEXT NOT NULL,
    auth_type           TEXT NOT NULL DEFAULT 'none', -- 'none' | 'bearer' | 'header'
    encrypted_secret    TEXT,                         -- encrypted via SecretProtector
    auth_header_name    TEXT,                         -- e.g. 'X-API-Key' when auth_type = 'header'
    allowed_roles       TEXT[] NOT NULL DEFAULT '{}', -- roles permitted to invoke this server's tools
    allowed_tools       TEXT[] NOT NULL DEFAULT '{}', -- explicit tool allowlist (empty = deny all until reviewed!)
    allow_write_tools   BOOLEAN NOT NULL DEFAULT FALSE,
    timeout_seconds     INT NOT NULL DEFAULT 15,
    is_enabled          BOOLEAN NOT NULL DEFAULT TRUE,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, name)
);
```

> **Security Design**: `stdio` transport is intentionally disabled for multi-tenant server deployments to prevent arbitrary command execution. Only HTTPS Streamable HTTP endpoints validated by `WebhookSsrfValidator` are allowed.

#### Step 3B.2 — MCP Client Registry & Tool Adapter
Create `src/Framework.Web/AI/McpClientManager.cs`:
1. Loads enabled `frogframe_mcp_servers` for `user.TenantId` where `allowed_roles` intersects `user.Roles`.
2. Connects via `ModelContextProtocol.Client` (`HttpClientTransport`), caching discovered tool definitions per server for 5 minutes.
3. Filters discovered tools strictly against `allowed_tools` (deny-by-default).
4. Wraps each allowed external tool as an `AIFunction` (`Microsoft.Extensions.AI`) with:
   - Namespaced name: `mcp_{serverName}_{toolName}` (avoids collisions with built-in FrogFrame tools).
   - Per-call timeout (`timeout_seconds`) and output size cap (e.g., max 16 KB JSON/text returned to LLM).
   - Telemetry span + counter (`frogframe.mcp.client.calls`).
   - If the tool has MCP annotation `readOnlyHint == false` (or is not marked read-only): blocked unless `allow_write_tools == true` **and** routed through Phase 4 HITL confirmation.

#### Step 3B.3 — Admin UI (`/admin/mcp-servers`)
Create `src/Framework.Web/Pages/McpServersAdmin.razor` (restricted to `System Manager` / `Administrator`):
- CRUD for external MCP servers in the current tenant.
- **"Test Connection & Discover Tools"** button: calls `tools/list`, shows each tool's name, description, and `readOnlyHint` badge, with checkboxes to populate `allowed_tools`.
- Secret field is write-only (masked after save, stored via `SecretProtector`).

#### Step 3B.4 — Phase 3 Verification
- Unit tests (`tests/Framework.Tests/McpTests.cs`):
  - MCP Server rejects unauthenticated requests and API keys without `mcp:read` scope.
  - MCP Server `inspect_document` denies `Payslip` for `Administrator` (`RestrictAdmin = true`) and enforces `RowScope`.
  - MCP Client rejects loopback/private IPs (`127.0.0.1`, `169.254.169.254`, `10.0.0.1`) via SSRF validator.
  - MCP Client denies tools not listed in `allowed_tools` and blocks write tools when `allow_write_tools == false`.

---

## 8. Phase 4: Actionable Drafts (Safe Human-in-the-Loop Writes)

### Goal
Move beyond pure Q&A without sacrificing ERP safety: let users ask *"Create a 2-day annual leave request starting next Monday"* or *"Draft an IT incident for VPN not connecting"*, and receive a pre-validated confirmation card.

### Step 4.1 — Draft Proposal Tool
Add `propose_document_draft` to `AiAssistantTools.cs` (enabled only for an allowlist of safe DocTypes, e.g., `LeaveApplication`, `ExpenseClaim`, `ITIncident`, `Case`, `PurchaseRequest`):
1. Checks `IPermissionService.Can(user, meta, DocActions.Create)`.
2. Validates proposed field values against `CompiledDocType` metadata (required fields, field types, link targets, `LinkFilterDef`) without calling `InsertAsync`.
3. Returns a structured `AiDraftProposal(string DocType, string Title, Dictionary<string, object?> Fields, List<string> MissingFields, List<string> Warnings)`.

### Step 4.2 — Confirmation Card in `AiAssistantDrawer.razor`
When an assistant response includes an `AiDraftProposal`:
1. Render a structured preview card showing the DocType and proposed field values.
2. Provide two safe actions:
   - **"Open in Form"**: Navigates to `/app/{DocType}/new` with pre-filled draft state (stored briefly in circuit/session state) so the user can review/edit before clicking Save.
   - **"Create Draft"** (optional, only when `MissingFields.Count == 0`): Calls `DocumentService.InsertAsync(user, doctype, fields)` directly from the user's button click (never from the LLM), then displays a link to the created draft document.

### Step 4.3 — Phase 4 Verification
- Unit tests verifying:
  - LLM calling `propose_document_draft` NEVER writes to `IDocumentStore`.
  - Users without `Create` permission receive `PermissionDeniedException`.
  - Invalid/missing required fields are surfaced in `MissingFields` / `Warnings`.

---

## 9. Phase 5: Observability, Evaluation & Rollout

### Step 5.1 — OpenTelemetry Metrics & Tracing
Extend `src/Framework.Core/Observability/Telemetry.cs` with:
- `frogframe.ai.requests` (Counter; tags: `feature`, `status`)
- `frogframe.ai.duration` (Histogram, `ms`; tags: `feature`, `model`)
- `frogframe.ai.tokens` (Counter; tags: `direction=input|output`, `model`)
- `frogframe.ai.tool_calls` (Counter; tags: `tool`, `source=builtin|mcp`, `status`)
- `frogframe.ai.rag_hits` (Histogram; count of chunks returned per query)
- `frogframe.ai.feedback` (Counter; tags: `rating=up|down`)

### Step 5.2 — Grafana Dashboard & Alerts
Add an **AI Assistant** row to `deploy/observability/grafana/dashboards/frogframe-overview.json`:
- Requests/min, p95 latency, error rate, token burn rate, top tools called, and thumbs-up ratio.
Add alert rules to `deploy/observability/prometheus/alerts/frogframe.rules.yml`:
- `FrogFrameAiHighErrorRate` (> 10% failed AI calls over 10 min)
- `FrogFrameAiHighLatency` (p95 > 15s over 10 min)
- `FrogFrameMcpClientErrors` (external MCP server failing repeatedly)

### Step 5.3 — Golden Evaluation Suite
Create `tests/Framework.Tests/AiEvalDataset.json` (20–30 real ERP questions in Indonesian and English):
- Payroll PPh 21 TER / December calculation questions
- Workflow approval & error troubleshooting questions
- RBAC negative cases (e.g., `admin` asking for employee payslips -> must refuse)
- Citation accuracy check (answer must include valid `/app/...` or doc link)
Run manually or in a nightly workflow against a staging model to catch prompt or RAG regressions.

---

## 10. Implementation Sequence & Milestones

| Milestone | Scope | Key Deliverables | Estimated Effort |
|---|---|---|---|
| **M1 (Phase 1)** | Streaming + Persistence + Compaction | Migration `048`, `IAiConversationStore`, `AskStreamingAsync`, updated `AiAssistantDrawer.razor`, tests | 2–3 days |
| **M2 (Phase 2)** | `pgvector` Hybrid RAG | `pgvector/pgvector:pg17`, Migration `049`, `IEmbeddingGenerator`, `AiDocumentChunker`, `AiKnowledgeIndexJob`, `HybridRagRetriever`, tests | 3–4 days |
| **M3 (Phase 3A)** | FrogFrame MCP Server | `/mcp` endpoint, API Key `mcp:read` scope, tool/resource exposure, audit log, `docs/guides/mcp-server.md`, tests | 2–3 days |
| **M4 (Phase 3B)** | FrogFrame MCP Client | Migration `050`, `McpClientManager`, SSRF + `SecretProtector`, `/admin/mcp-servers` UI, tests | 3–4 days |
| **M5 (Phase 4 & 5)** | HITL Drafts + AI Observability | `propose_document_draft`, confirmation card UI, OTel metrics, Grafana panels, alert rules, eval dataset | 2–3 days |

---

## 11. Configuration Reference (`.env.example`)

```dotenv
# AI Assistant & Embeddings (Phase 1-2)
FROGFRAME_AI_EMBEDDING_DEPLOYMENT=
FROGFRAME_AI_EMBEDDING_DIMENSIONS=1536
FROGFRAME_AI_RAG_ENABLED=true
FROGFRAME_AI_MAX_CONVERSATION_TURNS=50
FROGFRAME_AI_COMPACT_AFTER_MESSAGES=16

# MCP Server (Phase 3A, opt-in)
FROGFRAME_MCP_SERVER_ENABLED=false
FROGFRAME_MCP_SERVER_PATH=/mcp
```
