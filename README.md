# FrogFramework — Metadata-Driven .NET Enterprise Application Framework

<p align="center">
  <img src="docs/images/widget-builder-preview.jpg" alt="FrogFramework UI & Analytics Widget Builder" width="100%" />
</p>

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License: AGPL-3.0](https://img.shields.io/badge/License-AGPL_3.0-blue.svg)](https://github.com/frogframework-admin/frogframe/blob/main/LICENSE)
[![Build & Test](https://img.shields.io/badge/Tests-498%20Passing-brightgreen.svg)]()
[![DocTypes](https://img.shields.io/badge/DocTypes-326-0ea5e9.svg)](docs/guides/doctype-and-workflow-catalog.md)
[![Workflows](https://img.shields.io/badge/Workflows-24-8b5cf6.svg)](docs/guides/doctype-and-workflows.md)
[![Documentation](https://img.shields.io/badge/Docs-DocFX-informational.svg)](docs/index.md)
[![Open in GitHub Codespaces](https://github.com/codespaces/badge.svg)](https://codespaces.new/frogframework-admin/frogframe)

**FrogFramework** is an extensible, metadata-driven enterprise business application framework built on **.NET 10**, **ASP.NET Core**, **Blazor Server (Interactive)**, and **[Blazor Blueprint UI](https://blazorblueprintui.com)** (shadcn/ui-styled components for Blazor).

It ships with **`Apps.Erp`**, a full-featured enterprise suite spanning **326 DocTypes** and **24 approval/lifecycle workflows** across **Human Capital Management (HCM & Indonesian Payroll)**, **Finance & Accounting**, **IT Service Management (ITSM)**, **CRM**, **Case Management**, **Procurement**, **Inventory/Stock**, and **Manufacturing**. Each tenant chooses its industry, which switches on the [supply chain features](docs/guides/supply-chain.md) it needs.

Engineered around **The "Two Worlds" Architecture**, FrogFramework establishes a strict separation of concerns between **World 1 (OLTP operational workflows)** and **World 2 (OLAP analytical reporting)**:
- **World 1 (OLTP)** guarantees single-document transactional agility, optimistic concurrency, dynamic schema validation, and atomic multi-step mutations.
- **World 2 (OLAP)** offloads heavy historical aggregations, interactive SVG dashboards, and large spreadsheet exports to dedicated read replicas (`frogframe_ro`) with zero contention on primary operational tables.

Storage can be seamlessly toggled via configuration: **in-memory** (for development, demos, and testing) or **PostgreSQL 17** (production-grade persistence with least-privilege runtime roles, advisory locks, partial expression indexes, and analytical read replicas) paired with **SeaweedFS S3** object storage. Both persistence backends pass the same automated test suite.

---

## The "Two Worlds" Architecture

A foundational architectural design of FrogFramework is the strict segregation between transactional OLTP operations and analytical OLAP reporting workloads:

```mermaid
flowchart LR
    subgraph World1 ["World 1: OLTP Engine (Operational Single Source of Truth)"]
        DocService["DocumentService"] --> DocDB[("frogframe_documents (JSONB)")]
        DocService --> Outbox[("frogframe_outbox")]
    end

    subgraph World2 ["World 2: Analytical Engine (OLAP & High-Throughput Reporting)"]
        OutboxWorker["Transactional Outbox Worker"] --> AnalyticalViews["reporting.* Views & Facts"]
        AnalyticalViews --> ReadReplica[("Read Replica / frogframe_ro")]
        ReadReplica --> Dashboards["SQL Dashboards"]
        ReadReplica --> Reports["Excel / Word Reports"]
        ReadReplica --> QueryAPIs["Saved Query REST APIs"]
    end

    Outbox -.-> OutboxWorker
```

### Why Segregate?
1. **World 1 (OLTP Operational Layer)**:
   - Preserved as the single source of truth in `frogframe_documents`.
   - Optimized for single-document reads/writes, atomic validations, optimistic locking (`version = @expected`), and dynamic metadata-driven lifecycle hooks.
   - Analytical reporting queries are never permitted to lock or degrade operational tables.
2. **World 2 (OLAP Analytical Layer)**:
   - Real-time projections and `reporting.<doctype>` views populated via the transactional outbox (`occurredAt`, document snapshot, and `version`).
   - Read-replica offloading: queries execute through a dedicated read-only database role (`frogframe_ro`) in `READ ONLY` transactions with strict statement timeouts.
   - Powers interactive SVG dashboards, cross-DocType aggregation facts, Ad-hoc Report Builder views, and heavy OpenXML exports without transactional contention.

For deep-dive architectural specifications, benchmarks, and indexing strategies, see the [Analytical Engine (World 2 OLAP) Guide](docs/guides/analytics-engine.md) and [Project Structure Reference](docs/PROJECT_STRUCTURE.md).

---

## Platform Capabilities & Enterprise Suite

### Core Framework Capabilities
- **Metadata-Driven Forms, Lists, Kanban & Calendars**: Declarative JSON DocTypes (`*.doctype.json`) and Workflows (`*.workflow.json`) with tabs, inner sub-tabs, static & dynamic `linkFilters`, singleton settings (`isSingle`), `TableMultiSelect`, interactive read-only filter fields, Visual DocType Designer, and Visual Workflow Editor.
- **Granular RBAC, Row Sharing & Confidentiality**: Role groups and fine-grained module permissions, row scopes (`all`, `owner`, `match:field=attribute`), field-level `permLevel` hierarchies, `restrictAdmin` confidentiality (e.g., Payslips), and time-limited **elevated write shares** assignable by employee or position.
- **Collaboration & Document Lifecycle**: Real-time concurrent editing presence banners, `@mention` comments & audit timeline, document Assign & Share drawer, Tags/Bookmarks/Follow, inline File Preview (S3/SeaweedFS), Soft-Delete Trash, and Generic Document Rename with automatic link cascading and ledger guards.
- **Sandboxed Roslyn Scripting (`Framework.Scripting`)**: Tenant-customizable C# Server Scripts (document lifecycle events, custom API endpoints, scheduled jobs) and Client Scripts (`FormScriptEvent`) with strict compilation and runtime sandboxing.
- **Print Designer & Headless Chromium PDF**: Custom HTML/CSS template Print Designer (with Mustache-style tokens, presets, watermarks, and custom letterheads) paired with server-side headless Chrome PDF generation (`/api/print/{doctype}/{name}/pdf`).
- **Reporting & Data Import**: Multi-step Excel/CSV import engine (insert, update, and upsert modes with validation simulation), OpenXML Excel/Word template reporting (`.xlsx`, `.docx`), visual Ad-hoc Report Builder, SQL Dashboards, and Saved Query REST APIs.
- **Process Modeling & Process Mining**: Built-in Process Hub, visual Process Designer, Process Glossary, and Process Mining maps reconstructed from real operational audit and import event logs.
- **AI Assistant & AI Designer**: Context-aware AI Assistant drawer backed by an auto-generated catalog of 500+ domain validation rules (`docs/rules/`), plus AI-assisted DocType and Workflow authoring.
- **Multi-Language & UX**: Runtime UI localization (`UiText` & Translation Admin), Unified Awesomebar (`Ctrl+K` / `Alt+Q`), user-pinned sidebar shortcuts, and dark/light OKLCH themes.
- **Production Security & Operations**: Separation of DB schema migration owner (`migrate`) from least-privilege runtime role (`frogframe_app`), TOTP Two-Factor Authentication (2FA) & Google/Microsoft SSO, endpoint rate limiting, OpenTelemetry/Prometheus observability & alerting rules, and automated pre-migration DB backups.

### Built-in Enterprise Modules (`Apps.Erp` — 326 DocTypes, 24 Workflows)

| Module | DocTypes | Highlights |
|---|---:|---|
| **HR (HCM & Payroll)** | 116 | Org Chart & Position management, Recruitment & Public Careers Portal API, Onboarding/Offboarding, Roster Calendar & WSM shift optimization, Daily Attendance classifier (`ONT`, `LI`, `EO`, `NCIN`, `NCOUT`, `ABS`, `TO-ND`, `TO-D`, `DO`, `INV`) with configurable monthly cut-off periods, ESS Mobile API (face templates, geo-fenced punches, overtime & attendance correction reviews), Indonesian Payroll (formula engine, gross-up solver, BPJS Kesehatan & Ketenagakerjaan, PPh 21 TER & Article 17 annualization, `AdditionalSalary`, confidential 2-column Payslip), Talent Management, 360° Feedback, Goals & 1:1 Check-ins, Compensation Planning |
| **ITSM** | 35 | Incident, Problem, Change, and Service Request management, CMDB / Configuration Items, SLA tracking, Knowledge Base |
| **Finance** | 29 | Accounts Payable & Receivable, Payment Runs, Bank Statements & Reconciliation, Cash/Treasury, Employee Advances & Expense Claims, Multi-currency Exchange Rates |
| **Core** | 29 | Tenants, Users, Roles, Master data, Files/Attachments, Notifications, Email Accounts, Auto Repeat, Server Scripts, Customizations |
| **CRM** | 20 | Leads, Opportunities, Campaigns, Contacts & Addresses, Quotations, Sales Orders, Customer Contracts, Commissions |
| **Accounting** | 16 | Chart of Accounts, Double-Entry General Ledger, Journal Entries, Fiscal Years & Accounting Periods, Fixed Assets & Depreciation Runs, Budgets, Tax Invoices, VAT Register & Withholding Certificates |
| **Case Management** | 9 | Customer/Internal Cases, Case Teams, Escalations, and SLA lifecycles |
| **Procurement** | 18 | Suppliers, Purchase Requests, Requests for Quotation and quotation comparison, Purchase Orders with approval in company currency, Blanket Orders, Goods Receipts, Supplier Returns, Supplier Scorecards, Import Declarations |
| **Stock / Inventory** | 37 | Warehouses, Stock Entries and two-step transfers, Stock Opname, Delivery Notes, Pick Lists, Shipments, Customer Returns, Reservations, Batches with expiry (FEFO), Serial Numbers, Storage Locations, Quality Inspection, Landed Cost, Replenishment & MRP, Stock Closing |
| **Manufacturing** | 13 | Multi-level Bills of Materials, Routings, Workstations, Work Orders, Production Entries with work in progress, Job Cards |

See the complete [DocType and Workflow Catalog](docs/guides/doctype-and-workflow-catalog.md).

---

## Quick Start

### Instant Cloud Demo (GitHub Codespaces)
Run and explore FrogFramework directly in your browser without local setup:

[![Open in GitHub Codespaces](https://github.com/codespaces/badge.svg)](https://codespaces.new/frogframework-admin/frogframe)

Once the Codespace opens, start the demo from the terminal:
```bash
chmod +x scripts/codespaces-demo.sh
scripts/codespaces-demo.sh
```
The script:
- creates `.env` from `.env.example`, with random secrets and the Codespace URL;
- publishes the app;
- starts PostgreSQL 17, SeaweedFS S3, and the app with Docker Compose in demo mode (sample data including 100 seeded employees, and demo accounts listed on the login page, password `FrogFrame#2026`);
- waits until the app is ready.

The first run takes a few minutes. Then open port `5080` in the **Ports** tab. Other commands: `scripts/codespaces-demo.sh logs`, `down` (stop), `reset` (stop and delete the demo data). The same script works on any machine with Docker and the .NET 10 SDK.

### Prerequisites (For Local Setup)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (v10.0.100 or later).
- [Docker & Docker Compose](https://www.docker.com/) (optional, for PostgreSQL + SeaweedFS S3 + headless Chrome PDF container mode).

### Running Locally (In-Memory Mode)

```bash
# Run the host ERP application (opens on http://localhost:5080)
dotnet run --project src/Apps.Erp

# Run the automated test suite (or filter by test name substring)
dotnet run --project tests/Framework.Tests
dotnet run --project tests/Framework.Tests -- Payroll Attendance

# The framework alone, without the ERP (opens on http://localhost:5090), and its own test suite
dotnet run --project src/Framework.Server
dotnet run --project tests/Framework.Standalone.Tests
```

Demo seed data is generated automatically upon startup in Development. Seeding executes through the standard `DocumentService` pipeline, ensuring that validations, hooks, and workflows are verified during application boot.

### Running with PostgreSQL

```bash
# 1. Create .env from the template and replace every "change-me-..." value
cp .env.example .env

# 2. Start PostgreSQL 17 (the demo override publishes port 5432 on localhost only)
docker compose -f docker-compose.yml -f docker-compose.demo.yml up -d postgres

# 3. Run the application with PostgreSQL provider
#    (use POSTGRES_PASSWORD / FROGFRAME_RO_PASSWORD from .env in the connection strings)
dotnet run --project src/Apps.Erp --Persistence:Provider=PostgreSql
```

### Running with Docker Compose

```bash
cp .env.example .env   # fill in passwords, FROGFRAME_PUBLIC_BASE_URL and FROGFRAME_ALLOWED_HOSTS

# Default (Development): demo data + demo accounts listed on the login page, PostgreSQL not exposed to the host
docker compose up -d

# Demo override: same as above plus PostgreSQL/S3 on 127.0.0.1 (for "dotnet run" against the containers)
docker compose -f docker-compose.yml -f docker-compose.demo.yml up -d
```

On Windows PowerShell, after making local code changes you can rebuild the AI rules catalog, publish `Apps.Erp`, and update the running `frogframe-app` container in one step:
```powershell
./redeploy.ps1
```

Going live: set `ASPNETCORE_ENVIRONMENT=Production` in `.env`. Demo mode is always on in Development and off elsewhere, so the demo accounts disappear from the login page and are no longer seeded; if `FROGFRAME_DEMO_SEED_DATA` or `FROGFRAME_DEMO_SHOW_ACCOUNTS` is still `true`, the application refuses to start. It also refuses to start while a secret in `.env` is still a `change-me` placeholder, a repository default, or too short; see [Secrets](docs/guides/secrets.md).

`docker compose up` first takes a snapshot of an existing database (`db-backup`), applies schema migrations once under the migration owner role (`migrate`), and only then starts the runtime application under the least-privilege `frogframe_app` role; see [Database migrations](docs/guides/database-migrations.md) and [Database roles](docs/guides/database-roles.md).

Outside the Development environment the application refuses to start unless `App:PublicBaseUrl` is an absolute URL, `AllowedHosts` lists explicit host names (not `*`), and demo mode is off (or explicitly allowed for a dedicated demo server with its own password). See [Deployment checks](docs/guides/deployment-checks.md).

---

## Architecture & Subsystems

FrogFramework is organized into cleanly decoupled projects:

```text
FrogFramework/
├── src/
│   ├── Framework.Core/                   # Pure domain, metadata compiler, approvals & expressions (no web deps)
│   ├── Framework.Scripting.Abstractions/ # Contracts for sandboxed server & client form scripts
│   ├── Framework.Scripting/              # Roslyn C# script compiler, sandbox & execution service
│   ├── Framework.Persistence.PostgreSql/ # PostgreSQL 17 JSONB store, index sync, outbox & OLAP views
│   ├── Framework.Web/                    # Blazor Server UI, Identity, Print/PDF engine, REST & OpenAPI
│   ├── Framework.AppHost/                # Generic web host: pipeline, migration step, seeding, Blazor root component
│   ├── Framework.Server/                 # FrogFrame on its own (no application), runnable
│   └── Apps.Erp/                         # Enterprise ERP application (326 DocTypes, 24 Workflows, ESS & Careers APIs)
├── tests/
│   ├── Framework.Standalone.Tests/       # 12 framework-only tests: no application assembly loaded
│   └── Framework.Tests/                  # 486 unit, integration, permission matrix, render & PostgreSQL tests (451 in-memory + 35 PostgreSQL)
├── tools/                                # Static analyzers & AI business-rule catalog generator
└── docs/                                 # Technical documentation, runbooks, rules catalog & DocFX site
```

### 1. Pure Domain Engine (`Framework.Core`)
- **Expressions Engine**: Custom lexer, AST parser, and sandboxed interpreter with resource limits and an allowlist of built-in functions (`empty`, `len`, `sum`, `round`, `abs`, `coalesce`, `today`, `has_role`).
- **Metadata Compiler**: Strongly-typed definitions for DocTypes, fields, permissions, dynamic link filters, list views, and workflows. Performs topological sorting on computed fields to detect circular dependencies.
- **Document & Approval Services**: Unified canonical save pipeline: authorize → load & verify version → normalize → reject mass assignment → run hooks → compute formula fields → validate rules → commit atomically (document + audit + outbox).
- **Security**: Granular permission resolution (`all`, `owner`, `match:field=attribute`), field-level `permLevel`, `restrictAdmin` guards, time-limited document shares, and multi-tenant scoping.

### 2. UI, Collaboration & Printing (`Framework.Web`)
Built using Blazor Blueprint components styled with OKLCH theme variables:
- Dynamic schema-driven form rendering (`FormPage`, `ListPage`, `KanbanBoard`, `CalendarBoard`, `TreeBoard`, `OrgTree`) with tabs, sub-tabs, and resizable child tables.
- Server-side searchable Link inputs and multi-column Lookup dialogs.
- Real-time document presence indicators, workflow progress bars, `@mention` social bar, and Assign & Share drawers.
- Custom HTML/CSS **Print Designer** and **Letterhead Designer** with server-side headless Chromium PDF export.
- Context-aware **AI Assistant Drawer** and **Report / Dashboard / Query API Builders**.

### 3. The "Two Worlds" Persistence & Analytics (`Framework.Persistence.PostgreSql`)
- **World 1 (OLTP Operational Store)**: Unified `frogframe_documents` JSONB store with optimistic concurrency checks (`version = @expected`) and sub-millisecond atomic transactions.
- **World 2 (OLAP Analytical Layer)**: Dynamic `reporting.<doctype>` views and projection facts queried via `frogframe_ro` read-only connections.
- **Transactional Outbox**: Guaranteed at-least-once event delivery bridging World 1 mutations to World 2 analytical projections.
- **Metadata Index Synchronizer**: Automatically creates and drops B-tree, partial, and GIN trigram indexes concurrently from `listView` definitions.

---

## Authentication & User Accounts

Authentication is powered by **ASP.NET Core Identity** (cookie-based for browsers, Bearer tokens and `ApiKey` headers for REST APIs). Claims map immutably to `UserContext`:

| Claim Type | Content | `UserContext` Property |
|---|---|---|
| `nameidentifier` | Unique Account ID | `Id` (Document owner) |
| `frogframe:tenant` | Tenant ID | `TenantId` |
| `frogframe:full_name` | Full Name | `FullName` |
| `role` | Assigned Roles | `Roles` |
| `frogframe:department` | Department / Org Unit Code | `Attributes["department"]` |
| `frogframe:employee` | Linked Employee ID | `Attributes["employee"]` |

ERP permissions use granular roles per module (for example `Finance-Payable`, `HR-Time-Attendance`, `HR-Payroll`, `IT-Service-Desk`); broad roles (`HR`, `Finance`, `Sales`, …) act as role groups that grant their constituent permissions. See [Roles](docs/guides/roles.md).

Claims missing a tenant are rejected immediately (fail-closed). Accounts lock automatically for 15 minutes after 5 consecutive failed attempts, and default passwords can be forced to rotate on first sign-in.

**Two-factor authentication and single sign-on** (see [docs/guides/two-factor-and-sso.md](docs/guides/two-factor-and-sso.md)):
- Users can enable authenticator-app TOTP codes (QR enrolment + ten one-time recovery codes) from the profile menu → **Two-factor**. `Security:TwoFactor:RequiredForRoles` makes 2FA mandatory for selected roles; administrators can reset 2FA for a lost device.
- `POST /api/auth/login` accepts `twoFactorCode` or `twoFactorRecoveryCode` for accounts with 2FA enabled.
- "Continue with Google" / "Continue with Microsoft" (Entra ID) appear automatically on the login page when `Authentication:Google:*` / `Authentication:Microsoft:*` are configured. SSO signs in existing accounts matched by verified email; it never auto-provisions accounts or alters roles.

---

## SQL Dashboards, Report Builder & Saved Query APIs

Administrators and analysts can build live dashboards, ad-hoc reports, and publish read-only SQL queries as secure REST endpoints:

- **Isolated Read-Only User**: Analytical queries execute under a dedicated `frogframe_ro` role with restricted privileges and per-connection session isolation.
- **Visual Chart Widgets**: Bar, Line, Pie, Doughnut, Single Value KPI, and Data Grid widgets rendered using lightweight SVG.
- **Saved Query APIs**: Published at `/api/query/{slug}` with strict parameter allowlists, CSV/JSON outputs, and response caching.

```bash
# Querying a published SQL endpoint
curl -H "Authorization: ApiKey dfk_k1a2b3....<secret>" \
     "http://localhost:5080/api/query/procurement-by-dept?Dept=IT"
```

---

## Extensibility: Hooks, Form Actions, Scripting & Scheduler

Extend business logic cleanly in C# or via tenant-scoped scripts:

1. **Strongly-Typed Lifecycle Hooks**: Implement `IBeforeValidate<TDoc>`, `IBeforeInsert<TDoc>`, `IBeforeUpdate<TDoc>`, `IAfterSave<TDoc>`, `IOnLoad<TDoc>`, `IOnNew<TDoc>`, `IOnFieldChange<TDoc>`, `IBeforeTransition<TDoc>`, `IOnCancel<TDoc>`, `IOnAmend<TDoc>`, `IBeforeDelete<TDoc>`, or `IAfterDelete<TDoc>`.
2. **Custom Form Actions**: Register toolbar actions using `IFormAction` / `IFormAction<TDoc>`.
3. **Print Enrichers & Presets**: Implement `IPrintEnricher` to supply rich domain tokens and HTML/CSS presets to the Print Designer (e.g., `PayslipPrintEnricher`).
4. **Background Scheduler**: Register periodic jobs using `AddScheduledJob<TJob>()`, guaranteed to execute with distributed PostgreSQL advisory locks across nodes.

```csharp
// Registering a periodic background sync job
builder.Services.AddScheduledJob<AttendanceDailyJob>();

// Registering a strongly-typed document hook
builder.Services.AddDocHook<Payslip, PayslipHook>();
```

For detailed architecture and code examples, see [Architecture Guide: Hooks, Actions & Scheduler](docs/hooks-formactions-scheduler.md).

---

## REST API, ESS Mobile API & OpenAPI

FrogFramework provides auto-generated REST endpoints for every API-enabled DocType, alongside dedicated domain APIs for **Employee Self-Service (`/api/ess/*`)**, **Public Careers Portal (`/api/careers/*`)**, and **PDF Printing (`/api/print/{doctype}/{name}/pdf`)**:

```bash
# 1. Obtain an access token
TOKEN=$(curl -s -X POST -H "Content-Type: application/json" \
  -d '{"userName":"andi","password":"FrogFrame#2026"}' \
  http://localhost:5080/api/auth/login | jq -r .accessToken)

# 2. Query documents with filters and sorting
curl -H "Authorization: Bearer $TOKEN" \
  "http://localhost:5080/api/data/PurchaseRequest?filters=[[\"priority\",\"=\",\"High\"]]&sort=total&dir=desc"

# 3. Transition document workflow
curl -X POST -H "Authorization: Bearer $TOKEN" -H "If-Match: 1" \
  -H "Content-Type: application/json" -d '{}' \
  "http://localhost:5080/api/data/PurchaseRequest/PR-2026-00001/actions/Submit"
```

All errors conform to RFC 7807 `application/problem+json`.

The OpenAPI 3.0.3 specification is served at `/openapi/v1.json` (append `?doctypes=PurchaseRequest` for typed per-DocType paths and schemas), and `/api-docs` provides an interactive explorer (sign in first). See [OpenAPI Guide](docs/guides/openapi.md), [ESS Mobile API Guide](docs/guides/ess-mobile-api.md), and [Careers Portal API Guide](docs/guides/careers-portal-api.md).

---

## Documentation & Guides

Complete technical documentation, architecture blueprints, domain guides, and .NET API references are built with **DocFX**:

- **Local Preview**:
  ```powershell
  dotnet docfx --serve
  ```
  Visit `http://localhost:8080` to browse guides, architecture specs, and API documentation.
- **Guides Index**: [docs/index.md](docs/index.md)
- **Framework without the ERP & building your own application**: [docs/guides/framework-standalone.md](docs/guides/framework-standalone.md)
- **DocType & Workflow Catalog**: [docs/guides/doctype-and-workflow-catalog.md](docs/guides/doctype-and-workflow-catalog.md)
- **Payroll Formulas & Attendance Codes**: [docs/guides/payroll-formulas.md](docs/guides/payroll-formulas.md) · [docs/guides/attendance-codes.md](docs/guides/attendance-codes.md)
- **Supply Chain & Industry Settings**: [docs/guides/supply-chain.md](docs/guides/supply-chain.md)
- **Print Designer & PDF Printing**: [docs/guides/print-designer.md](docs/guides/print-designer.md) · [docs/guides/pdf-printing.md](docs/guides/pdf-printing.md)
- **Process Modeling & Mining**: [docs/guides/process-modeling.md](docs/guides/process-modeling.md)
- **AI Assistant & AI Designer**: [docs/guides/ai-assistant.md](docs/guides/ai-assistant.md) · [docs/guides/ai-designer.md](docs/guides/ai-designer.md)
- **Row Sharing & Permissions**: [docs/guides/row-sharing.md](docs/guides/row-sharing.md) · [docs/guides/roles.md](docs/guides/roles.md)
- **Project Structure Blueprint**: [docs/PROJECT_STRUCTURE.md](docs/PROJECT_STRUCTURE.md)
- **Production Readiness Checklist**: [docs/production-readiness.md](docs/production-readiness.md)
- **Security Baseline (OWASP Top 10)**: [docs/security-baseline.md](docs/security-baseline.md)
- **Observability & Alerting**: [docs/observability.md](docs/observability.md) · [docs/guides/observability-alerting.md](docs/guides/observability-alerting.md)
- **Backup & Disaster Recovery Runbook**: [docs/backup-disaster-recovery.md](docs/backup-disaster-recovery.md)
- **Frequently Asked Questions (FAQ)**: [docs/faq.md](docs/faq.md)

---

## License

FrogFramework is licensed under the [GNU Affero General Public License v3.0](https://github.com/frogframework-admin/frogframe/blob/main/LICENSE).
