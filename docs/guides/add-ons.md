# Add-ons

An add-on is a module packed in one file (`*.addon.json`): DocTypes, workflows, roles, menus, scripts, reports, print
formats and notification rules. Build the module once in the administration pages, then install the file on staging, on
production or at another customer. Page: **Administration → Metadata & Customization → Add-ons** (`/admin/addons`).

## Two levels

| Step | What it does | Who |
|---|---|---|
| **Install** | Publishes the DocTypes and workflows. They exist once for the whole installation. | People who may change metadata: a System Manager with one tenant, group administrators with several (`Platform:Administrators`). |
| **Activate** | Opens the add-on for one tenant and creates its roles, menus, scripts and reports there. | System Manager of that tenant. |

In a tenant where the add-on is not active its DocTypes are closed for everyone, administrators included: forms, lists,
API, import, reports and scripts are refused with "belongs to an add-on that is not active for this tenant".

## Make a package

1. Build the module: DocTypes, workflow, module and menu, scripts, reports. Test it.
2. **Create package**: fill in name, id (permanent, for example `asset-loans`) and version (`1.0.0`), and tick the DocTypes.
   Their scripts, reports, menus, print formats and notification rules are selected; adjust where needed.
3. Child tables, workflows, modules, menu groups and roles made here are added automatically.
4. Read the notes shown after the download. They name DocTypes the target must have, and what was left out.

Never in the file: documents, users, API keys, the "run as" user of scheduled scripts, letterheads, and notification rules
addressed to one user. **Scripts are included as written**: do not put passwords in them.

Not supported in a package: DocTypes of the application itself and custom fields added to them, webhooks, SQL widgets and
dashboards, saved query APIs, translations, auto repeats, and C# hooks. A module that needs C# code is an application, see
[Framework standalone](framework-standalone.md).

Keep the installation where you build the module as the source. An add-on cannot be installed over the DocTypes it was
made from.

## Install and activate

Choose the file. FrogFrame checks everything first and changes nothing: ownership of every DocType, links, roles, modules,
dependencies, script compiler and sandbox, SQL of report templates, menu links. The code of all scripts can be read before
installing. **Install add-ons only from someone you trust**: scripts run on your server.

After activation, scheduled scripts stay off until an administrator chooses the user they run as, and server scripts run
only when `Scripting:Enabled` is on ([Server scripts](../server-scripts.md)).

If the tenant already has a role, module or menu group with the same name, that one is used.

## Upgrade

Give the changed package a higher version and install it like the first time. All tenants where it is active are updated.

| Changed in the installation | After the upgrade |
|---|---|
| Custom fields, labels and permissions of an add-on DocType | Kept (stored as a customization, as for application DocTypes) |
| Script, menu, report, … changed in a tenant | Kept; listed in the result |
| Item deleted in a tenant | Not created again |
| Menu, script or rule switched off by an administrator | Updated, stays off |
| Workflow | **Replaced** by the add-on's version; the check warns, and the old version stays in the history |

**Repair** in a tenant puts back everything that was changed or deleted there.

Removed fields, changed permissions and removed DocTypes must be confirmed. The same version with other content and older
versions are refused. When one tenant fails (for example, an API method name is already taken there), the others are still
updated; the tenant shows the reason, and Repair completes it.

Items are recognized by a key made from their name. Renaming a script or menu between two versions therefore removes the
old item and adds a new one.

## Deactivate and remove

- **Deactivate** closes the add-on for one tenant. Documents are kept; activating again restores everything, including what
  was switched off.
- **Remove** takes it out of the installation. Possible when no tenant uses it, no other add-on needs it and no other DocType
  links to it. Its items are removed in all tenants, also changed ones; roles still held by users and modules still in use
  stay. **Documents stay in the database** and can be opened again after installing the add-on again.

## API

For build pipelines; same rights as the page. The request body of `check` and `install` is the package file.

| Call | |
|---|---|
| `GET /api/admin/addons` | Installed add-ons and their state in the caller's tenant |
| `POST /api/admin/addons/check` | Errors, warnings and changes; saves nothing |
| `POST /api/admin/addons/install?confirm=true` | Install or upgrade |
| `POST /api/admin/addons/{id}/activate?overwrite=false` | Activate, or refresh; `overwrite=true` = Repair |
| `POST /api/admin/addons/{id}/deactivate` | Deactivate |
| `DELETE /api/admin/addons/{id}` | Remove |
| `GET /api/admin/addons/{id}/package` | Download the installed package |

## Where it lives

| Part | Location |
|---|---|
| Package format, reading and fingerprints | `Framework.Core/Addons/AddonPackage.cs` |
| Check, install, activate, upgrade, remove | `Framework.Core/Addons/AddonService.cs` |
| One class per kind of item | `Framework.Core/Addons/AddonItems.cs` |
| Export | `Framework.Core/Addons/AddonExporter.cs` |
| Which DocType is open for which tenant | `AddonDirectory` (`IDocTypeAvailability`), used by `PermissionService` |
| Publishing several DocTypes at once | `MetadataRegistry.PublishBundle` |
| Tables | `frogframe_addons`, `frogframe_addon_tenants` (migration 055) |
| Example | `docs/examples/asset-loans-1.0.0.addon.json` |

Code that reads the document store directly (`IDocumentStore`) or the `reporting` views does not pass `PermissionService`
and is not covered by the activation per tenant; it still sees only its own tenant's documents.
