# DocType Modeling & Visual Workflow Guide

This guide covers how to design DocTypes, manage permissions, and configure state-machine workflows using the FrogFramework visual editor and compiler.

---

## 1. Creating a New DocType

System Managers can create DocTypes directly from the web portal at `/admin/metadata/new` without hand-editing raw JSON files.

### Available DocType Templates

| Template | Included Configuration | Best Suited For |
|---|---|---|
| **With Approval Workflow** | Title, Date, Description, child items, approval workflow (`Draft` → `Submitted` → `Approved`/`Rejected`), and document amending enabled. | Purchase requests, expense claims, leave requests. |
| **Simple Document** | Basic fields and standard CRUD permissions without a multi-stage approval workflow. | Master data (e.g., Customers, Vendors, Products). |
| **Blank Document** | Minimal title field; accessible exclusively to System Managers. | Custom internal tables, technical configurations. |

Once created, DocTypes are compiled, assigned an immutable schema version, and automatically categorized under their respective module in the sidebar.

---

## 2. Visual DocType Editor

Accessible at `/admin/metadata/{DocType}/editor`:
- **Drag-and-Drop Layout**: Organize fields into tabs, sections, and 1–3 responsive columns. The **LAYOUT** palette
  offers *Tab (top)*, *Tab in section*, *Section* and *Column*: click to add, or drop on a field to start the new tab,
  section or column at that field.
- **Tabs inside a section**: fields of one section can be grouped into tabs shown inside that section
  (field property `subTab`). Fields of the section without `subTab` appear above the inner tabs; only one inner tab
  is visible at a time. Inner tabs with errors get a red count badge, and after a failed save the first inner tab with
  errors is shown. In print, inner tabs are printed one after another as "Section · Tab".

  ```json
  { "name": "street", "label": "Street", "type": "Data", "section": "Address", "subTab": "Home" },
  { "name": "office_street", "label": "Street", "type": "Data", "section": "Address", "subTab": "Office" }
  ```
- **Real-Time Validation**: Field configurations and expressions are validated continuously using the same AST compiler that executes at server startup.
- **Live Preview**: Preview the interactive form as an end user before publishing changes.
- **Diff & Risk Assessment**: Before publishing, changes are categorized into:
  - **Safe**: Adding non-mandatory fields, non-breaking layout tweaks.
  - **Requires Transformation**: Renaming fields, changing types.
  - **High Risk**: Deleting fields, removing roles, narrowing permissions. High-risk changes require explicit administrator confirmation.

### Field types

| Type | Stored value | Editor (BlazorBlueprint) | Notes |
|---|---|---|---|
| `Data`, `Text`, `Email` | text | input / textarea | |
| `Int`, `Float`, `Currency` | number | numeric input | `min`, `max` |
| `Check` | true/false | checkbox | |
| `Date` | `yyyy-MM-dd` | `BbDatePicker` | |
| `Select` | text | `BbSelect` | `options` required |
| `Link` | document name | `BbCombobox` search | `linkTo`, `linkFilters`, `lookupDialog` |
| `Table` | rows | child table | `childDocType` |
| `Image` | file id | upload | PNG/JPEG/WebP/GIF, 2 MB |
| `Datetime` | UTC `yyyy-MM-ddTHH:mm:ssZ` | `BbDateTimePicker` (24 h) | Shown and entered in Asia/Jakarta (`FieldTypeSettings.DefaultTimeZone`); API input without offset is read in that zone. Reporting column type `timestamptz` |
| `Time` | `HH:mm:ss` | `BbTimeInput` | Reporting column type `time` |
| `Duration` | seconds (number) | text input: `1h 30m`, `01:30:00` or seconds | Shown as `1h 30m` |
| `Percent` | number (2 decimals) | numeric input + `%` | `min`, `max` |
| `Phone` | E.164 `+628123456789` | `tel` input | `0812…` becomes `+62812…` (`FieldTypeSettings.DefaultCountryCode`) |
| `TextEditor` | sanitized HTML | `BbRichTextEditor` (Quill) | Sanitized on the server on every write (HtmlSanitizer), again when rendered. Not usable in list/filter/search or child tables |
| `Markdown` | text | `BbMarkdownEditor` | Not usable in list/filter/search or child tables |
| `Attach` | file id | upload + download | PDF, .docx, .xlsx, CSV, text, images; 10 MB; type detected from content; downloaded with its original name |
| `Password` | encrypted (`enc:v1:…`, ASP.NET Data Protection) | password input | Never returned by reads (UI/API show `********`); empty or `********` on save keeps the stored value; masked in the audit trail; not listed, filtered, reported, imported or printed. Server code reads it with `PasswordFieldType.Reveal` |
| `DynamicLink` | document name | link search on the DocType chosen in `linkToField` | `linkToField` = a Select (options are DocType names) or Data field. Checked for existence and read permission |
| `TableMultiSelect` | list of document names | `BbMultiSelect` with search | `linkTo`. Each name is checked; stored as a JSON array (not a child table) |
| `Rating` | number 0–10, steps of 0.5 | `BbRating` | `max` = number of stars (default 5) |
| `Color` | `#rrggbb` | `BbColorPicker` | |
| `JSON` | compact JSON text | monospace textarea | Accepts a JSON string or object in the API |
| `Signature` | SVG | `BbSignature` (drawn or typed) | Only plain SVG is accepted; always displayed through `<img>` so embedded scripts cannot run |
| `Barcode` | text | input + `BbBarcode` preview | `options[0]` = format: Code128 (default), Code39, Ean13, Ean8, UpcA, Itf, Codabar, Msi. Display only (no camera scanning) |
| `Geolocation` | `lat,lng` | latitude + longitude inputs | Read-only view links to OpenStreetMap |
| `ReadOnly` | text | shown as text | Filled by `fetchFrom`, a formula, or server code |
| `HTML` | – | static block | `content`, sanitized when rendered |
| `Heading` | – | section heading | `label`, optional `content` subtitle |
| `Button` | – | button | `buttonAction` = ActionId of a form action registered for the DocType; runs on the saved document |

