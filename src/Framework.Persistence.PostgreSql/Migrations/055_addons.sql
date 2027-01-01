-- Add-ons (docs/guides/add-ons.md): installed packages, and their state per tenant.
-- DocTypes and workflows of an add-on are stored as normal metadata versions; these tables record which add-on owns them,
-- in which tenants it is active, and which scripts, menus, reports, … it created there.

CREATE TABLE IF NOT EXISTS frogframe_addons (
    id           text        PRIMARY KEY,
    version      text        NOT NULL,
    status       text        NOT NULL CHECK (status IN ('Installed', 'Installing', 'Removing')),
    hash         text        NOT NULL,
    package      jsonb       NOT NULL,
    installed_at timestamptz NOT NULL,
    updated_at   timestamptz NOT NULL,
    updated_by   text        NOT NULL
);

CREATE TABLE IF NOT EXISTS frogframe_addon_tenants (
    addon_id   text        NOT NULL REFERENCES frogframe_addons (id) ON DELETE CASCADE,
    tenant_id  text        NOT NULL,
    active     boolean     NOT NULL,
    version    text        NOT NULL,
    items      jsonb       NOT NULL DEFAULT '[]'::jsonb,
    error      text,
    updated_at timestamptz NOT NULL,
    updated_by text        NOT NULL,
    PRIMARY KEY (addon_id, tenant_id)
);
