-- Administrative changes (users, roles, menus, API keys, tenants) made in the administration pages.
-- Append-only: the restricted runtime role may insert and read, never update or delete (AppRoleProvisioner.AppendOnlyTables).
CREATE TABLE IF NOT EXISTS frogframe_admin_audit (
    id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    at timestamptz NOT NULL,
    actor_id text NOT NULL,
    actor_name text NOT NULL DEFAULT '',
    area text NOT NULL,
    action text NOT NULL,
    target text NOT NULL,
    detail text,
    href text
);

CREATE INDEX IF NOT EXISTS ix_admin_audit_tenant_at ON frogframe_admin_audit (tenant_id, at DESC);
