# Release Pipeline

Releases are built and deployed by GitHub Actions:

| Workflow | Does |
|---|---|
| `ci.yml` | Every push and pull request on `main`: build, tests (in-memory and PostgreSQL), vulnerable package check. |
| `release.yml` | Version tags and manual runs: image build, image smoke test, publish to GHCR, staging, production. |
| `deploy.yml` | Deploys one image to one environment, smoke-tests it, rolls back when the smoke test fails. Called by `release.yml`, or run by hand to redeploy an image. |

## Releasing a version

```bash
git tag v1.4.0 && git push origin v1.4.0
```

1. **Image**: restore, build and the in-memory tests; `dotnet publish`; Docker image. The image is started with the real `docker-compose.yml` in Production mode with generated secrets and a fresh database, and `deploy/scripts/smoke-test.sh` checks it. Only then is it pushed to `ghcr.io/<owner>/<repo>` with the tags `1.4.0`, `1.4`, `latest` and `sha-<commit>`.
2. **Staging** (when `DEPLOY_STAGING=true`): `deploy.yml` with the `sha-<commit>` image.
3. **Production** (when `DEPLOY_PRODUCTION=true`, after staging succeeded): the same image. Deployment waits for a required reviewer to approve it in GitHub.

Update `CHANGELOG.md` before tagging (rename *Unreleased* to the version).

A manual run (Actions → Release → Run workflow) builds and publishes `sha-<commit>` and the branch name, and deploys to staging only if *Deploy the image to staging* is ticked.

## A deployment

On the host, `deploy/scripts/deploy.sh deploy <image>`:

0. checks that `docker-compose.yml` loads with the host's `.env` (`docker compose config -q`). When a release adds a required setting, the deployment stops here with the variable's name, before anything changes. Example: `FROGFRAME_APP_PASSWORD` for [Database roles](database-roles.md).
1. remembers the running image as `FROGFRAME_PREVIOUS_IMAGE` in `.env` and sets `FROGFRAME_IMAGE`;
2. `docker compose pull app migrate`;
3. `docker compose up -d --no-build`, which runs `db-backup` (snapshot), `migrate` (pending migrations) and then the app.

The runner then checks the URL with the smoke test:

