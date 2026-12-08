# FrogFramework: Project Status Report & Feature Roadmap

This document summarizes the current development status of FrogFramework, including completed features, testing coverage, backlog items (gap analysis against modern enterprise platform capabilities), and the upcoming development roadmap.

*Last updated: December 2026*

---

## 1. Current Project Health

- **Compilation Status (`dotnet build`):** `0 Errors`, `0 Critical Warnings` across all projects (`Framework.Core`, `Framework.Scripting.Abstractions`, `Framework.Scripting`, `Framework.Persistence.PostgreSql`, `Framework.Web`, `Framework.AppHost`, `Framework.Server`, `Apps.Erp`, `Framework.Standalone.Tests`, `Framework.Tests`).
- **Unit & Integration Test Status:** **463 Passed In-Memory, 0 Failed** (`12` Standalone + `451` Framework/ERP In-Memory, plus **35 PostgreSQL & Reporting tests** verified in CI: **498 total**).
- **Database & Migration Status:** 53 PostgreSQL migrations registered and verified (`001_initial.sql` through `051_notification_archive.sql`, including `025_gl_entries.sql`, `1001_ess_attendance_punches.sql`, and `1002_org_management_and_wsm.sql` in `Apps.Erp`).
- **Git Repository Status:** Clean working tree.

---

## 2. Completed Features

### A. Core Foundation, Security & Production Hardening (Baseline, P0–P2 — 100% Complete)
- **Multi-Node Cluster Synchronization:** Real-time cross-node cache invalidation and presence tracking using PostgreSQL `LISTEN/NOTIFY` on channel `frogframe_cluster` without requiring Redis ([`guides/multi-node.md`](guides/multi-node.md)).
- **S3-Compatible Object Storage:** Offloads file and attachment binary contents to SeaweedFS (or AWS S3/MinIO/Ceph RGW) while maintaining metadata, ownership, and ACLs in PostgreSQL ([`guides/file-and-image-storage.md`](guides/file-and-image-storage.md)).
- **Postgres Distributed Lock & Scheduler:** Atomic distributed locking based on PostgreSQL advisory locks to prevent duplicate execution of multi-tenant background cron jobs.
- **Database Role Segregation & Multi-Tenancy:** Runtime requests execute under least-privilege data role `frogframe_app` while DDL/migrations execute under the schema owner ([`guides/database-roles.md`](guides/database-roles.md)), with multi-tenant group company directory and admin audit trail (`045_tenants.sql`, `050_admin_audit.sql`, [`guides/tenants.md`](guides/tenants.md)).
- **Standalone Framework Decoupling:** Clean architectural separation allowing `Framework.Server` to run without loading any `Apps.*` assembly, guarded in CI by `tools/check_framework_independence.py` and `Framework.Standalone.Tests` ([`guides/framework-standalone.md`](guides/framework-standalone.md)).
- **Enterprise Authentication & Pipeline Hardening:** TOTP Two-Factor Authentication (`042_two_factor.sql`) and Google / Microsoft Entra ID SSO ([`guides/two-factor-and-sso.md`](guides/two-factor-and-sso.md)), persistent XML Data Protection keys (`019_data_protection_keys.sql`), granular tiered rate limiting ([`guides/rate-limiting.md`](guides/rate-limiting.md)), fail-fast production startup validation (`DeploymentChecks`, [`guides/deployment-checks.md`](guides/deployment-checks.md)), anti-tamper forms, IDOR mitigation, and security headers (CSP, HSTS, X-Frame-Options).
- **OpenAPI 3.0.3 & API Explorer:** Dynamic caller-scoped specification at `/openapi/v1.json` (with typed `?doctypes=` schemas) and interactive `/api-docs` explorer ([`guides/openapi.md`](guides/openapi.md)).
- **End-to-End Observability, CD & Disaster Recovery:** OpenTelemetry tracing/metrics, Prometheus alert rules (unit-tested with `promtool`), Grafana reference dashboard (`deploy/observability`, [`guides/observability-alerting.md`](guides/observability-alerting.md)), centralized Error Logging (`020_error_logs.sql`), automated pre-deploy DB backup + isolated migration runner + post-deploy business-flow smoke tests with auto-rollback ([`guides/release.md`](guides/release.md)), automated restore drills (`deploy/scripts/restore-drill.sh`, [`backup-disaster-recovery.md`](backup-disaster-recovery.md)), and documented SLOs ([`guides/service-level-objectives.md`](guides/service-level-objectives.md), [`production-readiness.md`](production-readiness.md)).

