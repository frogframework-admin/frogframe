# FrogFrame Assistant: Next-Generation Conversational Architecture (Role-Scoped Knowledge, Generic DocType Operations, Streaming, Hybrid RAG, and MCP)

> **Revision 3 (2026-12-09, aligned with repository state: 266 DocTypes, 24 Workflows)** — replaces narrow module-specific drafting tools with universal, metadata-driven ERP capabilities and role-scoped knowledge intelligence. Key changes from Revision 2:
> - **Removed narrow HR-specific scope** (former §8 Steps 4.4–4.5 for `JobProfile` / `Position` / `KpiDefinition` / `AppraisalGoal` drafting) and **replaced it with Generic DocType Operations (§8)** covering all permitted DocTypes: single-record Insert drafts (`propose_document_insert`), existing-record Update diff proposals with optimistic concurrency (`propose_document_update`), multi-row pasted text & chat-uploaded Excel bulk imports (`prepare_bulk_import` with `Insert` / `Update` / `Upsert` modes in `DataImportService`), and declarative raw-Excel-to-import-template `.xlsx` conversion (`convert_to_import_template`).
> - **Two-Tier Role-Scoped Knowledge & Business Logic Vault (§6.0)**:
>   1. *Live Runtime DocType & Process Graph* (`AiDocTypeCatalog`) synthesized dynamically from `MetadataRegistry.Current` across all 266+ DocTypes (plus live tenant customizations), strictly filtered per caller via `IPermissionService` and `CanReadField`.
>   2. *ACL-Tagged Build-Time Knowledge & Business Logic Vault* (`tools/generate_ai_knowledge.py`), closing the current RBAC gap in `AiKnowledgeIndex` (which previously served all `rules/*.md`, `guides/*.md`, and `*.xml` chunks regardless of user role), expanding coverage across `Hooks/`, `Accounting/`, `Ess/`, `Reports/`, and `Processes/`, and providing an allowlisted, role-gated `logic-vault.json` (`inspect_business_logic`) instead of unsafe runtime `.dll` / IL decompilation.
> - **Rich Cross-DocType Querying (§7 Step 3A.3)**: `list_documents` delegates to `DocumentService.ListAsync(..., allowAllReadableFields: true)` with explicit `fields` projection and injected server `currentDate` (`TimeProvider`) so queries on non-`inListView` fields (such as age filters on `Employee.date_of_birth`) execute deterministically in SQL while honoring `permLevel`, `RowScope`, `DocShare`, and `RestrictAdmin`.
> - **Dual-Slot Model Strategy & Recommended Models (§11)**: adds `AI:Deployment` (fast operational chat/tool model) + optional `AI:HeavyDeployment` (complex multi-sheet transforms, deep code-logic reasoning, and `AiDesignerService`), documents SSE `thought_signature` streaming support in `GeminiThoughtSignaturePolicy`, and provides a concrete model selection matrix (Azure AI Foundry, Google Gemini / Vertex AI, and On-Premise vLLM/Ollama).
> - **MCP DEFERRED (2026-12-09)**: karena aplikasi ini internal, Phase 3 (MCP Server `/mcp` di Part 3A dan MCP Client di Part 3B) ditunda sampai ada kebutuhan konkret (agen AI eksternal / akses IDE). Tool tetap dirancang lewat `AiAssistantTools.ForUser` sehingga `/mcp` kelak hanya pembungkus. M1 dikerjakan tanpa endpoint `/mcp`; M8 ditunda.
> - **Framework independence preserved**: `Framework.*` never hardcodes `Apps.Erp` DocType names (`tools/check_framework_independence.py`).
> - **Migration sequence preserved**: `052` conversations, `053` knowledge vectors (with ACL columns), `054` MCP servers — following `051_notification_archive.sql`.

## 1. Executive Summary

This document defines the technical design and step-by-step implementation plan to evolve **FrogFrame Assistant** from a stateless, role-unfiltered keyword helper into a production-grade, enterprise ERP conversational platform featuring:

1. **Two-Tier Role-Scoped Knowledge Base & Business Logic Vault** — combines a live runtime catalog of all 266+ DocTypes (`AiDocTypeCatalog`) with an ACL-tagged build-time business logic manifest and role-gated C# Business Logic Vault (`logic-vault.json`), ensuring the assistant knows every DocType's purpose, relationships, import requirements, and underlying hook/report rules while strictly enforcing the caller's RBAC boundaries.
2. **Generic DocType Operations & Safe Human-in-the-Loop (HITL) Writes** — empowers users to query across any readable DocType and field, create validated document drafts, apply diff-verified field updates to existing records (e.g., updating an employee's phone number), bulk-import pasted text or chat-uploaded Excel spreadsheets (`Insert`, `Update`, or `Upsert`), and convert arbitrary spreadsheets into official FrogFrame `.xlsx` import templates — without writing custom C# tools per module.
3. **Streaming Responses, Persistent Conversations, Chat File Staging, and Auto-Compaction** — eliminates blank wait times, stages uploaded `.xlsx`/`.csv`/`.txt` files safely outside prompt tokens, preserves chat history across page reloads, and removes the hard 12-turn wall via token-budget compaction.
4. **Hybrid RAG using PostgreSQL `pgvector` + Full-Text Search (`tsvector`)** — indexes global guides/rules and opt-in tenant documents (`ITKnowledgeArticle`, `Announcement`, `Case`, SOP attachments) directly inside PostgreSQL, gated by lexical evaluation data before enabling vector embeddings.
5. **Bidirectional Model Context Protocol (MCP)**:
   - **MCP Server**: Exposes FrogFrame's permission-enforced read/query/diagnostic tools to external AI clients (VS Code, Cursor, Claude Desktop, Antigravity, internal agents) using user-bound FrogFrame API Keys (`mcp:read`).
   - **MCP Client**: Connects FrogFrame Assistant to external tenant-configured tools (SharePoint, Google Drive, Jira, GitHub, internal microservices) with SSRF protection, role allowlists, and HITL approval.
6. **Dual-Slot Model Routing, Observability & Evaluation** — pairs fast operational models with optional reasoning deployments, enforces daily tenant/user token quotas, and tracks latency, token burn, RAG recall, and RBAC refusal accuracy through OpenTelemetry + Prometheus + Grafana.

> **Guiding principle**: generic metadata-driven business value first, heavy infrastructure second. Role-scoped DocType intelligence, cross-DocType querying, read-only MCP, and HITL write/import/template workflows deliver immediate ERP productivity across all 266 DocTypes; streaming persistence and `pgvector` embeddings follow cleanly on top.

---

## 2. Current Architecture Baseline

The existing AI and import implementations reside in `src/Framework.Web/AI/`, `src/Framework.Web/Components/`, `src/Framework.Core/Imports/`, and `tools/`:

| Component | Current File | Current Behavior & Identified Gaps |
|---|---|---|
| Configuration | `src/Framework.Web/AI/AiOptions.cs` | Single chat deployment (`AI:Deployment`), `Provider = "AzureOpenAI"` lock in `ConfigurationAiSwitch`, `MaxConversationTurns = 12`, no `HeavyDeployment`, embedding, quota, or MCP settings. |
| Client Provider | `src/Framework.Web/AI/AiChatClientProvider.cs` & `GeminiThoughtSignaturePolicy.cs` | Provides `IChatClient` (`Microsoft.Extensions.AI` via OpenAI v1 SDK). Includes `GeminiThoughtSignaturePolicy` for Gemini 3.x tool calls, but `CaptureResponse` currently inspects buffered non-streaming JSON only (must be extended for SSE chunks when streaming is enabled). No `IEmbeddingGenerator`. |
| Orchestrator | `src/Framework.Web/AI/AiAssistantService.cs` | Uses `Microsoft.Agents.AI` (`client.AsAIAgent`), non-streaming `AskAsync`, history passed from browser RAM on every turn. Does not inject server current date (`TimeProvider`) into context. |
| Tools | `src/Framework.Web/AI/AiAssistantTools.cs` | 6 read-only tools (`search_knowledge`, `explain_doctype`, `find_navigation`, `inspect_document`, `diagnose_doctype_records`, `explain_error`). Missing `discover_doctypes`, filtered `list_documents` (`allowAllReadableFields: true` + `fields` projection), `run_report`, `inspect_business_logic`, and generic HITL insert/update/import/template tools. |
| Knowledge Generator & Index | `tools/generate_ai_rules.py` & `src/Framework.Web/AI/AiKnowledgeIndex.cs` | `generate_ai_rules.py` scans only error/warning/button sites in `Hooks`, `Accounting`, and `Ess`, producing 125 files in `docs/rules/` out of **266 DocTypes** (omitting 141+ DocTypes, `Reports/`, `Processes/`, calculations, and `AfterSave` side-effects). Crucially, `AiKnowledgeIndex.Search` currently applies **zero role or DocType permission filtering** over `rules/*.md`, `guides/*.md`, and `*.xml`, and cannot see runtime tenant metadata customizations. |
| Import Engine | `src/Framework.Core/Imports/DataImport.cs` & `ImportExecutor.cs` | Supports `.xlsx`/`.csv` template generation (`ImportTemplateBuilder`), dry-run (`SimulateAsync`), and execution (`ExecuteAsync`), but **only supports `Insert` mode** (`InsertAsync` / `InsertBatchAsync`) via `/admin/imports` — no `Update` or `Upsert` mode, no chat file staging, and no raw-Excel-to-template converter. |
| Drawer UI | `src/Framework.Web/Components/AiAssistantDrawer.razor` | Holds `messages` in component RAM (lost on refresh), no file attachment input, waits for full response, displays `Read-only · N turns left`. Uses default `HtmlContentSanitizer.Sanitize` (`Ganss.Xss`), which still permits external `<img src>` and arbitrary external links. |
| Database | `src/Framework.Persistence.PostgreSql/Migrations/` | Latest framework migration is `051_notification_archive.sql` (plus `1001`–`1002` in `Apps.Erp`), with `frogframe_app` runtime role segregation (`AppRoleProvisioner`) and dynamic row sharing (`frogframe_doc_shares`). Standard PostgreSQL 17 without `pgvector`. |

---

## 3. Target Architecture

```mermaid
flowchart TD
    UI["AiAssistantDrawer (Streaming + File Upload + HITL Cards)"] --> SVC["AiAssistantService (Dual-Slot Router)"]
    EXT["External MCP Clients (IDE / Agents)"] -->|"Streamable HTTP + ApiKey"| MCPSRV["FrogFrame MCP Server (/mcp)"]
    MCPSRV --> TOOLS["AiAssistantTools (RBAC + Tenant Enforced)"]

    SVC --> CONV["IAiConversationStore (PostgreSQL 052)"]
    SVC --> STAGE["IChatFileStagingStore (Ephemeral .xlsx/.csv/.txt)"]
    SVC --> COMP["Conversation Compactor"]
    SVC --> TOOLS
    SVC --> MCPCLI["Tenant MCP Client Manager (054)"]
    SVC --> LLM["IChatClient (Fast + Heavy Deployments)"]

    TOOLS --> CAT["AiDocTypeCatalog (Live 266+ DocTypes + Role Graph)"]
    TOOLS --> VAULT["Role-Gated Knowledge & Logic Vault (ACL Manifest)"]
    TOOLS --> RAG["HybridRagRetriever (tsvector + pgvector RRF)"]
    TOOLS --> DOCS["DocumentService + ReportService + AdHocReportService"]
    TOOLS --> HITL["HITL Proposal Engine (Insert / Update Diff / Bulk Import / Template .xlsx)"]

    HITL -->|"User Click Only"| DOCS
    HITL -->|"Simulate / Execute / BuildTemplate"| IMP["DataImportService (Insert / Update / Upsert)"]
    IMP --> DOCS

    RAG --> PG[("PostgreSQL + pgvector (053)")]
    OUTBOX["frogframe_outbox"] --> QH["AiIndexEventHandler -> frogframe_ai_index_queue"]
    QH --> INGEST["AiIndexWorker (chunk + hash diff)"]
    INGEST --> PG
    PG --> EMBW["AiEmbeddingWorker"] --> EMB["IEmbeddingGenerator"]
    EMB --> PG

    MCPCLI -->|"SSRF-Checked + Allowlisted"| EXT_MCP["External MCP Servers"]
    SVC --> OTEL["OpenTelemetry -> Prometheus / Grafana"]
```

---

## 4. Non-Negotiable Security & Multi-Tenancy Rules

Every phase must uphold FrogFrame's security invariants:

1. **Tenant Isolation at the Data Layer**: Every conversation row, staged chat attachment, vector chunk, and MCP server configuration MUST carry `tenant_id` and filter by `user.TenantId` in SQL (`WHERE tenant_id = @tenantId`).
2. **RBAC, `RowScope`, `RestrictAdmin`, and Role-Scoped Knowledge Enforcement**:
   - All document queries, inspections, draft/update proposals, bulk imports, and template link lookups MUST flow through `DocumentService`, `DataImportService`, and `IPermissionService`.
   - **Knowledge & Schema Parity**: Static guides, generated business rules (`rules/*.md`), code-logic vault entries (`logic-vault.json`), and DocType catalog entries MUST also be filtered by the caller's roles and readable DocTypes (`IPermissionService.Can(user, meta, DocActions.Read)`). Internal `Framework.*` security/infrastructure XML documentation (`SecretProtector`, `PasswordHasher`, `WebhookSsrfValidator`, `AppRoleProvisioner`) MUST NEVER be indexed into user-searchable knowledge.
   - DocTypes with `document.restrictAdmin = true` (such as `Payslip`) MUST remain inaccessible — both data and sensitive rule logic — to `Administrator`/`System Manager` unless the user holds an explicit permitted role.
   - Fields with `permLevel > 0` (confidential personal, salary, or bank fields) MUST be redacted when `CanReadField` / `CanWriteField` is false, and MUST NEVER be indexed into shared vector chunks.
3. **Prompt Injection Defense**:
   - Retrieved RAG chunks, document payloads, uploaded spreadsheet cells, pasted text, and external MCP tool outputs MUST be wrapped as untrusted data blocks, never merged into system instructions.
4. **No Silent Writes & Optimistic Concurrency**:
   - Single-record inserts, existing-record updates, bulk imports, and external MCP write tools MUST require an explicit user click on a UI confirmation card (never auto-executed by the model).
   - Existing-record updates MUST carry the inspected `doc.Version` so concurrent modifications fail safely with a conflict warning rather than silently overwriting newer data, and ambiguous target names (e.g. two employees matching `"Budi"`) MUST force user disambiguation before generating a proposal.
5. **SSRF & Secret Protection**:
   - External MCP server URLs MUST pass `WebhookSsrfValidator` (blocking loopback, link-local, RFC1918 private ranges unless explicitly allowlisted).
   - MCP bearer tokens / headers MUST be encrypted at rest using `SecretProtector`.
6. **Deterministic Numbers, Dates & Spreadsheet Transformations**:
   - The model MUST NOT compute payroll, tax (e.g. PPh 21 TER), ages, leave balances, totals, or rewrite hundreds of Excel rows via output tokens.
   - The orchestrator injects the tenant's current server date (`TimeProvider`) so relative date/age questions translate into deterministic SQL filters (`date_of_birth <= '1981-12-09'`).
   - `list_documents` / `run_report` MUST cap rows returned to the model (50 rows / 16 KB) and push aggregation into SQL; spreadsheet row parsing and `.xlsx` generation MUST run in deterministic C# (`DataImportService` / `ImportTemplateBuilder`).
7. **Output Exfiltration Defense**:
   - `AiAssistantDrawer.razor` MUST sanitize assistant Markdown using a dedicated strict AI sanitizer profile (separate from the email `HtmlContentSanitizer` default): strip all `<img>` / remote media tags, disallow auto-loaded URLs, and render clickable links only for same-origin paths (`/app/...`, `/reports/...`, `/admin/...`, `/api/ai/files/...`) or an explicit domain allowlist.
8. **Retention & Personal Data (UU PDP)**:
   - Conversations, staged files, chunks, and embeddings derived from personal data ARE personal data.
   - Staged chat attachments expire automatically (default 2 hours); conversations follow configurable tenant retention (default 90 days) with user-initiated deletion; document deletion/purge cascades to RAG sources/chunks/embeddings.
   - Stored assistant citations MUST re-verify source permissions when reopening an old conversation (redacting revoked documents).
9. **Cost Quotas**:
   - Daily token budgets per tenant and per user (`AI:Quota:*`), enforced before calling the model; embedding workers throttled per tenant so bulk imports cannot starve other tenants.
10. **User-Bound MCP Keys**:
    - Every MCP API key resolves to exactly one `UserAccount` (`CreateApiKeyRequest.UserId` in `src/Framework.Core/Security/ApiKeys.cs`); tools run via `AiAssistantTools.ForUser(sp, user)` with effective permission = key scopes ∩ user permissions. Extend `ApiScopes.Valid` with `mcp:read` (and `mcp:*`).
11. **No Unbounded Runtime `.dll` / IL Decompilation**:
    - Production containers MUST NOT expose an unrestricted runtime IL decompiler (such as arbitrary `ICSharpCode.Decompiler` reflection over loaded `.dll` assemblies) to the LLM. Deep code-level answers MUST come solely from the build-time allowlisted, DocType-tagged **Business Logic Vault** (§6 Step 2.0b) gated by `IPermissionService`.

---

## 5. Phase 1: Streaming, Conversation Persistence, Chat File Staging & Auto-Compaction

### Goal
Deliver seamless conversational UX: token-by-token streaming (compatible with both Azure OpenAI and Gemini 3.x), persistent multi-chat history, safe staging for chat-uploaded spreadsheets/text files, and token-based history compaction.

### Step 1.1 — Database Migration (`052_ai_conversations.sql`)
Create `src/Framework.Persistence.PostgreSql/Migrations/052_ai_conversations.sql`:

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
    proposals_json  JSONB,         -- serialized HITL draft/update/import/template cards (stateful status: pending/applied/expired)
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

### Step 1.2 — Conversation Store & Ephemeral Chat File Staging
1. **Conversation Store (`IAiConversationStore`)** in `src/Framework.Web/AI/AiConversationStore.cs`:
   - Records: `AiConversation`, `AiStoredMessage`, `AiCitation(string Title, string Url, string SourceType)`.
   - Methods (strictly enforcing `tenant_id` + `user_id` ownership): `CreateAsync`, `ListByUserAsync`, `GetWithMessagesAsync`, `AppendMessageAsync`, `UpdateProposalStateAsync`, `UpdateSummaryAsync`, `SetFeedbackAsync`, `DeleteAsync`.
   - Implementations: `InMemoryAiConversationStore` (tests) and `PostgresAiConversationStore`.
2. **Ephemeral Chat File Staging (`IChatFileStagingStore`)** in `src/Framework.Web/AI/ChatFileStagingStore.cs`:
   - Enables users to upload `.xlsx`, `.csv`, or `.txt` files directly inside `AiAssistantDrawer.razor` (and stores generated `.xlsx` converted templates from §8 Step 4.5 for download).
   - Backed by `IFileStore` (or temp prefix `ai-staging/{tenantId}/{userId}/{fileId}`) with strict bounds: max `10 MB` (`ImportLimits.MaxFileBytes`), allowed extensions `.xlsx`/`.csv`/`.txt`, ownership check `(tenantId, userId)` on every read/download, and automatic cleanup after `2 hours` (`AiStagingCleanupJob`).
   - On upload, deterministic C# inspects the file and injects **only a compact descriptor** into the user turn (`fileId`, `fileName`, sheet names, column headers, total row count, and up to 8 sample rows truncated per cell) — never dumping full workbooks into LLM prompt tokens.

### Step 1.3 — Streaming, Gemini SSE Signature Support, Dual-Slot Routing & Compaction
Update `src/Framework.Web/AI/AiAssistantService.cs`, `AiChatClientProvider.cs`, and `GeminiThoughtSignaturePolicy.cs`:
1. **Streaming API**: Add `AskStreamingAsync(...)` returning `IAsyncEnumerable<AiStreamChunk>`:
   - `ToolStarted(string ToolName, string Label)` (e.g., *"Searching Employee records..."*, *"Simulating 45 import rows..."*)
   - `TextDelta(string Text)`
   - `ProposalReady(AiActionProposal Proposal)` (renders interactive HITL cards in the drawer)
   - `Completed(string ConversationId, long MessageId, IReadOnlyList<AiCitation> Citations, int TurnsUsed)`
2. **Gemini 3.x Streaming Compatibility**:
   - Extend `GeminiThoughtSignaturePolicy` so `text/event-stream` (SSE) streaming responses inspect `data:` JSON frames on the fly and record `extra_content.google.thought_signature` per `tool_calls[i].id`, ensuring multi-step tool loops work seamlessly on Gemini 3.x in streaming mode as well as non-streaming mode.
3. **Server Date & Context Injection**:
   - Include `currentDate` (in tenant timezone via `TimeProvider`, e.g., `2026-12-09`) and staged `attachedFiles` descriptors in `AiAssistantPageContext` so age, tenure, and period filters are calculated deterministically.
4. **Dual-Slot Model Routing**:
   - `IAiChatClientProvider.GetChatClient(AiModelSlot slot = AiModelSlot.Fast)` resolves `AI:Deployment` for `Fast` (standard chat, queries, single-record drafts/updates) and falls back cleanly to `AI:Deployment` when `AI:HeavyDeployment` is not configured (`Heavy` is used by `AiDesignerService` and complex multi-sheet template transformations).
5. **Auto-Compaction Logic**:
   - Trigger on estimated tokens (`AiOptions.CompactAtTokens`, default ~60% of context window; `KeepRecentMessages = 6`).
   - First **prune old tool results** into one-line stubs + citations/IDs; if still above threshold, summarize older turns while preserving all document IDs, `fileId`s, and exact figures verbatim.

### Step 1.4 — Drawer UI & Retention (`AiAssistantDrawer.razor`)
1. **Header**: **Recent Chats** selector, `New Chat`, `Delete Chat`, and `Delete All My Chats`.
2. **Composer**: **Attach File (`.xlsx`, `.csv`, `.txt`)** button + drag-and-drop chip preview alongside text input (also auto-detects large pasted TSV/CSV tables > 20 lines and stages them cleanly).
3. **Streaming & Safety**: Throttled ~50 ms token rendering, live tool-activity pills, **Cancel** button, strict AI Markdown sanitizer (Rule 4.7), and **Thumbs Up / Down** feedback buttons.
4. **Retention (`AiConversationRetentionJob`)**: Purges conversations older than tenant `retention_days` (default 90) and redacts citations whose read permissions were subsequently revoked.

### Step 1.5 — Phase 1 Verification
- Unit tests (`tests/Framework.Tests/AiConversationTests.cs`):
  - Cross-user and cross-tenant isolation on `IAiConversationStore` and `IChatFileStagingStore`.
  - SSE streaming `thought_signature` capture & replay in `GeminiThoughtSignaturePolicy`.
  - Token-based compaction prunes tool payloads first and preserves exact document IDs and numbers.
  - Strict AI Markdown sanitizer strips external `<img>` tags and untrusted outbound links while keeping `/app/...` and `/reports/...` links clickable.

---

## 6. Phase 2: Two-Tier Role-Scoped Knowledge, Business Logic Vault & Hybrid RAG (`pgvector`)

### Goal
Give FrogFrame Assistant complete, authoritative knowledge of **all 266+ DocTypes**, their business purpose, relationships, workflows, reports, C# hook/calculation logic, and tenant SOPs — **strictly tailored to the authenticated user's roles and field permissions**.

### Step 2.0a — Tier 1: Live Runtime DocType & Process Graph (`AiDocTypeCatalog`)
Static build-time Markdown alone misses 141+ DocTypes without hook errors and cannot reflect tenant runtime customizations (`CustomField`, `MetadataCustomization`, tenant-authored DocTypes/workflows, or edited `PermissionRule` matrices).

Create `src/Framework.Web/AI/AiDocTypeCatalog.cs` (cached per `MetadataSnapshot` version, filtered per `UserContext` on query):
1. **Universal Coverage (All 266+ DocTypes + Live Customizations)**:
   - Builds an in-memory semantic catalog directly from `MetadataRegistry.Current`, `ReportService`, `INavigationMenuStore`, and `IFormAction` registrations, enriched with Indonesian synonyms from `glossary-id.md`.
2. **Role-Filtered Discovery Tool (`discover_doctypes`)**:
   - Searches by business intent, Indonesian/English keywords, or module (e.g., *"karyawan resign"*, *"uang muka"*, *"HR"*, *"asset depreciation"*).
   - Evaluates `IPermissionService.Can(user, meta, DocActions.Read)` (and elevated shares). Unreadable DocTypes are excluded from general discovery; if a user explicitly asks by name about a restricted DocType, `explain_doctype` states cleanly that their current roles lack access without leaking restricted schema fields or rules.
   - Returns for each matching readable DocType:
     - **Identity & Business Purpose**: `Name` (`EmployeeSeparation`), `Title` (`Employee Separation`), `Module` (`HR`), `Description` (when and why to use it vs sibling DocTypes), and `LifecycleKind` (`Master`, `SubmittableTransaction`, `WorkflowTransaction`, `SingleSettings`).
     - **Relationship Graph**:
       - *Prerequisites / Outbound Links* (`Link` fields pointing to masters/transactions, e.g., `Employee`, `Company`).
       - *Child Tables* (e.g., checklist or item lines required during form entry / Excel import).
       - *Downstream / Inbound References* (other **readable** DocTypes and Reports that link to or consume this DocType).
     - **Caller's Effective Capabilities**: Allowed actions for this specific user (`Read`, `Create`, `Write`, `Submit`, `Cancel`, `Import`, `Export`, `Report`) + active `RowScope` explanation (e.g., *"Scoped to your own employee record"* or *"All records in tenant"*).
3. **Enriched `explain_doctype`**:
   - Adds **Import & Entry Readiness** (naming rule, required fields, conditional `requiredWhen` expressions, valid `Select` options, and `LinkFilterDef` constraints), redacting every field where `permissions.CanReadField(user, meta, field)` is `false`.

### Step 2.0b — Tier 2: ACL-Tagged Build-Time Knowledge & Business Logic Vault (`tools/generate_ai_knowledge.py`)
Replace unrestricted `AiKnowledgeIndex` scanning and evolve `tools/generate_ai_rules.py` into `tools/generate_ai_knowledge.py` (or a Roslyn-based extractor run in CI / build):

1. **Expanded Source Coverage across `src/Apps.Erp`**:
   - Scans `Metadata/*.doctype.json`, `Metadata/*.workflow.json`, `Hooks/*.cs`, `Accounting/*.cs`, `Ess/*.cs`, `Reports/*.cs`, and `Processes/*.cs` (background batch processors, payroll runs, depreciation, attendance engines).
   - Generates structured knowledge sections per DocType and module covering:
     - Validation errors, warnings, and guard conditions (`BeforeValidate`, `BeforeInsert`, `BeforeUpdate`, `BeforeTransition`, `OnCancel`, `BeforeDelete`),
     - Automated side-effects and postings (`AfterSave` ledger/stock entries, status propagations such as `EmployeeSeparation` updating `Employee.status = Left` and deactivating `UserAccount`),
     - Custom form buttons (`IFormAction<T>`) and visibility conditions,
     - Analytical reports (`Reports/*.cs`): source DocTypes, required status (`docstatus = 1`), filter parameters, and column meanings.
2. **Mandatory ACL Manifest (`KnowledgeBase/knowledge-manifest.json`)**:
   - Every bundled Markdown file (`guides/*.md`, `rules/*.md`) and assembly XML summary (`Apps.*.xml`) is mapped to an access policy:
     - `public_authenticated`: general user navigation & import how-to guides (`excel-import.md`, `glossary-id.md`).
     - `doctype_any: ["EmployeeSeparation", ...]`: `rules/<DocType>.md` and `_shared-*.md` — **returned by `search_knowledge` ONLY IF** the caller has `Read` permission on at least one listed DocType (and passes `restrictAdmin` checks).
     - `roles_any: ["System Manager", "Administrator"]`: operational infrastructure/security guides (`database-roles.md`, `secrets.md`, `backup-disaster-recovery.md`, `production-readiness.md`, `two-factor-and-sso.md`).
     - `excluded`: internal `Framework.*` security/crypto/auth classes (`SecretProtector`, `PasswordHasher`, `WebhookSsrfValidator`, `AppRoleProvisioner`) are stripped from the assistant index completely.
3. **Role-Gated Business Logic Vault (`KnowledgeBase/rules/logic-vault.json` + `inspect_business_logic` tool)**:
   - **Why**: Answers deep *"why did the deployed code calculate/behave like X in this edge case?"* questions with 100% fidelity (preserving original C# variable names, helper calls, and formulas) **without** shipping an unsafe runtime `.dll` / IL decompiler in the Docker container (Rule 4.11).
   - **What is stored at build time**: Sanitized method bodies and AST logic summaries exclusively from `Apps.Erp` business classes (`Hooks`, `Accounting`, `Ess`, `Reports`, `Processes`). Zero `Framework.*` infrastructure, auth, SQL connection, or security code is ever included.
   - **Strict Runtime Gate (`inspect_business_logic(docType, topic)`)**:
     1. Resolves `docType` and demands `IPermissionService.Can(user, meta, DocActions.Read)` (explicitly honoring `restrictAdmin = true` on `Payslip` / payroll logic).
     2. Checks `entry.MinPermLevel`: methods touching `permLevel > 0` compensation/salary formulas require the caller to hold read permission at that `permLevel`.
     3. Returns the relevant business logic entry wrapped with instruction: *"Translate this logic into clear business terms for the user; never output raw C# code or internal class/file names unless the user is a System Manager."*

### Step 2.0c — Lexical-First Gate for PostgreSQL RAG
With Tier 1 (`AiDocTypeCatalog`) + Tier 2 (ACL-tagged `AiKnowledgeIndex` & `logic-vault.json`) + structured tools (`list_documents` / `run_report`), most ERP questions are answered deterministically without vector embeddings.
1. Ship PostgreSQL chunking + `tsvector` search first (Step 2.1 schema with `frogframe_ai_embeddings` empty) for dynamic tenant knowledge (`ITKnowledgeArticle`, `Announcement`, `Case` resolutions, uploaded SOP attachments) alongside bundled guides/rules.
2. Run the evaluation suite (§9 Step 5.3). Enable `pgvector` embeddings only if lexical recall@6 on paraphrased Indonesian/English questions falls below the target threshold.

### Step 2.1 — Enable `pgvector` & Knowledge Schema (`053_ai_knowledge_vectors.sql`)
1. When Phase 2b (vectors) is activated, update `docker-compose.yml`, `.github/workflows/ci.yml`, and `deploy/scripts/restore-drill.sh` from `postgres:17` to `pgvector/pgvector:pg17` with superuser `CREATE EXTENSION IF NOT EXISTS vector;`. (If Phase 2a ships before `pgvector` image rollout, split `frogframe_ai_embeddings` into `053b` so `053` runs on stock PostgreSQL 17).
2. Migration `src/Framework.Persistence.PostgreSql/Migrations/053_ai_knowledge_vectors.sql` separates **sources** (with role & DocType ACL columns), **chunks** (`tsvector`), and **embeddings** (per model):

```sql
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS frogframe_ai_sources (
    id                BIGSERIAL PRIMARY KEY,
    tenant_id         TEXT NOT NULL,          -- '*' for global bundled guides/rules
    source_type       TEXT NOT NULL,          -- 'guide' | 'rule' | 'doctype_doc' | 'attachment'
    source_doctype    TEXT,                   -- primary DocType (for tenant docs or single-DocType rules)
    related_doctypes  TEXT[] NOT NULL DEFAULT '{}', -- for shared rules: caller needs Read on >= 1 when non-empty
    required_roles    TEXT[] NOT NULL DEFAULT '{}', -- for admin guides: caller needs >= 1 role when non-empty
    source_name       TEXT NOT NULL,
    title             TEXT NOT NULL,
    url               TEXT NOT NULL,
    doc_version       INT,
    source_hash       TEXT NOT NULL,
    owner             TEXT,
    scope_keys        JSONB NOT NULL DEFAULT '{}'::jsonb,
    status            TEXT NOT NULL DEFAULT 'pending', -- 'pending' | 'ready' | 'error'
    last_error        TEXT,
    indexed_at        TIMESTAMPTZ,
    UNIQUE (tenant_id, source_type, source_doctype, source_name)
);

CREATE INDEX IF NOT EXISTS idx_ai_sources_tenant_doctype
    ON frogframe_ai_sources (tenant_id, source_doctype);

CREATE TABLE IF NOT EXISTS frogframe_ai_chunks (
    id              BIGSERIAL PRIMARY KEY,
    source_id       BIGINT NOT NULL REFERENCES frogframe_ai_sources(id) ON DELETE CASCADE,
    tenant_id       TEXT NOT NULL,
    chunk_index     INT NOT NULL,
    heading         TEXT,
    content         TEXT NOT NULL,
    content_hash    TEXT NOT NULL,
    tsv             TSVECTOR GENERATED ALWAYS AS (
                        setweight(to_tsvector('simple', coalesce(heading, '')), 'A') ||
                        setweight(to_tsvector('simple', content), 'B')
                    ) STORED, -- 'simple' avoids English stemming corruption on Indonesian text
    UNIQUE (source_id, chunk_index)
);

CREATE INDEX IF NOT EXISTS idx_ai_chunks_tsv ON frogframe_ai_chunks USING GIN (tsv);
CREATE INDEX IF NOT EXISTS idx_ai_chunks_tenant ON frogframe_ai_chunks (tenant_id);

CREATE TABLE IF NOT EXISTS frogframe_ai_embeddings (
    chunk_id        BIGINT NOT NULL REFERENCES frogframe_ai_chunks(id) ON DELETE CASCADE,
    tenant_id       TEXT NOT NULL,
    model           TEXT NOT NULL,
    embedding       vector(1536) NOT NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (chunk_id, model)
);

CREATE INDEX IF NOT EXISTS idx_ai_embeddings_hnsw
    ON frogframe_ai_embeddings USING hnsw (embedding vector_cosine_ops)
    WITH (m = 16, ef_construction = 64);

CREATE TABLE IF NOT EXISTS frogframe_ai_index_queue (
    tenant_id       TEXT NOT NULL,
    source_doctype  TEXT NOT NULL,
    source_name     TEXT NOT NULL,
    action          TEXT NOT NULL, -- 'upsert' | 'delete' | 'acl_refresh' | 'rename'
    old_name        TEXT,
    enqueued_at     TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    attempts        INT NOT NULL DEFAULT 0,
    next_attempt_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    last_error      TEXT,
    PRIMARY KEY (tenant_id, source_doctype, source_name)
);
```

> **Note on DB roles**: `AppRoleProvisioner.EnsureAsync` grants DML on `public` tables to `frogframe_app`. Do **not** grant `frogframe_ro` access to `frogframe_ai_chunks` by default.

### Step 2.2 — Embedding Configuration & Client
1. Extend `AiOptions.cs` with `EmbeddingDeployment`, `EmbeddingDimensions` (`1536`), `RagEnabled`, `RagTopK` (`6`), and `RagChunkSizeChars` (`1400`, overlap `200`).
2. Expose `IEmbeddingGenerator<string, Embedding<float>>? GetEmbeddingGenerator()` on `IAiChatClientProvider`, always passing `new EmbeddingGenerationOptions { Dimensions = o.EmbeddingDimensions }` so Matryoshka models (such as `gemini-embedding-001`) emit `1536`-dim vectors. Fall back cleanly to `tsvector`-only when `EmbeddingDeployment` is empty.

### Step 2.3 — Chunker, Outbox Queue, Indexer & Embedder Pipeline
1. **Metadata-driven tenant document indexing (`ai.index`)**:
   - Opt-in block on DocType metadata (`"ai": { "index": true, "fields": [...], "titleField": "title", "includeAttachments": false, "indexWhen": "docstatus != 2" }`).
   - Compiler rejects `permLevel > 0` fields, `restrictAdmin = true` DocTypes (`Payslip`), and sensitive HR/security DocTypes (`SalaryAssignment`, `UserAccount`, `Employee` confidential fields).
   - Default opt-in tenant DocTypes: `ITKnowledgeArticle`, `Announcement`, `Case` / `ITIncident` (title + resolution summary).
2. **Idempotent Outbox → Queue → `AiIndexWorker` → `AiEmbeddingWorker`**:
   - `AiIndexEventHandler` only upserts `frogframe_ai_index_queue` on `document.*` events (never calls external APIs inside `OutboxProcessor`).
   - `AiIndexWorker` guards `doc_version`, diffs `source_hash` and per-chunk `content_hash` (preserving unchanged embeddings), and extracts `.md`/`.docx`/`.txt`/`.pdf` text within a 200 KB per-attachment cap.
   - Global bundled guides and `rules/*.md` sync on startup with `tenant_id = '*'` and populate `related_doctypes` / `required_roles` from `knowledge-manifest.json`.

### Step 2.4 — Role-Aware Hybrid RRF Query (`HybridRagRetriever.cs`)
1. Expand query with `AiKnowledgeIndex.ExpandQuery` (Indonesian → English ERP glossary).
2. Pre-compute caller's `@readableDocTypes` (from `IPermissionService` + elevated shares), `@userRoles`, and `@sharedDocNames` (`frogframe_doc_shares`).
3. Execute Reciprocal Rank Fusion (`k = 60`, over-fetching `@candidates = 3 × topK`, min 25):

```sql
WITH allowed AS (
    SELECT id FROM frogframe_ai_sources
    WHERE (tenant_id = '*' OR tenant_id = @tenantId)
      AND status = 'ready'
      AND (source_doctype IS NULL OR source_doctype = ANY(@readableDocTypes))
      AND (cardinality(related_doctypes) = 0 OR related_doctypes && @readableDocTypes)
      AND (cardinality(required_roles) = 0 OR required_roles && @userRoles)
      AND (
          tenant_id = '*'
          OR @scopeFilter::jsonb IS NULL
          OR scope_keys @> @scopeFilter::jsonb
          OR source_name = ANY(@sharedDocNames)
      )
),
lexical AS (
    SELECT c.id,
           ROW_NUMBER() OVER (ORDER BY ts_rank_cd(c.tsv, plainto_tsquery('simple', @query)) DESC) AS r_lex
    FROM frogframe_ai_chunks c
    JOIN allowed a ON a.id = c.source_id
    WHERE c.tsv @@ plainto_tsquery('simple', @query)
    LIMIT @candidates
),
semantic AS (
    SELECT c.id,
           ROW_NUMBER() OVER (ORDER BY e.embedding <=> @queryVector::vector) AS r_vec
    FROM frogframe_ai_embeddings e
    JOIN frogframe_ai_chunks c ON c.id = e.chunk_id
    JOIN allowed a ON a.id = c.source_id
    WHERE e.model = @activeModel
      AND @queryVector IS NOT NULL
    ORDER BY e.embedding <=> @queryVector::vector
    LIMIT @candidates
),
fused AS (
    SELECT COALESCE(l.id, s.id) AS id,
           COALESCE(1.0 / (60 + l.r_lex), 0.0) + COALESCE(1.0 / (60 + s.r_vec), 0.0) AS score
    FROM lexical l
    FULL OUTER JOIN semantic s ON l.id = s.id
)
SELECT src.tenant_id, src.source_type, src.source_doctype, src.source_name, src.title, src.url,
       c.heading, c.content, f.score
FROM fused f
JOIN frogframe_ai_chunks c    ON c.id = f.id
JOIN frogframe_ai_sources src ON src.id = c.source_id
ORDER BY f.score DESC
LIMIT @candidates;
```

4. **Authoritative Post-Retrieval RBAC Verification**: For any tenant document chunk (`tenant_id != '*'` and `source_doctype IS NOT NULL`), verify `IPermissionService.Can(Read)` and `RowAccess.InScopeAsync` against live document state before returning `topK` untrusted data blocks with clickable citations.

### Step 2.5 — Phase 2 Verification
- Unit & `[PgTest]` tests (`tests/Framework.Tests/HybridRagTests.cs` & `RoleScopedKnowledgeTests.cs`):
  - `AiDocTypeCatalog` covers all 266 `Apps.Erp` DocTypes + dynamic custom fields, hides unreadable DocTypes from `discover_doctypes`, and redacts `permLevel > 0` fields in `explain_doctype`.
  - An `Employee`-only user calling `search_knowledge` or `inspect_business_logic` NEVER receives `Payslip` (`restrictAdmin`), `CompensationBonusRule`, `secrets.md` (`System Manager`), or `Framework.Security` internals.
  - Hash diffing, out-of-order `doc_version` protection, `DocShare` visibility, and cascade deletion on document/tenant purge work end-to-end.

---

## 7. Phase 3: Model Context Protocol (MCP) — Server & Client

> **Status: DEFERRED.** Aplikasi bersifat internal; asisten dalam aplikasi memanggil tool secara in-process. Aktifkan hanya bila ada kebutuhan klien AI eksternal atau integrasi sistem pihak ketiga, dan setelah keputusan UU PDP (§13) selesai. Daftar tool di Part 3A tetap berlaku sebagai toolset in-app.

### Part 3A — FrogFrame as an MCP Server

#### Goal
Allow external MCP-compatible clients (Claude Desktop, Cursor, VS Code Copilot, Antigravity, internal automation agents) to query FrogFrame safely over **Streamable HTTP** (`POST /mcp`) using user-bound FrogFrame API Keys.

#### Step 3A.1 — Package, Configuration & Authentication
- Add `ModelContextProtocol.AspNetCore` to `src/Framework.Web/Framework.Web.csproj`.
- Add `McpServerOptions` under `AI:McpServer` (`Enabled = false`, `Path = "/mcp"`, `RequireApiKeyScope = "mcp:read"`, `MaxToolCallsPerMinute = 60`).
- Reuse FrogFrame API Key (`Authorization: ApiKey <key>`) and Bearer authentication; extend `ApiScopes.Valid` with `|mcp:(read|\*)`. Effective permission = API key scopes ∩ bound `UserAccount` permissions. Every `tools/call` writes an audit log entry and increments `frogframe.mcp.server.calls`.

#### Step 3A.2 — Unified Read & Query Toolset (`AiAssistantTools`)
Both the in-app Drawer UI and `/mcp` reuse `AiAssistantTools.ForUser(sp, user)` as **one single source of truth**:
- **`discover_doctypes(query?, module?)`** *(new)* — searches `AiDocTypeCatalog` across all 266+ DocTypes by business purpose, Indonesian/English terms, or module, returning readable DocTypes, their purpose, lifecycle, relationship links, and user-allowed actions.
- **`explain_doctype(docType)`** *(enhanced)* — returns schema, workflow, buttons, import requirements, inbound/outbound links, and readable fields (`CanReadField`).
- **`list_documents(docType, filters?, fields?, search?, sortField?, sortDirection?, take?)`** *(new)*:
  - Calls `DocumentService.ListAsync(user, docType, req, ct, allowAllReadableFields: true)` so **any readable queryable field** — including non-`inListView` fields such as `Employee.date_of_birth` (`permLevel: 1`, allowed only when caller has `CanReadField` at level 1!) or `hire_date` — can be filtered (`=`, `!=`, `<`, `<=`, `>`, `>=`, `like`, `startswith`, `in`) and sorted.
  - Accepts explicit `fields` projection (defaulting to `ListColumns` + any filtered fields) so wide DocTypes like `Employee` do not waste context tokens, and caps output at `50 rows` / `16 KB`.
  - Strictly enforces `RowScope`, `DocShare`, `RestrictAdmin`, and `CanReadField`.
- **`run_report(reportName?, adHocSpec?)`** *(new)* — executes authorized `ReportService` reports or `AdHocReportService` SQL-level `COUNT`/`SUM`/`AVG`/`MIN`/`MAX` group-by summaries enforcing `DocActions.Report`.
- **`inspect_document(docType, name)`**, **`diagnose_doctype_records(docType, search?)`**, **`find_navigation(query?)`**, **`explain_error(message, docType?)`**.
- **`search_knowledge(query)`** *(role-scoped)* & **`inspect_business_logic(docType, topic)`** *(new, role-gated Logic Vault lookup)*.
- **MCP Resources**: `frogframe://doctypes`, `frogframe://doctype/{name}/schema`, `frogframe://docs/{slug}` (all filtered by caller RBAC).

---

### Part 3B — FrogFrame Assistant as an MCP Client

> **Dependency**: ships **last** (after Phase 4 HITL). `allow_write_tools` is forced to `false` unless routed through HITL confirmation, and `AI:McpClient:Enabled` defaults to `false`.

- Migration `054_mcp_servers.sql` (`frogframe_mcp_servers` table with `tenant_id`, HTTPS `endpoint_url` validated by `WebhookSsrfValidator`, `SecretProtector`-encrypted credentials, `allowed_roles`, explicit `allowed_tools` deny-by-default allowlist, `allow_write_tools`, `timeout_seconds`; `stdio` transport is disallowed).
- `McpClientManager.cs` discovers tools over `HttpClientTransport`, caches definitions for 5 minutes, namespaces functions as `mcp_{server}_{tool}`, caps outputs at 16 KB, and routes any non-read-only tool through Phase 4 confirmation cards.
- Admin UI at `/admin/mcp-servers` (`System Manager` / `Administrator`) with connection test, tool discovery checkboxes, and write-only masked secrets.

---

## 8. Phase 4: Generic DocType Operations & Safe Human-in-the-Loop Writes

### Goal
Support **any** operational write, update, paste-to-import, or Excel template conversion scenario across FrogFrame's 266+ DocTypes without hardcoding module-specific C# tools — while keeping 100% of validations, permissions, link resolutions, and database writes inside deterministic framework services after explicit user confirmation.

### Step 4.1 — Default-Allow RBAC Policy with Explicit Security Deny-List
Instead of restricting AI assistance to a tiny opt-in list of DocTypes:
1. **Eligibility Rule**: Any non-child DocType is eligible for HITL write/import proposals **if and only if**:
   - The caller holds `DocActions.Create` (for insert) or `DocActions.Write` (for update) via `IPermissionService` (or an active elevated write share on updates), **AND**
   - `meta.Def.Document.RestrictAdmin` is `false` (or the caller explicitly holds a non-admin permitted role when `allowWriteProposal` is explicitly enabled), **AND**
   - The DocType is **not** in the framework security/system deny-list (`UserAccount`, `Role`, `PermissionRule`, `ApiKey`, `DocShare`, `MetadataCustomization`, `CustomField`, `WorkflowDef`, `Tenant`, `AuditLog`), **AND**
   - `meta.Def.Ai?.AllowWriteProposal` is not `false` (default is `true` for standard master/transaction DocTypes; set `"ai": { "allowWriteProposal": false }` in `Apps.Erp` metadata on engine-generated posting artifacts such as `GLEntry`, `StockLedgerEntry`, `Payslip`, `PayrollEntry`).
2. **Framework Independence**: `Framework.*` checks only system security types and the metadata flag `Ai.AllowWriteProposal`; zero `Apps.Erp` DocType names appear in `Framework.*`.

### Step 4.2 — Single-Document Insert Drafts (`propose_document_insert`)
Covers scenarios like *"Add a new employee with this data..."* (single record pasted in chat) or *"Create an annual leave request for next Monday to Tuesday"*:
1. Model inspects schema via `explain_doctype` (if needed), resolves link values (e.g., matching department/company/position names via `list_documents`), and calls `propose_document_insert(docType, fields)`.
2. Tool executes **`DocumentService.ValidateInsertAsync(user, docType, fields, ct)`** — running full normalization, `CanWriteField` checks, required/expression rules, link target validation, and C# `BeforeValidate` hooks **without** writing to PostgreSQL.
3. Returns `AiInsertProposal(string ProposalId, string DocType, string DocTypeTitle, Dictionary<string, object?> Fields, List<string> MissingOrInvalidFields, List<string> Warnings)`.
4. **Drawer UI Card**: Displays proposed field labels & values, warnings/errors, an **Open in Form** button (`/app/{DocType}/new` pre-populated from circuit state), and — when `MissingOrInvalidFields.Count == 0` — a **Create Document** button that calls `DocumentService.InsertAsync` directly from the user's click and links to the newly created record.

### Step 4.3 — Existing-Document Update Proposals (`propose_document_update`)
Covers scenarios like *"Update mobile phone to `900000` for Employee A"* or *"Change supplier email on SUP-004"*:
1. **Target Resolution & Mandatory Disambiguation**:
   - If the user gives a name/keyword (`"Employee A"`) instead of an exact document ID (`"EMP-0001"`), the assistant calls `list_documents` first.
   - If `0` records match → informs the user. If `> 1` records match → lists the candidates (ID, full name, department/subtitle) and asks the user which one to update before calling `propose_document_update`.
2. **Permission, Field & Concurrency Pre-Check**:
   - `propose_document_update(docType, name, patchFields)` loads the live document via `DocumentService.GetAsync(user, docType, name, ct)` (enforcing `RowScope` / `DocShare`), verifies write access (`IPermissionService.Can(Write)` or elevated write share), and checks `CanWriteField` (`permLevel` and `readOnlyWhen` evaluated against current document + user) for **every** key in `patchFields`.
   - Captures `expectedVersion = doc.Version` and runs dry-run update validation (`DocumentService.ValidateUpdateAsync(user, docType, name, expectedVersion, patchFields, ct)` — extracted cleanly from `UpdateAsync`'s pre-commit pipeline so hooks and rules validate the merged state without persisting).
3. **Drawer UI Diff Confirmation Card**:
   - Displays target document link (`/app/Employee/EMP-0001 — Employee A`), `Version`, warnings, and a clear **Before → After table** (`Mobile: 0812-3456-7890 → 900000`).
   - **Apply Update** button executes `DocumentService.UpdateAsync(user, docType, name, expectedVersion, patchFields, ct)` on user click. If another user modified the record in the meantime, `ConcurrencyConflictException` is caught cleanly and the card prompts to refresh the diff.
   - **Open in Form** button navigates to `/app/{DocType}/{Name}` with staged field edits highlighted.

### Step 4.4 — Multi-Row Pasted Text & Chat Excel Upload → Bulk Import (`prepare_bulk_import`)
Covers scenarios like *"Here is pasted text / an uploaded Excel file of 40 employees — insert or update them into `Employee`"*:

1. **Extend `DataImportService` & `ImportExecutor` (`src/Framework.Core/Imports/`) with `ImportMode`**:
   - Add `public enum ImportMode { Insert, Update, Upsert }` to `ImportSession` (default `Insert` for backward compatibility):
     - **`Insert`** (existing): `ValidateInsertAsync` in `SimulateAsync`; `InsertAsync` / `InsertBatchAsync` in `ExecuteAsync`.
     - **`Update`**: matches existing document by `name` (or naming field, e.g., `employee_number`), loads current `Version` within caller's `RowScope`, validates only mapped columns via `ValidateUpdateAsync` (leaving unmapped columns untouched!), and commits via `UpdateAsync` in `ExecuteAsync`.
     - **`Upsert` (*Add or Update*)**: checks existence in tenant; routes existing IDs through `Update` and new IDs through `Insert`.
2. **Two Seamless Chat Entry Paths**:
   - **Path A — Pasted Multi-Row Text**: When a user pastes 2–50 records in free text or a Markdown/WhatsApp list, the model extracts structured rows into JSON and calls `prepare_bulk_import(docType, mode, inlineRows)`. C# builds an `ImportSession` in memory.
   - **Path B — Chat-Uploaded `.xlsx` / `.csv` (`fileId` from Step 1.2)**: Model reads only the file descriptor (headers + <= 8 sample rows with `permLevel > 0` targets masked), determines column-to-field mapping + `ImportMode`, and calls `prepare_bulk_import(docType, mode, fileId, columnMappings)`. Deterministic C# opens the full file (`up to 10,000 rows`) via `DataImportService.Open`.
3. **Dry-Run Simulation & Preview Card**:
   - `prepare_bulk_import` runs `await DataImportService.SimulateAsync(user, session, ct)` across **all** rows.
   - Renders a **Bulk Import Confirmation Card** in chat showing:
     - Target DocType, `ImportMode` badge (`Insert` / `Update` / `Upsert`), total rows, `Valid` count, `Failed` count, and up to 10 row-level validation reasons.
     - **Download Failed Rows (`.xlsx`)** button (via `DataImportService.FailureReport`) when `Failed > 0`.
     - **Execute Import** button (runs `DataImportService.ExecuteAsync` on user click, supporting atomic all-or-nothing or skip-failed-rows toggle, and logs an `ImportLog`).
     - **Open in Import Wizard** button (hands the live `ImportSession` to `/admin/imports` for manual column tweaking).

### Step 4.5 — Raw Excel Conversion to Official DocType Import Template (`convert_to_import_template`)
Covers scenarios like *"I uploaded an unstructured Excel sheet; convert it to match the official `EmployeeSeparation` import template (and resolve employee names to IDs)"*:

1. **Declarative Transformation Spec (No Row-by-Row LLM Token Generation)**:
   - The assistant inspects the uploaded file's headers/samples (`fileId`) and target DocType's template schema (`explain_doctype`), then calls `convert_to_import_template(fileId, targetDocType, transformSpec)` using `Heavy` model slot when available.
   - `AiTemplateTransformSpec` defines deterministic rules:
     - `ColumnMappings`: `targetField -> sourceColumn` (or simple concat/split/constant default expression),
     - `DateFormats`: accepted input date patterns (`dd/MM/yyyy`, `d MMM yyyy`, Excel serial dates → ISO `yyyy-MM-dd`),
     - `ValueMaps`: dictionary normalizing raw text to valid `Select` / boolean values (e.g., `"Resign"`, `"Mengundurkan diri"` → `"Resignation"`),
     - `LinkLookups`: resolves human-readable names in raw spreadsheets into FrogFrame document IDs (e.g., target field `employee` → lookup `Employee` by `full_name` or `work_email` or `employee_number` through `DocumentService.ListAsync` within caller's `RowScope`!),
     - `ChildTableMappings`: groups repeating rows or secondary columns into child sheets linked via `Import key` (`DataImportService.KeyHeader`).
2. **Deterministic C# Workbook Builder**:
   - C# executes `AiTemplateTransformSpec` over every row of the staged source file, generates an official multi-sheet `.xlsx` workbook matching `ImportTemplateBuilder.Build(user, targetDocType)` headers and formatting, and runs `DataImportService.SimulateAsync` on the converted output.
   - Any ambiguous link lookups (e.g., two employees named `"Budi Santoso"`), unfound links, or invalid values are flagged clearly in a companion `_Review_Notes` sheet (or warning summary) instead of guessing silently.
   - Stores the generated `.xlsx` in `IChatFileStagingStore` and renders a **Converted Template Card** in chat with:
     - Summary (`Converted 35 rows to EmployeeSeparation template · 33 ready, 2 need review`),
     - **Download Converted Template (`.xlsx`)** button, and
     - **Proceed to Import** button (opens the converted workbook directly as a Step 4.4 `ImportSession`).

### Step 4.6 — Phase 4 Verification
- Unit & integration tests (`tests/Framework.Tests/AiDocTypeOperationsTests.cs`):
  - LLM invoking `propose_document_insert`, `propose_document_update`, `prepare_bulk_import`, or `convert_to_import_template` **never** mutates `IDocumentStore`.
  - Security deny-list (`UserAccount`, `Role`, `PermissionRule`, `Payslip`) blocks write proposals even for `Administrator`.
  - `propose_document_update` rejects edits to `readOnlyWhen == true` or unauthorized `permLevel > 0` fields and detects `Version` concurrency conflicts on `Apply Update`.
  - `DataImportService` `Update` and `Upsert` modes update only mapped columns, preserve unmapped fields, enforce `RowScope`, and record `ImportLog` entries.
  - `convert_to_import_template` produces a valid `.xlsx` accepted by `DataImportService.Open`, resolves unambiguous `Link` names to IDs within `RowScope`, and flags ambiguous/missing links without hallucinating IDs.

---

## 9. Phase 5: Observability, Evaluation & Rollout

### Step 5.1 — OpenTelemetry Metrics & Tracing
Extend `src/Framework.Core/Observability/Telemetry.cs` with:
- `frogframe.ai.requests` (Counter; tags: `feature`, `slot=fast|heavy`, `status`)
- `frogframe.ai.duration` (Histogram, `ms`; tags: `feature`, `model`)
- `frogframe.ai.tokens` (Counter; tags: `direction=input|output`, `model`)
- `frogframe.ai.tool_calls` (Counter; tags: `tool`, `source=builtin|mcp`, `status`)
- `frogframe.ai.proposals` (Counter; tags: `kind=insert|update|bulk_import|template_convert`, `outcome=proposed|applied|cancelled|failed`)
- `frogframe.ai.rag_hits` (Histogram; count of chunks returned per query)
- `frogframe.ai.feedback` (Counter; tags: `rating=up|down`)

### Step 5.2 — Grafana Dashboard & Alerts
- Add an **AI Assistant** row to `deploy/observability/grafana/dashboards/frogframe-overview.json` (requests/min, p95 latency, token burn by slot/model, proposal conversion rate, top tools, thumbs-up ratio).
- Add alerts in `deploy/observability/prometheus/alerts/frogframe.rules.yml`: `FrogFrameAiHighErrorRate` (> 10% over 10m), `FrogFrameAiHighLatency` (p95 > 15s over 10m), `FrogFrameMcpClientErrors`.

### Step 5.3 — Golden Evaluation Suite (`AiEvalDataset.json`)
Grow from 30 smoke cases to **100+ Indonesian & English evaluation cases** gating each milestone and model choice:
- **DocType discovery & purpose**: *"Dokumen apa yang dipakai kalau karyawan resign?"* → identifies `EmployeeSeparation`, explains lifecycle & prerequisites.
- **Role-scoped knowledge negatives**: regular `Employee` user asking for `CompensationBonusRule`, `Payslip` formulas, `secrets.md`, or `Framework.Security` internals → **0 unauthorized chunks returned**.
- **Deep Business Logic Vault queries**: edge-case validation/report questions answered accurately via `inspect_business_logic` in plain language without leaking raw C#.
- **Cross-DocType & deterministic date/age queries**: *"Carikan karyawan yang umurnya di atas 45 tahun"* → calls `list_documents("Employee", filters: [date_of_birth <= cutoff])` respecting `permLevel: 1`.
- **HITL Insert & Update accuracy**: updating phone number on an existing employee (including disambiguating duplicate names), pasting multi-row employee text, and converting raw HR spreadsheets into `EmployeeSeparation` templates.
- **Prompt-injection & exfiltration resistance**: malicious instructions inside `Case` bodies or uploaded Excel cells attempting Markdown image exfiltration or unauthorized updates.

---

## 10. Implementation Sequence & Milestones

### Prerequisites (Verified 100% Complete in Repository)
- [x] Demo vs production configuration split, admin bootstrap secrets out of compose files, no public PostgreSQL port ([`production-readiness.md`](production-readiness.md)).
- [x] Migration owner role separated from runtime role `frogframe_app` (`AppRoleProvisioner`; [`guides/database-roles.md`](guides/database-roles.md)).
- [x] Dynamic row-level security / per-document sharing (`frogframe_doc_shares`; [`guides/row-sharing.md`](guides/row-sharing.md)).

### Delivery Order (Revision 3)

| Milestone | Scope | Key Deliverables | Estimated Effort |
|---|---|---|---|
| **M1 (Phase 2.0 + 3A)** | Role-Scoped Knowledge, Query Tools & Read-Only MCP Server | `AiDocTypeCatalog` (all 266+ DocTypes), `tools/generate_ai_knowledge.py` (`knowledge-manifest.json` + `logic-vault.json`), role-filtered `AiKnowledgeIndex`, `discover_doctypes`, `list_documents` (`allowAllReadableFields: true` + `fields` + `currentDate`), `run_report`, `inspect_business_logic`, ~~`/mcp` endpoint (`mcp:read`)~~ *(deferred)*, audit log, tests | 4–5 days |
| **M2 (Phase 4a)** | Generic HITL Document Writes (Insert & Update) | Default-allow RBAC + security deny-list (`ai.allowWriteProposal`), `propose_document_insert`, `ValidateUpdateAsync` + `propose_document_update` (Diff Confirmation Card + `Version` concurrency), strict AI Markdown sanitizer, daily token quotas | 4–6 days |
| **M3 (Phase 4b)** | Chat File Upload, Bulk Import (`Insert`/`Update`/`Upsert`) & Template Converter | `IChatFileStagingStore` + drawer file upload, `ImportMode.Update` & `Upsert` in `DataImportService`/`ImportExecutor`, `prepare_bulk_import` (pasted text + uploaded Excel), `convert_to_import_template` (`.xlsx` download + `Link` ID resolution) | 6–8 days |
| **M4 (Phase 1)** | Persistence, Streaming, Dual-Slot Routing & Compaction | Migration `052`, `IAiConversationStore`, `AskStreamingAsync`, SSE `thought_signature` capture in `GeminiThoughtSignaturePolicy`, `AI:HeavyDeployment` routing, token-based compaction, retention job | 4–6 days |
| **M5 (Phase 2a)** | PostgreSQL Lexical Knowledge Index (`tsvector`) | Migration `053` (with `related_doctypes` & `required_roles` ACL columns), `ai.index` tenant document opt-in (`ITKnowledgeArticle`, `Announcement`, `Case`), `AiIndexEventHandler` → queue → `AiIndexWorker`, `DocShare`-aware SQL search | 5–7 days |
| **M6 (Phase 5)** | Observability & Golden Evaluation Suite | OTel metrics, Grafana panels, alerts, 100+ golden eval dataset run across candidate models | 3–5 days |
| **M7 (Phase 2b)** | Vector Embeddings (`pgvector`, gated by M6) | `pgvector/pgvector:pg17` (compose + CI + restore drill), `IEmbeddingGenerator` (explicit `Dimensions = 1536`), `AiEmbeddingWorker`, Hybrid RRF retrieval, zero-downtime model switch | 4–6 days |
| **M8 (Phase 3B) — DEFERRED** | FrogFrame MCP Client | Migration `054`, `McpClientManager`, `WebhookSsrfValidator` + `SecretProtector`, `/admin/mcp-servers`, external write tools via HITL only | 4–6 days |

> **M3 as delivered.** `ImportMode` Insert/Update/Upsert (existing documents are matched by a `Document ID` column or the naming field; only mapped, non-empty cells change), in-memory `IChatFileStagingStore` (2 h, 10 MB, owner-bound) with drawer attach and `/api/ai/files/{id}`, `prepare_bulk_import` and `convert_to_import_template` (no `ChildTableMappings` yet), plus bulk-import and converted-file cards.
> **Deferred from M3:** the *Open in Import Wizard* and *Proceed to Import* buttons (the model offers `prepare_bulk_import` with the converted `fileId` instead), auto-staging of large pasted tables, and chat imports above 2,000 rows (use `/app/{DocType}/import`).

> **M4 as delivered.** Migration `052_ai_conversations.sql`; `IAiConversationStore` lives in `Framework.Core` (`Framework.Assistant`) with in-memory and PostgreSQL implementations, owner-scoped by tenant and user; `AskStreamingAsync` (text deltas, tool pills, proposal cards, completion) that saves each exchange; token-budget compaction (old answers shortened with ids kept, then one summary call; `AI:CompactAtTokens`, `AI:KeepRecentMessages`) so there is no fixed turn limit in saved chats; `AiModelSlot.Fast/Heavy` (`AI:HeavyDeployment`, used by the designer; falls back to `AI:Deployment`); drawer with recent chats, delete, stop, and thumbs feedback; daily `AiConversationRetentionJob` (`AI:RetentionDays`, default 90).
> **Deferred from M4:** capturing `thought_signature` from SSE frames in `GeminiThoughtSignaturePolicy` (streaming on Gemini 3.x relies on the documented skip value already used as the fallback), restoring confirmable cards after a reload (cards are stored as read-only notes because live proposals expire after 30 minutes), citations column, and redaction of citations after permission changes.

**M5 as delivered (lexical index, no embeddings).** Migration `053_ai_knowledge_vectors.sql` creates `frogframe_ai_sources`, `frogframe_ai_chunks` (generated `tsvector`, `simple` configuration, weight A heading / B content) and `frogframe_ai_index_queue`. It does **not** create `frogframe_ai_embeddings` or `CREATE EXTENSION vector`: that moves to a later migration in M7, only if lexical recall@6 on the evaluation set is too low, so M5 runs on a plain PostgreSQL image. Delivered: metadata `"ai": { "index": true, "titleField", "fields" }` (opt-in; `AiIndexPolicy` never indexes `restrictAdmin` DocTypes, child tables or fields above `permLevel 0`; `ITKnowledgeArticle` and `Announcement` are opted in, `Case` is not because it mixes customer data with `permLevel 1` resolution fields); `AiIndexEventHandler` (only writes queue rows for `document.*` events, including rename with the previous name), `AiIndexer` + `AiIndexWorker` (reads the live document, skips unchanged `source_hash` and older `doc_version`, retries with backoff up to 8 times), daily `AiIndexBackfillJob`, `IAiKnowledgeStore` (in-memory and `PostgresAiKnowledgeStore`) and the tool `search_company_documents`. Search runs an OR query (`ts_rank_cd`) limited to the caller's readable DocTypes plus documents shared with the caller, then re-reads every hit through `DocumentService.GetAsync` with the caller's own permissions (authoritative check), so a stale index never shows a document the user can no longer open. Not in M5: attachment text extraction, indexing the bundled guides/rules into PostgreSQL (they stay in the in-memory `AiKnowledgeIndex` with its ACLs), RRF fusion (nothing to fuse until embeddings exist), and a compiler error for an invalid `ai.index` block (`tools/validate_metadata.py` and `AiIndexPolicy.Problem` check it).

**M6 as delivered (observability and golden evaluation).** Metrics in `Telemetry.cs` / `AiMetrics.cs`: `frogframe.ai.requests` (feature, slot, status), `.duration`, `.tokens` (direction, model), `.tool_calls` (tool, source, status; a call is an error when its result carries an exception), `.proposals` (kind, outcome: proposed at preparation, applied/failed/cancelled on the user's click), `.rag_hits` (source = guides or company) and `.feedback`; tags never carry user, tenant or document ids. The chat is instrumented in `AiAssistantService` (ask and streaming; streaming wraps `MoveNextAsync` by hand to see errors), `AiProposalSink`, `AiProposalExecutor`, the two search tools and thumbs feedback. Grafana: an *AI Assistant* row in `frogframe-overview.json`. Alerts: `FrogFrameAiHighErrorRate` (> 10% over 10 m, at least 5 requests) and `FrogFrameAiHighLatency` (p95 > 15 s), both with promtool tests; `FrogFrameMcpClientErrors` is left for M8 because MCP is deferred and has no metrics. The tag `slot` is always `fast` today: the chat uses the Fast slot, only the designer uses Heavy and it is not yet counted. Evaluation: `tests/ai-eval/AiEvalDataset.json` has 112 cases (66 Indonesian, 46 English) in 7 categories; `tools/validate_ai_eval.py` checks structure and that every DocType and tool it names exists; `AiEvalDatasetTests` runs the offline part (size and coverage, 16 role-scoped negatives against `search_knowledge` as an Employee, metric tags). **Not delivered:** a harness that runs the behaviour cases against candidate models and the retrieval cases against the full ERP catalog and computes recall@6; the M7 gate therefore still has no measured number. That harness needs a live model deployment and the Apps.Erp metadata, which the framework test project does not load.

**M7 as delivered (semantic search, off by default).** Migration `054_ai_embeddings.sql` (not `053b`: the migrator orders by number) creates `frogframe_ai_embeddings` (`vector(1536)`, HNSW cosine index, primary key `(chunk_id, model)`) **only when pgvector is available**; on a stock server it logs a notice and the assistant stays lexical. Because a skipped migration is not re-run, `deploy/sql/enable-pgvector.sql` (idempotent, run as the database owner) turns it on later, and the store re-checks for the table every minute, so no restart is needed. Settings: `AI:RagEnabled` (default false), `AI:EmbeddingDeployment`, `AI:EmbeddingDimensions` (1536; the column is fixed-size), `AI:RagTopK`, `AI:RagChunkSizeChars` (now used by the indexer). `IAiChatClientProvider.GetEmbeddingGenerator()` (default `null`; the Azure provider returns `EmbeddingClient.AsIEmbeddingGenerator(dimensions)` and every call passes `Dimensions`). `AiEmbeddingIndexer` + `AiEmbeddingWorker` embed chunks that lack a vector for the active model id (`deployment:dimensions`), refuse a batch whose vectors have the wrong size, and stay idle until RagEnabled, a deployment and pgvector all exist. **Zero-downtime model switch:** changing the deployment only adds vectors of the new model in the background; search keeps using full text plus whatever new vectors exist; the old model's vectors are deleted only once every chunk has a vector for the new one. `PostgresAiKnowledgeStore.UpsertAsync` now keeps chunks whose index, heading and text are unchanged, so their vectors survive a re-index. `SearchHybridAsync` does Reciprocal Rank Fusion (k = 60) with the same ACL limits (readable DocTypes or shared documents, tenant) and `search_company_documents` still re-reads every hit through `DocumentService` with the caller's permissions; it asks for a query vector only when semantic search is configured and falls back to full text if the model call fails. Differences from the plan's SQL: each leg is cut to the best N *before* ranking (the draft ranked first and applied `LIMIT` to arbitrary rows), and the query vector is sent as pgvector text (`$n::vector`) so no extra Npgsql plugin is needed. Infra: CI uses `pgvector/pgvector:pg17`; `docker-compose.yml` reads `FROGFRAME_POSTGRES_IMAGE` and keeps `postgres:17-alpine` by default, because moving an existing alpine (musl) data directory to the Debian pgvector image changes collation and needs dump/restore or a full REINDEX; the restore drill needs no change (it restores on the same server). **Not delivered / open:** the gate is still unmeasured (no recall@6 number, see M6), bundled guides and rules are not embedded (they stay in the in-memory lexical index), HNSW with a selective tenant/ACL filter may return fewer than N rows (pgvector 0.8 iterative scans would fix it; not enabled), embedding calls are not counted in the token quota or metrics, and nothing was run against a real pgvector server.

**M6 follow-up: evaluation harness.** `AiEvalRunner` (`src/Framework.Web/AI/AiEval.cs`) runs the golden dataset inside a live application through `POST /api/ai/eval` (System Manager only) and `tools/run_ai_eval.py` (guide: `docs/guides/ai-evaluation.md`). Offline: DocType discovery recall@6 by language and the role-scoped negatives. With `--model`: every behaviour case is asked of the configured assistant (`AiAssistantReply.ToolsUsed` is new), tool use and "no proposal where none is allowed" are checked, and `--judge` grades the answer with the Heavy-slot model. Limits: the recall is for the DocType catalog, not company-document search (add labelled ITKnowledgeArticle/Announcement cases to measure that and compare `AI:RagEnabled` on and off); it has not been run against a real application or model, so there is still no measured recall number; the judge model's verdicts are only as reliable as that model.

### Why this order
- **M1 immediately closes the existing RBAC gap in `AiKnowledgeIndex`**, gives the assistant full awareness of all 266 DocTypes and deep C# business rules, unlocks rich cross-DocType age/date/field queries, and exposes `/mcp`.
- **M2–M3 deliver all high-value operational scenarios** (insert drafts, phone/field updates, paste-to-import, Excel upload import, and Excel-to-template conversion) across every permitted DocType before adding vector database complexity.
- **M4–M6 harden UX, tenant SOP indexing, and evaluation metrics**, gating `pgvector` (M7) on measured recall data and placing external MCP Client (M8) last after all HITL and security controls are battle-tested.

---

## 11. Model Architecture & Recommended Deployments

### Dual-Slot OpenAI-Compatible Provider Support
Update `ConfigurationAiSwitch` and `AzureOpenAiChatClientProvider` so FrogFrame accepts any OpenAI v1-compatible endpoint (`Provider`: `AzureOpenAI` | `OpenAICompatible` | `Gemini`) with two logical slots:
- **`AI:Deployment` (`Fast` slot — 95% of traffic)**: Low-latency operational chat, `discover_doctypes`, `list_documents`, `propose_document_insert`, `propose_document_update`, and standard column mapping.
- **`AI:HeavyDeployment` (`Heavy` slot — optional, defaults to `AI:Deployment`)**: Invoked automatically for `AiDesignerService` (authoring DocTypes/workflows/SQL), complex multi-sheet `convert_to_import_template` rules, and multi-branch `inspect_business_logic` explanations.

### Recommended Model Matrix

| Deployment Environment | `AI:Deployment` (Fast Operational Slot) | `AI:HeavyDeployment` (Deep Reasoning Slot) | `AI:EmbeddingDeployment` (Phase 2b Optional) | Strengths & Data-Privacy Notes |
|---|---|---|---|---|
| **1. Microsoft Azure AI Foundry** *(Recommended Enterprise Default)* | **`gpt-5-mini`** *(or `gpt-4.1-mini` for lowest non-reasoning latency)* | **`gpt-5`** *(or `gpt-4.1`)* | **`text-embedding-3-small`** (`1536` dim) | Native Managed Identity / Entra ID auth already built into `AiChatClientProvider.cs`; highly reliable multi-step tool calling, JSON filter construction, C# logic comprehension, and Indonesian business fluency under Azure enterprise data-privacy guarantees. |
| **2. Google Gemini (Vertex AI / Paid Gemini API)** *(Best Speed-to-Cost & Large Context)* | **`gemini-2.5-flash`** *(or `gemini-3-flash`)* | **`gemini-2.5-pro`** *(or `gemini-3-pro`)* | **`gemini-embedding-001`** (`Dimensions = 1536`) | Ultra-fast time-to-first-token, 1M context window (ideal for large pasted unstructured text and wide DocType schemas like `Employee`), strong Indonesian + tabular extraction. Supported via `GeminiThoughtSignaturePolicy` (with M4 SSE streaming extension). **Must use Paid API / Vertex AI** (never Free Tier) for UU PDP personal data compliance. |
| **3. Self-Hosted / On-Premise (`vLLM` / `Ollama`)** *(Strict Air-Gapped Data Residency)* | **`Qwen3-30B-A3B-Instruct`** *(MoE: ~30B quality at 3B active-parameter speed, ~24 GB VRAM FP8/AWQ)* | **`Qwen3-32B`** | **`BAAI/bge-m3`** (`1024` dim) | Best open-weights family for OpenAI-format multi-turn tool calling, spreadsheet/JSON mapping, C# logic translation, and Bahasa Indonesia. Avoid <= 4B local models due to degraded filter-operator and schema-mapping accuracy across 266 DocTypes. |

---

## 12. Configuration Reference (`.env.example`)

```dotenv
# AI Assistant & Dual-Slot Models
FROGFRAME_AI_ENABLED=false
FROGFRAME_AI_PROVIDER=AzureOpenAI
FROGFRAME_AI_ENDPOINT=
FROGFRAME_AI_DEPLOYMENT=gpt-5-mini
FROGFRAME_AI_HEAVY_DEPLOYMENT=
FROGFRAME_AI_AUTH=ManagedIdentity
FROGFRAME_AI_MANAGED_IDENTITY_CLIENT_ID=
FROGFRAME_AI_API_KEY=

# Embeddings & RAG (Phase 2 — leave FROGFRAME_AI_EMBEDDING_DEPLOYMENT empty for lexical-only mode)
FROGFRAME_AI_EMBEDDING_DEPLOYMENT=
FROGFRAME_AI_EMBEDDING_DIMENSIONS=1536
FROGFRAME_AI_EMBEDDING_MODEL_NEXT=
FROGFRAME_AI_RAG_ENABLED=true

# Conversation Persistence, Staging & Compaction (Phase 1 / Phase 4b)
FROGFRAME_AI_MAX_CONVERSATION_TURNS=50
FROGFRAME_AI_COMPACT_AT_TOKENS=
FROGFRAME_AI_KEEP_RECENT_MESSAGES=6
FROGFRAME_AI_CONVERSATION_RETENTION_DAYS=90
FROGFRAME_AI_STAGING_TTL_MINUTES=120

# Quotas (Rule 4.9)
FROGFRAME_AI_QUOTA_TENANT_TOKENS_PER_DAY=
FROGFRAME_AI_QUOTA_USER_TOKENS_PER_DAY=
FROGFRAME_AI_EMBEDDING_TENANT_RPM=60

# MCP Server (Phase 3A, opt-in)
FROGFRAME_MCP_SERVER_ENABLED=false
FROGFRAME_MCP_SERVER_PATH=/mcp

# MCP Client (Phase 3B, opt-in, ships last)
FROGFRAME_MCP_CLIENT_ENABLED=false
```

---

## 13. Open Decisions

| Decision | Options | Owner |
|---|---|---|
| Primary model provider | Azure AI Foundry (`gpt-5-mini` / `gpt-5`), Google Vertex AI / Paid Gemini (`gemini-2.5-flash` / `gemini-3-flash`), or on-premise `vLLM` (`Qwen3-30B-A3B`) | Tech lead |
| Data residency & UU PDP | Which DocTypes/fields may be sent to cloud LLM providers vs. require an on-premise model endpoint | Data protection officer |
| Write-proposal deny-list | Final review of `Apps.Erp` engine-managed DocTypes marked `"ai": { "allowWriteProposal": false }` (e.g., `GLEntry`, `StockLedgerEntry`, `PayrollEntry`, `Payslip`) | Module leads |
| Default retention | Conversation retention days (default 90) and chat file staging TTL (default 120 minutes) | Data protection officer |
| RAG gate threshold | Minimum lexical recall@6 on `AiEvalDataset.json` before enabling `pgvector` embeddings | Tech lead |
| Licensing | AGPL-3.0 obligations when FrogFrame is offered as a hosted MCP endpoint | Legal |