`HTML`, `Heading` and `Button` hold no value: anything sent for them is ignored. Child tables cannot use `TextEditor`, `Markdown`, `JSON`, `Signature`, `TableMultiSelect`, `Password` or the layout types.

---

## 3. Workflow State Machine Design

FrogFramework provides a visual state machine designer at `/admin/workflows/{Name}/editor`.

```mermaid
stateDiagram-v2
    [*] --> Draft: Creator saves document
    Draft --> Submitted: Action Submit (Employee)
    Submitted --> Approved: Action Approve (Manager or Finance)
    Submitted --> Rejected: Action Reject (Requires mandatory comment)
    Approved --> [*]: Final state (Locked)
    Rejected --> Draft: Action Amend (Generates revision e.g. -1)
```

### Key Workflow Rules
1. **Never Downgrade DocStatus**: A document cannot transition backward from locked or cancelled state directly to draft. To revise a rejected or cancelled document, use the **Amend** action, which creates a new draft version (e.g., `PR-2026-00001-1`).
2. **Mandatory Action Comments**: Actions such as "Reject" or "Cancel" require user comments before the transition is accepted.
3. **Role & Condition Guards**: Each transition specifies eligible roles and optional Boolean expressions evaluated safely by the AST interpreter (e.g., `hiring_manager == user.employee || has_role('HR-Recruitment')`).

### Permissions: Actions & Row-Level Scopes

DocType permissions (`permissions[]` in `*.doctype.json`) control **which actions** a role may perform and **which rows** are in scope:

| Action | Meaning |
|---|---|
| `read` | View the document in lists, forms, and API reads (also required before running any workflow action). |
| `create` | Insert a new **Draft** document (`DocStatus = 0`). |
| `write` | Edit an existing Draft document (or permitted fields). |
| `submit` | Submit a document (`DocStatus 0 → 1`) when the DocType uses `allowSubmit: true` without a workflow, or grant submission capability alongside workflow rules. |
| `cancel` / `amend` | Cancel a submitted document (`DocStatus 1 → 2`) or amend a cancelled/rejected document into a new draft (`-1`). |
| `delete`, `report`, `export` | Delete drafts, run reports, or export lists to Excel/CSV. |

**`create` vs. `submit`**:
- **`create`** only creates a **Draft** record (`InsertAsync`, `DocStatus = 0`).
- **`submit`** transitions a document into the approval/submitted lifecycle (`RunActionAsync`). When a **workflow** is attached, transitions are governed by `WorkflowEngine` (role + `condition` + `read` scope); when **no workflow** is attached (`allowSubmit: true`), `RunActionAsync` explicitly demands the `submit` permission.

**Row-level `scope` values** (`Permissions.ScopeFor`):
- `"all"` — Every document of this DocType in the tenant.
- `"owner"` — Only documents where `doc.Owner == user.Id` (the creator).
- `"match:<doc_field>=<user_attr>"` — Only documents where `<doc_field>` equals the user's `<user_attr>` claim (fail-closed: if the user lacks that attribute, no rows match). Examples:
  - `match:hiring_manager=employee` → Matches when the document's `hiring_manager` field equals `user.employee` (the logged-in user's linked Employee ID).
  - `match:unit_head=employee` → Matches when `unit_head` equals `user.employee`.
  - `match:organization_unit=department` → Matches when `organization_unit` equals `user.department`.

When a role has multiple permission rules for the same action, their scopes are combined with **OR** (`RowScope.AnyOf`).

### Values hidden until a moment (`hiddenWhen`)

`permLevel` hides a field by role. When it depends on the document who may see a value, give the field `hiddenWhen`:

```json
{ "name": "rating", "type": "Select", "hiddenWhen": "!empty(user.employee) && employee == user.employee && !(workflow_state in ['Completed', 'Cancelled'])" }
```

- The server leaves the value out of everything this reader opens: form, list, export, report, print, API and history. An expression that fails hides the value.
- In a child DocType, `parent.x` is a field of the document. Use it for single columns of a table.
- Such a reader cannot change the value. Saving keeps what is stored, also in the rows of a table (rows are matched by the first column the reader sees).
- For users who see only part of the rows, a list filtered on such a field leaves out the documents where it is hidden, so the filter does not give it away.
- `visibleWhen` only hides the input on the form; it does not protect the value. Use both to avoid an empty input.
- Row-level SQL (dashboards, report views, webhooks) does not evaluate `hiddenWhen`: do not give those to the readers in question.