### B. Modern UI/UX, Alternate Views & Print Engine
- **DocType Layout Palette, Subtabs & Visual Workflow Editor:** Visual layout designer supporting *Tab (top)*, *Tab in section (subtabs)*, *Section*, and *Column* breaks ([`guides/doctype-and-workflows.md`](guides/doctype-and-workflows.md)), plus canvas-based Visual Workflow Editor ([`guides/visual-workflow-editor.md`](guides/visual-workflow-editor.md)).
- **Alternate Views (Kanban, Calendar, Tree & Org Chart):** Drag-and-drop workflow Kanban boards, date-driven Calendar views, hierarchical Tree views, and interactive Organization Charts ([`guides/list-views-board-and-calendar.md`](guides/list-views-board-and-calendar.md)).
- **Process Modeling (BPMN) & Process Mining:** Visual Process Hub, BPMN Process Designer, Process Glossary, and Process Mining reconstructed from live audit and import logs ([`guides/process-modeling.md`](guides/process-modeling.md)).
- **Print Designer, Letterheads & Headless Chromium PDF:** Interactive HTML/CSS Print Format and Letterhead Designer (`039_print_designs.sql`) with Mustache-style tokens, presets, watermarks, and server-side headless Chrome PDF rendering ([`guides/print-designer.md`](guides/print-designer.md), [`guides/pdf-printing.md`](guides/pdf-printing.md)).
- **Multi-Language (i18n) & OKLCH Dark/Light Themes:** Bilingual UI (English & Indonesian) with runtime language switcher and tenant overrides (`035_translations.sql`, [`guides/multi-language.md`](guides/multi-language.md)), role-aware Admin Home, simplified Inbox with archiving (`051_notification_archive.sql`, [`guides/inbox.md`](guides/inbox.md)), and corporate OKLCH dark/light themes.

### C. Collaboration, Productivity & Self-Service Reporting
1. **Document Collaboration, Row Sharing & Social Bar ([`high-priority-gaps.md`](high-priority-gaps.md)):**
   - Unified activity timeline with `@mention` comments, inbound/outbound email integration (`030_communications.sql`, [`communications.md`](communications.md)), and real-time concurrent editing presence banners.
   - Document Assignments & ToDo tracking (`036_assignments.sql`, [`assignments.md`](assignments.md)).
   - Per-Document Row Sharing (`037_doc_shares.sql`, `048_doc_shares_expiry.sql`, [`guides/row-sharing.md`](guides/row-sharing.md)) including time-limited elevated write shares assignable by user or position.
   - Color-coded Document Tags, Bookmarks, and Follow notifications (`040_social.sql`, [`guides/tags-bookmarks-follow.md`](guides/tags-bookmarks-follow.md)).
2. **Soft-Delete Trash & Generic Document Rename:**
   - Recoverable Soft-Delete Trash with restore and permanent purge (`047_soft_delete.sql`, [`guides/trash.md`](guides/trash.md)), plus Generic Document Rename cascading across Link fields and child tables with ledger guards.
3. **Data Grid Preferences, Saved Views, Export List & Bulk Actions:**
   - Per-user column preferences and saved filter views (`023_user_preferences.sql`, [`custom-views.md`](custom-views.md)), Awesomebar global search (`Ctrl+K` / `Alt+Q`), permission-aware `.xlsx`/`.csv` list exports, and Bulk Edit / Submit / Cancel / Delete.
4. **Ad-Hoc Report Builder, Excel/CSV Import & Template Reporting:**
   - Non-technical visual Ad-Hoc Report Builder (`038_adhoc_reports.sql`, [`guides/report-builder.md`](guides/report-builder.md)), multi-step Excel/CSV Import Engine supporting Insert, Update, and Upsert dry-runs (`012_imports.sql`, [`guides/excel-import.md`](guides/excel-import.md)), and zero-dependency OpenXML `.xlsx`/`.docx` template reporting ([`guides/template-reporting.md`](guides/template-reporting.md)).
5. **Ad-Hoc Background Jobs, File Preview & Password Lifecycle:**
   - Enqueued background tasks with live progress and cancellation (`041_background_tasks.sql`, [`guides/background-jobs.md`](guides/background-jobs.md)), multi-file attachments with magic-byte sniffing and inline preview (`021_attachments.sql`), self-service password reset, and forced initial password rotation (`049_user_must_change_password.sql`).
6. **Single DocTypes & 21 Extended Field Types:**
   - Per-tenant singleton settings (`GetSingleAsync`, `SetSingleAsync`) and rich field inputs (`TableMultiSelect`, `Autocomplete`, `Color`, `Geolocation`, `Icon`, `Barcode`, `Signature`, `Duration`, `Heading`, `InteractiveWhenReadOnly`, and layout breaks).