1. `/health/live` and `/health/ready` answer 200 (waits up to 5 minutes);
2. `/login` answers 200, and `/api/auth/me` without a token answers 401;
3. with `SMOKE_USER` / `SMOKE_PASSWORD`: `/api/auth/login` returns a token and `/api/auth/me` works with it;
4. when configured, the [business-flow checks](#business-flow-smoke-tests): DocType CRUD, a workflow transition and
   tenant-boundary enforcement.

**Automatic rollback**: if the smoke test fails, `deploy.sh rollback` switches the app back to the previous image, the smoke test runs again, and the workflow fails with a message. Database migrations are not reversed. They are written to work with the previous release (see [Database migrations](database-migrations.md)), and the `db-backup` snapshot taken just before is available if data must be restored.

Roll back by hand on the host:

```bash
cd /srv/frogframe && bash deploy/scripts/deploy.sh rollback
```

Or deploy any earlier version: Actions → Deploy → Run workflow, with the environment and the image (for example `ghcr.io/acme/frogframe:1.3.2`).

## Setting up

### Repository (Settings → Secrets and variables → Actions → Variables)

| Variable | Value |
|---|---|
| `DEPLOY_STAGING` | `true` once the staging environment is ready |
| `DEPLOY_PRODUCTION` | `true` once the production environment is ready |

### Environments (Settings → Environments): `staging` and `production`

Same names in both:

| Kind | Name | Value |
|---|---|---|
| variable | `DEPLOY_HOST` | host name or IP for SSH |
| variable | `DEPLOY_SSH_USER` | SSH user (member of the `docker` group) |
| variable | `DEPLOY_PATH` | directory on the host, e.g. `/srv/frogframe` |
| variable | `DEPLOY_URL` | public URL, e.g. `https://erp-staging.example.com` |
| variable | `GHCR_USER` | only for private images: the user of `GHCR_TOKEN` |
| secret | `DEPLOY_SSH_KEY` | private key of a deploy key (ed25519) authorised for `DEPLOY_SSH_USER` |
| secret | `DEPLOY_KNOWN_HOSTS` | the host's line(s) from `ssh-keyscan <host>`; host keys are checked |
| secret | `GHCR_TOKEN` | only for private images: a token with `read:packages` |
| secret | `SMOKE_USER`, `SMOKE_PASSWORD` | optional: an account the smoke test signs in with (a user with no roles is enough without the business-flow checks) |
| secret | `SMOKE_OTHER_USER`, `SMOKE_OTHER_PASSWORD` | optional: an account in **another** tenant, for the tenant-boundary check |
| variable | `SMOKE_DOCTYPE`, `SMOKE_CREATE_JSON`, `SMOKE_UPDATE_JSON`, `SMOKE_CRUD_DELETE` | optional: the CRUD check ([below](#business-flow-smoke-tests)) |
| variable | `SMOKE_WORKFLOW_DOCTYPE`, `SMOKE_WORKFLOW_CREATE_JSON`, `SMOKE_WORKFLOW_ACTION`, `SMOKE_WORKFLOW_EXPECT_STATE`, `SMOKE_WORKFLOW_CLEANUP_ACTION` | optional: the workflow check |

On **production**, add *Required reviewers*: they approve each production deployment.

### Host

- Docker with the Compose plugin.
- `DEPLOY_PATH` containing a `.env` with the secrets (`cp .env.example .env`, fill it in, `chmod 600 .env`; see [Secrets](secrets.md)) and `ASPNETCORE_ENVIRONMENT=Production`.
- The workflow copies `docker-compose.yml` and `deploy/` there on every deployment and keeps `FROGFRAME_IMAGE` / `FROGFRAME_PREVIOUS_IMAGE` in `.env`.
- A reverse proxy with TLS in front of the app port (`FROGFRAME_HTTP_PORT`), and `FROGFRAME_TRUSTED_PROXY_CIDR` set.

### Images

The package `ghcr.io/<owner>/<repo>` is created by the first release. It is private when the repository is private: give hosts the `GHCR_TOKEN`, or make the package public in its settings.

## Smoke test by hand

```bash
deploy/scripts/smoke-test.sh https://erp.example.com            # health, login page, anonymous API refused
deploy/scripts/smoke-test.sh https://erp.example.com user secret # plus sign-in
```

## Business-flow smoke tests

Health checks prove the app started; these prove that its core flows work on the deployed instance, against the real
database, permissions and migrations. Each check runs only when its variables are set, so they can be turned on one at
a time. A failure triggers the automatic rollback like any other smoke-test failure.

**Use a dedicated smoke-test tenant.** The checks create documents. Create a tenant such as `smoke` at
`/platform/tenants` with one account that has the roles the checks need, and a second account in another tenant (for
example `smoke-b`) for the boundary check. Nothing in your real tenants is touched, and leftovers are easy to find.

| Check | Variables | What it verifies |
|---|---|---|
| DocType CRUD | `SMOKE_DOCTYPE`, `SMOKE_CREATE_JSON`, optional `SMOKE_UPDATE_JSON`, `SMOKE_CRUD_DELETE` (default `1`) | anonymous `GET /api/data/<DocType>` → 401; create → 201; read → 200; list with a `name` filter contains it; update with `If-Match` → 200, version raised, new values returned; the same update with the old version → 409; delete → 204, then read → 404 |
| Workflow transition | `SMOKE_WORKFLOW_DOCTYPE`, `SMOKE_WORKFLOW_CREATE_JSON`, `SMOKE_WORKFLOW_ACTION`, optional `SMOKE_WORKFLOW_EXPECT_STATE`, `SMOKE_WORKFLOW_CLEANUP_ACTION` | create → document has a `workflow_state`; an unknown action → 4xx; the action → 200 and the state changes (to the expected one); the audit trail records the transition; optional cleanup action |
| Tenant boundary | `SMOKE_OTHER_USER`, `SMOKE_OTHER_PASSWORD` (needs the CRUD check) | the second account is in another tenant; it cannot read, list, update or delete the CRUD document (403/404), also not with `X-Tenant-ID` set to the first tenant; the document is unchanged afterwards |

`{run}` in a JSON payload is replaced by a unique id per run (UTC time and process id), for name fields that must be
unique. Example for the ERP, with **Territory** (named by `territory_name`, no API delete) and **ITIncident** (workflow
`ITIncidentLifecycle`; the smoke account needs the `IT-Service-Desk` role and an employee record):

```bash
export SMOKE_DOCTYPE=Territory
export SMOKE_CREATE_JSON='{"territory_name":"Smoke {run}","is_active":true}'
export SMOKE_UPDATE_JSON='{"is_active":false}'
export SMOKE_CRUD_DELETE=0                         # Territory does not expose "delete" through the API
export SMOKE_WORKFLOW_DOCTYPE=ITIncident
export SMOKE_WORKFLOW_CREATE_JSON='{"requested_by":"<employee of the smoke account>","short_description":"Smoke test {run}","description":"Post-deployment smoke test"}'
export SMOKE_WORKFLOW_ACTION='Start work'
export SMOKE_WORKFLOW_EXPECT_STATE='In Progress'
export SMOKE_WORKFLOW_CLEANUP_ACTION=Cancel
export SMOKE_OTHER_USER=smoke-b SMOKE_OTHER_PASSWORD='…'
deploy/scripts/smoke-test.sh https://erp.example.com smoke "$SMOKE_PASSWORD"
```

Pick DocTypes whose metadata enables the needed API operations (`api.operations`: `create`, `read`, `list`,
`update`, `delete`, `action`) and fill every required field in the payloads; [OpenAPI](openapi.md) shows both per
DocType (`/api-docs`, DocType selector). Documents the API cannot delete stay in the smoke tenant: the script deletes
what it can on exit, also after a failure, and logs what it left.
