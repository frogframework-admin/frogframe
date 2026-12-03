# FrogFramework — Metadata-Driven .NET Business Application Framework

<p align="center">
  <img src="docs/images/widget-builder-preview.jpg" alt="FrogFramework UI & Analytics Widget Builder" width="100%" />
</p>

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License: AGPL-3.0](https://img.shields.io/badge/License-AGPL_3.0-blue.svg)](https://github.com/frogframework-admin/frogframe/blob/main/LICENSE)
[![Build & Test](https://img.shields.io/badge/Tests-399%20Passing-brightgreen.svg)]()
[![Documentation](https://img.shields.io/badge/Docs-DocFX-informational.svg)](docs/index.md)
[![Open in GitHub Codespaces](https://github.com/codespaces/badge.svg)](https://codespaces.new/frogframework-admin/frogframe)

**FrogFramework** is an extensible, metadata-driven business application framework built on **.NET 10**, **ASP.NET Core**, **Blazor Server (Interactive)**, and **[Blazor Blueprint UI](https://blazorblueprintui.com)** (shadcn/ui-styled components for Blazor).

Engineered around **The "Two Worlds" Architecture**, FrogFramework establishes a strict separation of concerns between **World 1 (OLTP operational workflows)** and **World 2 (OLAP analytical reporting)**:
- **World 1 (OLTP)** guarantees single-document transactional agility, optimistic concurrency, dynamic schema validation, and atomic multi-step mutations.
- **World 2 (OLAP)** offloads heavy historical aggregations, interactive SVG dashboards, and large spreadsheet exports to dedicated read replicas (`frogframe_ro`) with zero contention on primary operational tables.

Storage can be seamlessly toggled via configuration: **in-memory** (for development, demos, and testing) or **PostgreSQL** (production-grade persistence with advisory locks, partial expression indexes, and analytical read replicas). Both backends pass the same test suites.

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
   - Preserved as the frozen single source of truth in `frogframe_documents`.
   - Optimized for single-document reads/writes, atomic validations, optimistic locking (`version = @expected`), and dynamic metadata-driven lifecycle hooks.
   - Analytical reporting queries are never permitted to lock or degrade operational tables.
2. **World 2 (OLAP Analytical Layer)**:
   - Real-time projections and `reporting.<doctype>` views populated via the transactional outbox (`occurredAt`, document snapshot, and `version`).
   - Read-replica offloading: queries execute through a dedicated read-only database user (`frogframe_ro`) in `READ ONLY` transactions with strict execution timeouts.
   - Powers interactive SVG dashboards, cross-DocType aggregation facts, and heavy OpenXML exports without transactional contention.

For deep-dive architectural specifications, benchmarks, and indexing strategies, see the [Analytical Engine (World 2 OLAP) Guide](docs/guides/analytics-engine.md) and [Project Structure Reference](docs/PROJECT_STRUCTURE.md).

---

## Current Status (v19)

### Completed and Verified
- **Data Import**: Multi-step Excel/CSV import engine with validation simulations and failure reporting.
- **Reporting Engine**: OpenXML template generation for Excel and Word documents (`.xlsx`, `.docx`) without external third-party dependencies.
- **API Extensibility**: Integration API Keys, custom `IApiMethod` endpoints, and Saved Query APIs.
- **Master Roles & Permissions**: Single-source-of-truth master roles, strict tenant isolation, and field-level permission hierarchies (`permLevel`).
- **Module Hierarchies**: Mandatory module categorization per DocType with uppercase immutable module codes and navigation menus.
- **Global Search**: Unified Awesomebar (`Ctrl+K` / `Alt+Q`) indexing DocTypes, pages, actions, and modules.
- **Security & Reliability**: Startup metadata audits, orphan file cleanup, and PostgreSQL advisory locking for distributed cron jobs.

### In Progress & Planned Roadmap
- Static link filters from metadata (e.g., leaf accounts only in General Ledger).
- Singleton DocType per tenant for application-wide settings.
- Separation of database migration owner role from runtime application role.
- Excel/CSV import upsert modes (Update and Add-or-Update).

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
- starts PostgreSQL, SeaweedFS and the app with Docker Compose in demo mode (sample data, and demo accounts listed on the login page, password `FrogFrame#2026`);
- waits until the app is ready.

The first run takes a few minutes. Then open port `5080` in the **Ports** tab. Other commands: `scripts/codespaces-demo.sh logs`, `down` (stop), `reset` (stop and delete the demo data). The same script works on any machine with Docker and the .NET 10 SDK.

### Prerequisites (For Local Setup)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (v10.0.100 or later).
- [Docker & Docker Compose](https://www.docker.com/) (optional, for PostgreSQL mode).

### Running Locally (In-Memory Mode)

```bash
# Run the host ERP application (opens on http://localhost:5080)
dotnet run --project src/Apps.Erp

# Run the automated test suite
dotnet run --project tests/Framework.Tests
```

Demo seed data is generated automatically upon startup. Seeding executes through the standard `DocumentService` pipeline, ensuring that validations and workflows are verified during application boot.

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

Going live: set `ASPNETCORE_ENVIRONMENT=Production` in `.env`. Demo mode is always on in Development and off elsewhere, so the demo accounts disappear from the login page and are no longer seeded; if `FROGFRAME_DEMO_SEED_DATA` or `FROGFRAME_DEMO_SHOW_ACCOUNTS` is still `true`, the application refuses to start. It also refuses to start while a secret in `.env` is still a `change-me` placeholder, a repository default or too short; see [Secrets](docs/guides/secrets.md).

`docker compose up` first takes a snapshot of an existing database (`db-backup`), applies migrations once (`migrate`), and only then starts the app; see [Database migrations](docs/guides/database-migrations.md).

Outside the Development environment the application refuses to start unless `App:PublicBaseUrl` is an absolute URL, `AllowedHosts` lists explicit host names (not `*`), and demo mode is off (or explicitly allowed for a dedicated demo server with its own password). See [Deployment checks](docs/guides/deployment-checks.md).

---

## Architecture & Subsystems

FrogFramework is divided into four cleanly decoupled projects:

```text
FrogFramework/
├── src/
│   ├── Framework.Core/               # Pure domain & metadata compiler (no web dependencies)
│   ├── Framework.Scripting/          # Sandboxed C# Roslyn server & client scripting
│   ├── Framework.Persistence.PostgreSql/ # Production storage, index sync & analytics
│   ├── Framework.Web/                # Blazor UI, Identity, REST endpoints & Adapters
│   └── Apps.Erp/                     # Enterprise ERP host (146 DocTypes & 8 Workflows)
├── tests/
│   └── Framework.Tests/              # Unit, integration, and benchmark test suite
└── docs/                             # Technical documentation & guides (DocFX)
```

### 1. Pure Domain Engine (`Framework.Core`)
- **Expressions Engine**: Custom lexer, AST parser, and sandboxed interpreter with resource limits and an allowlist of built-in functions (`empty`, `len`, `sum`, `round`, `abs`, `coalesce`, `today`, `has_role`).
- **Metadata Compiler**: Strongly-typed definitions for DocTypes, fields, permissions, list views, and workflows. Performs topological sorting on computed fields to detect circular dependencies.
- **Document Service**: The unified, canonical save pipeline: authorize → load & verify version → normalize → reject mass assignment → run hooks → compute formula fields → validate rules → commit atomically (document + audit + outbox).
- **Security**: Granular permission resolution (`all`, `owner`, `match:field=attribute`) and multi-tenant scoping.

### 2. UI System (`Framework.Web`)
Built using Blazor Blueprint components styled with OKLCH theme variables:
- Dynamic schema-driven document form rendering (`BbTabs`, `BbCard`, `BbField`, `BbInput`, `BbSelect`, `BbCombobox`).
- Server-side searchable Link dropdowns.
- Real-time workflow state badges and status stamp components.
- Generic organizational tree visualizations (`OrgTree`).

### 3. The "Two Worlds" Persistence & Analytics (`Framework.Persistence.PostgreSql`)
- **World 1 (OLTP Operational Store)**: Unified `frogframe_documents` JSONB store with optimistic concurrency checks (`version = @expected`) and sub-millisecond atomic transactions.
- **World 2 (OLAP Analytical Layer)**: Dynamic `reporting.<doctype>` views and projection facts queried via `frogframe_ro` read replica connections.
- **Transactional Outbox**: Guaranteed at-least-once event delivery bridging World 1 mutations to World 2 analytical projections.
- **Metadata Index Synchronizer**: Automatically creates and drops B-tree, partial, and GIN trigram indexes based on `listView` configurations concurrently.

---

## Authentication & User Accounts

Authentication is powered by **ASP.NET Core Identity** (cookie-based for browsers, Bearer tokens for REST APIs). Claims map immutably to `UserContext`:

| Claim Type | Content | `UserContext` Property |
|---|---|---|
| `nameidentifier` | Unique Account ID | `Id` (Document owner) |
| `frogframe:tenant` | Tenant ID | `TenantId` |
| `frogframe:full_name` | Full Name | `FullName` |
| `role` | Assigned Roles | `Roles` |
| `frogframe:department` | Department Code | `Attributes["department"]` |
| `frogframe:employee` | Linked Employee ID | `Attributes["employee"]` |

ERP permissions use granular roles per module (for example `Finance-Payable`, `HR-Time-Attendance`); the former broad roles (`HR`, `Finance`, `Sales`, …) are role groups that grant all of their roles. See [Roles](docs/guides/roles.md).

Claims missing a tenant are rejected immediately (fail-closed). Accounts lock automatically for 15 minutes after 5 consecutive failed attempts.

**Two-factor authentication and single sign-on** (see [docs/guides/two-factor-and-sso.md](docs/guides/two-factor-and-sso.md)):

- Users can turn on authenticator-app codes (QR enrolment, ten one-time recovery codes) from the profile menu → **Two-factor**. `Security:TwoFactor:RequiredForRoles` makes it mandatory for chosen roles; administrators can reset it for a lost phone.
- `POST /api/auth/login` accepts `twoFactorCode` or `twoFactorRecoveryCode` for accounts with 2FA.
- "Continue with Google" / "Continue with Microsoft" (Entra ID, one directory) appear on the login page when `Authentication:Google:*` / `Authentication:Microsoft:*` are set. SSO signs in existing accounts matched by verified e-mail; it never creates accounts or changes roles.

---

## SQL Dashboards & Saved Query APIs

FrogFramework allows administrators to build live dashboards and publish read-only SQL queries as secure REST endpoints:

- **Isolated Read-Only User**: Analytical queries execute under a dedicated `frogframe_ro` role with restricted privileges and per-connection session isolation.
- **Visual Chart Widgets**: Bar, Line, Pie, Doughnut, Single Value KPI, and Data Grid widgets rendered using lightweight, pure SVG.
- **Saved Query APIs**: Published at `/api/query/{slug}` with strict parameter allowlists, CSV/JSON outputs, and response caching.

```bash
# Querying a published SQL endpoint
curl -H "Authorization: ApiKey dfk_k1a2b3....<secret>" \
     "http://localhost:5080/api/query/procurement-by-dept?Dept=IT"
```

---

## Extensibility: Hooks, Form Actions & Scheduler

Extend business logic cleanly without monkey-patching:

1. **Document Lifecycle Hooks**: Implement `IDocumentHook` for stages such as `BeforeValidate`, `BeforeSave`, `AfterSave`, `BeforeSubmit`, `BeforeDelete`, etc.
2. **Custom Form Actions**: Register toolbar actions using `IFormAction<TDoc>`.
3. **Background Scheduler**: Register periodic jobs using `AddScheduledJob<TJob>()`, guaranteed to run with distributed advisory locks across nodes.

```csharp
// Example: Registering a periodic background sync job
builder.Services.AddScheduledJob<DailySyncJob>();

// Example: Registering a custom lifecycle hook
builder.Services.AddDocHook<PurchaseRequest, PurchaseRequestApprovalHook>();
```

For detailed architecture and code examples, see [Architecture Guide: Hooks, Actions & Scheduler](docs/hooks-formactions-scheduler.md).

---

## REST API Overview

FrogFramework provides auto-generated REST endpoints for every API-enabled DocType:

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

The OpenAPI 3.0.3 description is at `/openapi/v1.json` (add `?doctypes=PurchaseRequest` for typed paths and schemas),
and `/api-docs` is an interactive explorer to try the endpoints (sign in first). See [docs/guides/openapi.md](docs/guides/openapi.md).

---

## Documentation & Website

The complete technical documentation, architecture specifications, and .NET API references are built with **DocFX**:

- **Local Preview**:
  ```powershell
  dotnet docfx --serve
  ```
  Visit `http://localhost:8080` to browse guides, architecture blueprints, and API documentation.
- **Guides Index**: [docs/index.md](docs/index.md)
- **Frequently Asked Questions (FAQ)**: [docs/faq.md](docs/faq.md)
- **Project Structure Blueprint**: [docs/PROJECT_STRUCTURE.md](docs/PROJECT_STRUCTURE.md)
- **Security Baseline (OWASP Top 10)**: [docs/security-baseline.md](docs/security-baseline.md)
- **Observability Guide**: [docs/observability.md](docs/observability.md)
- **Alerting & Reference Dashboard**: [docs/guides/observability-alerting.md](docs/guides/observability-alerting.md)
- **Backup & Disaster Recovery Runbook**: [docs/backup-disaster-recovery.md](docs/backup-disaster-recovery.md)

---

## License

FrogFramework is licensed under the [GNU Affero General Public License v3.0](https://github.com/frogframework-admin/frogframe/blob/main/LICENSE).