### D. Automation, Extensibility & AI Baseline (100% Complete)
1. **Customization Layer (Custom Fields & Property Setters):**
   - Non-destructive overlay compilation (`frogframe_customizations`, `033_customizations.sql`) preserving tenant customizations across upstream deployments.
2. **Client Scripts & Monaco Code Editor ([`server-scripts.md`](server-scripts.md)):**
   - Interactive form scripts (`Load`, `Change`, `Validate`) executed with sandboxed `IScriptForm` API, real-time Monaco autocomplete, and AST diagnostics (`034_client_scripts.sql`).
3. **C# Server Scripting via Roslyn Sandbox ([`server-scripts.md`](server-scripts.md)):**
   - Sandboxed C# Roslyn compilation with AST namespace guard, statement budget rewriter, collectible `AssemblyLoadContext`, and triggers for DocEvents, Custom APIs, and Scheduled Jobs (`029_server_scripts.sql`, `031_server_script_allowed_roles.sql`).
4. **Outbound Webhooks & Auto Repeat ([`webhooks.md`](webhooks.md), [`auto-repeat.md`](auto-repeat.md)):**
   - HMAC-SHA256 signed webhooks with SSRF/DNS-rebinding protection and exponential retry (`027_webhooks.sql`), plus recurring document automation (`028_auto_repeat.sql`).
5. **AI Designer & Context-Aware AI Assistant Baseline ([`guides/ai-designer.md`](guides/ai-designer.md), [`guides/ai-assistant.md`](guides/ai-assistant.md)):**
   - AI-assisted DocType and Workflow authoring (`AiDesignerService`), plus a read-only workspace AI Assistant (`AiAssistantService`, `AiAssistantTools`) backed by an auto-generated catalog of 530 domain validation rules (`docs/rules/`).

### E. Enterprise ERP, Careers Portal, Mobile ESS & Analytics Suite
1. **Full Enterprise ERP Suite (`Apps.Erp` — 266 DocTypes, 24 Workflows):**
   - Spans HR (HCM, Org Management, WSM Shift Optimizer `1002_org_management_and_wsm.sql`, Attendance Cut-Off Classifier, Indonesian Payroll & PPh 21 TER, 360° Feedback), ITSM, Finance, Core, CRM, Accounting, Case Management, Procurement, and Stock/Inventory ([`guides/doctype-and-workflow-catalog.md`](guides/doctype-and-workflow-catalog.md)).
2. **Public Careers Portal & ESS Mobile API v1 ([`guides/careers-portal-api.md`](guides/careers-portal-api.md), [`guides/ess-mobile-api.md`](guides/ess-mobile-api.md)):**
   - Public job requisition/posting and applicant ingestion API (`/api/careers/*`), plus high-concurrency GPS/geofenced mobile attendance punches (`1001_ess_attendance_punches.sql`), leave, payslip PDF streaming, manager approvals, and refresh token rotation (`/api/ess/v1/*`).
3. **Enterprise KPI Catalog & World 2 OLAP Analytics ([`guides/kpi-catalog-and-dashboards.md`](guides/kpi-catalog-and-dashboards.md)):**
   - 363 standard business KPI definitions (`KpiDefinition`), 295 pre-built SQL dashboard widgets, and 37 operational/executive dashboards offloaded to read-only replica role `frogframe_ro` ([`guides/analytics-engine.md`](guides/analytics-engine.md)).

---

## 3. Next Platform Milestones (AI Assistant, MCP & Hybrid RAG)

> [!IMPORTANT]
> All six core Frappe-parity architectural gaps ([High-Priority Platform Gaps](high-priority-gaps.md)) and all P0–P2 production hardening milestones ([Production Readiness Checklist](production-readiness.md)) are **100% complete**. The active platform roadmap is the **Next-Generation Conversational Architecture** detailed in [FrogFrame Assistant: Streaming, `pgvector` Hybrid RAG, and MCP Plan (Rev 2)](ai-assistant-mcp-rag-plan.md).

### Key Capabilities Planned
1. **Bidirectional Model Context Protocol (MCP):**
   - **Read-Only MCP Server (`POST /mcp`):** Exposes FrogFrame's RBAC- and `RowScope`-enforced tools (`search_knowledge`, `list_doctypes`, `explain_doctype`, `list_documents`, `inspect_document`, `explain_error`, `run_report`) to external MCP clients (VS Code, Cursor, Claude Desktop, internal agents) using user-bound FrogFrame API keys (`mcp:read` scope).
   - **Governed Tenant MCP Client (`054_mcp_servers.sql`):** Connects FrogFrame Assistant to tenant-approved external MCP servers over Streamable HTTP with `WebhookSsrfValidator`, `SecretProtector`, role/tool allowlists, and mandatory HITL write confirmation.