### Workflow Execution & Designer Algorithm

At runtime, **available actions** and **transitions** follow this exact pipeline (`WorkflowEngine` & `DocumentService.RunActionAsync`):

1. **Resolve current state** (`WorkflowEngine.CurrentState`):
   - Uses `doc.WorkflowState`; if null and `doc.DocStatus == Draft`, falls back to `workflow.InitialState`.
2. **Filter available transitions** (`WorkflowEngine.Available`):
   - A transition `t` is available to `user` if and only if:
     1. `t.From == currentState`
     2. `t.AllowedRoles` contains at least one role held by `user`
     3. `t.Condition` evaluates to `true` (evaluated against document fields, `owner`, and `user.id` / `user.employee` / `user.department`).
3. **Execute transition** (`DocumentService.RunActionAsync`):
   - Verifies `read` permission and row scope (`LoadInScopeAsync`), plus optimistic concurrency (`expectedVersion`).
   - Finds the matching transition in `Available(...)` (or throws `PermissionDeniedException`).
   - Enforces `requireComment` if set on the transition.
   - Runs `BeforeTransition` hooks, updates `WorkflowState = t.To`, `DocStatus = States[t.To].DocStatus`, and `WorkflowVersion`.
   - If `DocStatus` changes from `Draft (0)` to `Submitted (1)`, runs `BeforeValidate` hooks, the full validation pipeline, and `IBeforeSubmit` handlers.
   - Commits the updated document, audit log entry, and outbox event atomically in one `UnitOfWork`.
4. **Designer graph checks** (`WorkflowGraph.Warnings`):
   - Uses BFS from `InitialState` (`Reachable`) to flag **Unreachable** states, **StuckDraft** states (`DocStatus == 0` with no outgoing transition), **NoRoles** transitions, and **Duplicate** `(From, Action)` pairs.

---

### Database indexes

On PostgreSQL, fields used in `listView.filters`, `listView.defaultSort` and `listView.searchFields` are indexed automatically. For queries that the list view does not describe, such as a hook that looks up by two fields together, declare extra indexes in the DocType file:

```json
"indexes": [
  { "fields": ["employee", "work_date"] },
  { "fields": ["materialized_path"], "prefix": true }
]
```

- Each index covers 1 to 4 fields in order, after the tenant. Put fields compared with `=` first and a range or sort field last. `["employee", "work_date"]` serves `employee = …`, `employee = … and work_date = …`, and `employee = … and work_date between … and …` sorted by `work_date`.
- `prefix: true`: the last field must be a text field. It is then indexed for the `startswith` filter (case-sensitive prefix, e.g. every organization unit under `/HQ/FIN/`). `like` means "contains" and does not use it.
- Indexes are built in the background with `CREATE INDEX CONCURRENTLY` at startup and after each publish, and dropped when removed from the file. Child tables cannot have indexes.
- Only developers can change `indexes` (in the file); administrators cannot add them from the UI.

## 4. Customizing Application DocTypes (Custom Field / Property Setter)

A DocType that ships with the application (a `*.doctype.json` file under `Metadata/`) is **application-owned**. When an administrator changes it in the DocType Editor (or through the JSON tab, the metadata API, the AI designer, or by linking a workflow), FrogFrame does not publish a new base version. It stores only the difference as a **customization** and applies it on top of the base:

```
effective = base (file, or the stored base version) + customization → compile
```

When the developers deploy a newer file, the new base is used and the customization is applied again, so administrators' work is kept.

| Administrators can | Only developers can (in the file) |
|---|---|
| Add fields. Their names must start with `custom_` so they never clash with fields added later by the developers | Remove an application field, or change its `name`, `type`, `linkTo`, `childDocType`, `compute`, `fetchFrom` |
| Change label, description, tab/section/column, required/visible/read-only rules, default, options, min/max, list and filter settings, permission level, link filters of application fields | Change DocType `name`, `naming`, `storage`, `document` (submit/cancel), `isChild`, `isSingle`, `module`, `api`, `indexes`, data migrations |
| Re-order fields | |
| Change DocType `title`, `description`, `listView`, `permissions`, `printFormat`, `rules`, `hooks`, `import`, `allowAutoRepeat`, linked `workflow` | |

Storage: table `frogframe_customizations` (migration `033_customizations.sql`); every save is a new version, so the history is kept. **Reset to application default** in the editor removes the customization (values of custom fields stay in the documents and reappear if the same field is added again).

After a deploy, parts that no longer fit (for example an override of a field the developers removed) are skipped and listed as warnings in the editor. A customization that no longer compiles at all (for example a custom formula that uses a removed field) is switched off for that DocType instead of stopping the application.

DocTypes created in the UI (no file) are not affected: they keep normal versions, and new fields need no prefix.

Customizations apply to the whole installation: metadata is shared by all tenants.
