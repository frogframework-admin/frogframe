# Renaming a document

A document's name is its primary key. Renaming it therefore means rewriting every place that key is
stored, and `DocumentService.RenameAsync` does that in a single transaction: Link fields in parent
documents and inside child table rows, amendment chains, and the supporting tables keyed by document name.

```http
POST /api/data/{doctype}/{name}/rename
If-Match: "{version}"
Content-Type: application/json

{ "newName": "VND-0002" }
```

The response carries the renamed document, a new `ETag`, and a `Location` header with its new URL.

## Turning it on

Rename is off for every DocType until it opts in:

```jsonc
{
  "naming": { "pattern": "VND-{####}" },
  "document": { "allowRename": true }
}
```

This is deliberately opt-in rather than opt-out. A rename is not meaningfully reversible: once the new name
has left the system — in a webhook, an export, a PDF someone filed — renaming back does not un-send it.

The caller needs **both write and delete permission** on the DocType. Rename rewrites rows across the
tenant, so it asks for more than the ability to edit one document; it does not introduce a separate
permission action, so no role metadata has to change.

## What rename will refuse

| Refusal | Why |
|---|---|
| DocType has not set `allowRename` | See above |
| The document is not a draft | Submitting is what writes the name where this cannot reach it |
| The document is in the Trash | Restore it first; its name still occupies the key |
| The new name is taken, including by a trashed document | A trashed document still holds the primary key |
| The new name is the current one, or has disallowed characters | Same rule as naming: letters, numbers, space, `.`, `_`, `-`, max 64 |
| `If-Match` does not match the current version | A rename must not overwrite a concurrent edit |
| A registered `IDocumentRenameGuard` vetoes it | See the ledger below |

### Documents posted to the general ledger

`LedgerRenameGuard` refuses to rename anything the ledger has posted against, and this one is structural
rather than cautious. `Ledger.CanonicalOf` feeds both `VoucherName` and `AgainstVoucherName` into each
entry's hash, and every entry's hash is the next entry's `prev_hash`. Changing a name would invalidate the
entry carrying it **and every entry recorded after it**, so `VerifyChainAsync` would report the ledger as
tampered with — permanently, because the ledger is append-only and `deploy/sql/gl-roles.sql` revokes
`UPDATE` on `frogframe_gl_entries` from the application role in the first place.

Cancel and amend the voucher instead. Renaming before submission is unaffected.

To protect another subsystem the same way, implement `IDocumentRenameGuard` and register it.

## What rename rewrites

- **Link fields** in parent documents, and Link fields inside **child table rows** — child row order is
  preserved.
- **`amended_from`**, which holds a document name but is not a Link field, so the metadata link graph
  never sees it.
- **The naming field.** For a DocType named `field:code`, the name is also stored in that field, and the
  field is read-only after the first save. Rename carries it, because a rename that left it behind would
  leave the document contradicting its own key.
- **Supporting tables**: attachments, files, audit, assignments, bookmarks, follows, shares, tags,
  notifications, auto-repeats and communications.

Unlike the check that blocks deletes, cancelled and trashed documents **are** rewritten. The old name stops
existing, so a reference left behind becomes a dangling link — and a trashed document holding one cannot be
restored, because restore verifies that its links still resolve.

## What rename does not rewrite, on purpose

**Delivery and run logs.** `frogframe_webhook_deliveries`, `frogframe_server_script_runs` and
`frogframe_auto_repeat_runs` all store a document name but **no doctype**, so an update could only match on
the name and would silently corrupt rows belonging to a different DocType that happens to use the same one.
They are also records of what already happened: a webhook really was delivered carrying the old name, and
rewriting that would falsify the log.

**Referencing documents' versions.** Documents whose Link fields are rewritten keep their version,
`modified` and `modified_by`. Bumping them would attribute the change to whoever ran the rename and would
make every open form conflict. The trade-off: a user holding a form opened before the rename still has the
old value, and saving it fails link validation with a clear error rather than writing a dangling reference.

**Anything outside this database.** External systems that stored the old name are not updated and cannot
be. The `document.renamed` event carries `previousName` alongside the standard payload so subscribers can
follow the change themselves.

**`DynamicLink` fields**, whose target DocType lives in a sibling field, are not part of the metadata link
graph and so are not followed. If you use them to point at a renameable DocType, handle it in a
`BeforeRename`/`AfterRename` hook.

## Hooks and audit

`DocHookStage.BeforeRename` and `AfterRename` run around the transaction, with `Doc` as the renamed
document and `Previous` as it was. Events a hook emits are committed with the rename.

The audit trail moves with the document, so opening it under its new name shows its whole history. The
rename itself is recorded as a `Renamed` entry whose changes hold the old and new name, which is what keeps
the old one discoverable.

## Performance

Each Link definition pointing at the renamed DocType costs one `UPDATE` driven by a JSONB containment
predicate, which uses the GIN index on `data` where one exists. A DocType that many others link to is
proportionally more work; the rename holds a row lock on the document for the duration, so for a heavily
referenced master record prefer a quiet moment.