2. **Actionable HITL Drafts, HR Productivity & Import Mapping:**
   - Metadata-driven `propose_document_draft` (`"ai": { "allowDraft": true }`) rendering interactive confirmation cards in `AiAssistantDrawer.razor` (*Open in Form* / *Create Draft*) without ever allowing silent model writes.
   - Domain drafting helpers contributed via `IAiToolContributor` for **`JobProfile`**, **`Position`**, **`KpiDefinition`**, and **`AppraisalGoal`** (with 100% weight validation), plus `propose_import_mapping` for Excel/CSV imports.
   - Dedicated AI Markdown output sanitizer (blocking remote `<img>` exfiltration and restricting links) and daily per-tenant / per-user token cost quotas.
3. **Streaming Responses, Persistent Conversations & Token-Based Compaction (`052_ai_conversations.sql`):**
   - Token-by-token streaming in Blazor Server, multi-chat history per user, tool-output pruning + automatic conversation summarization preserving document IDs and figures, UU PDP configurable retention, and citation permission re-verification on chat reopen.
4. **Lexical-First & `pgvector` Hybrid RAG (`053_ai_knowledge_vectors.sql`):**
   - Metadata-driven indexing (`"ai": { "index": true }`, compiler-guarded against `permLevel > 0` and `restrictAdmin` DocTypes).
   - Decoupled pipeline: idempotent `AiIndexEventHandler` → `frogframe_ai_index_queue` → `AiIndexWorker` (Markdown/attachment chunking + SHA-256 diffing) → `AiEmbeddingWorker`.
   - Ships `tsvector` (`'simple'`) lexical search first, gating `pgvector` + Reciprocal Rank Fusion (RRF, `DocShare`-aware + authoritative `DocumentService` post-retrieval verification) on measured recall against a 100+ bilingual golden evaluation dataset.

---

## 4. Recommended Implementation Sequence

Execution follows a **business-value-first, infrastructure-second** sequence (full specifications in [`ai-assistant-mcp-rag-plan.md`](ai-assistant-mcp-rag-plan.md#10-implementation-sequence--milestones)):

| Milestone | Phase | Focus & Deliverables | Target Effort |
|---|---|---|---|
| **M1** | Phase 3A | **FrogFrame MCP Server (Read-Only):** `/mcp` Streamable HTTP endpoint, `ApiScopes` `mcp:read`, `list_doctypes` / `list_documents` / `run_report` in `AiAssistantTools`, output caps, append-only audit, `guides/mcp-server.md`. | 3–5 days |
| **M2** | Phase 4 | **HITL Drafts & HR / Import Tools:** Metadata `ai.allowDraft`, `propose_document_draft`, drawer confirmation card, `IAiToolContributor` (`JobProfile`/`Position`/`KpiDefinition`/`AppraisalGoal`), `propose_import_mapping`, strict AI Markdown sanitizer, token quotas. | 5–8 days |
| **M3** | Phase 1 | **Persistence, Streaming & Compaction:** Migration `052_ai_conversations.sql`, `IAiConversationStore`, `AskStreamingAsync`, token-threshold compaction, UU PDP retention job, multi-chat drawer UI. | 4–6 days |
| **M4** | Phase 2a | **Lexical Knowledge Index (`tsvector`):** Migration `053_ai_knowledge_vectors.sql`, metadata `ai.index`, `AiIndexEventHandler`, queue & `AiIndexWorker`, Markdown/attachment chunker, `DocShare`-aware lexical retrieval. | 5–7 days |
| **M5** | Phase 5 | **AI Observability & Golden Evaluation:** OTel metrics, Grafana panels & Prometheus alerts, 100+ bilingual ID/EN evaluation suite (`AiEvalDataset.json`) gating vector search. | 3–5 days |
| **M6** | Phase 2b | **`pgvector` Hybrid RAG (Gated by M5):** `pgvector/pgvector:pg17` across Compose/CI/restore-drill, `IEmbeddingGenerator` (explicit `Dimensions`), `AiEmbeddingWorker`, RRF hybrid retrieval, zero-downtime model switch. | 4–6 days |
| **M7** | Phase 3B | **FrogFrame MCP Client:** Migration `054_mcp_servers.sql`, `McpClientManager`, SSRF + `SecretProtector`, `/admin/mcp-servers` discovery UI, external write tools gated by M2 HITL. | 4–6 days |
