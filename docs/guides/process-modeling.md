# Process Modeling (BPMN)

**Process Model** documents describe how work gets done end to end: who does what (lanes), in which order
(sequence flows), where decisions are made (gateways), which IT system is used and which FrogFrame document each
step creates. It is the first step towards a process management suite in the style of SAP Signavio Process Manager:
a process repository with a designer, modeling checks, review and publishing, revisions and BPMN 2.0 export.

A process model is different from a [workflow](visual-workflow-editor.md): a workflow is the state machine of one
DocType (Draft → Approved), while a process model can span many people, departments, systems and documents.

## Where to find it

- **Everyone**: *Core › Business Processes › Process Hub* (`/processes`), the published processes (see below).
- **Modelers and owners**: *Process Models* (`/app/ProcessModel`, all states), *Process Dictionary*, and for owners
  *Modeling Conventions*. The model list has a tree view on *Parent process*, so processes can be organised by level
  (L1 value chain → L2 process group → L3 process → L4 activity).

## Roles

| Role | Can |
|---|---|
| `BPM-Process-Modeler` | Create process models, draw them in the designer, submit them for review. |
| `BPM-Process-Owner` | Everything a modeler can, plus change a model in review, return it, publish, retire and amend. |
| `Employee` | Read process models (all states) and the diagram; download BPMN. |
| `System Manager` | Everything. |

## Life cycle

Workflow `ProcessModelReview`:

| From | Action | To | Who |
|---|---|---|---|
| Draft | Submit for review | In Review | Modeler, Owner |
| Draft | Publish | Published | Owner |
| In Review | Return to modeler (comment required) | Draft | Owner |
| In Review | Publish | Published | Owner |
| Published | Retire (comment required) | Retired | Owner |

- A model with **modeling errors** cannot be submitted for review or published. Warnings do not block.
- While a model is **In Review**, only a process owner can change its diagram.
- **Published** models are locked. *Published on* and *Published by* are stamped.
- To revise a published model: *Retire* it with a comment, then *Amend*. The copy (e.g. `P2P-01-1`) starts in Draft
  as the next **revision** with the same diagram; *Amended from* links it to the previous revision.

## The designer

Open a model and click **Open designer** (or go to `/process-models/{name}/designer`). New models start from a
template: one lane with *Start → First task → End*.

| Action | How |
|---|---|
| Add a step | Pick a shape in the toolbar (Start, Task, Sub-process, XOR, AND, End), then double-click inside a lane. **Add** places the shape to the right of the selected step and connects it. |
| Move a step | Drag it. Dropping it in another lane changes who does it. Arrow keys move the selected step (Shift = larger steps). |
| Connect | Drag the dot on a step's right edge onto another step. Flows into a start event, out of an end event, loops on one step and duplicates are refused. |
| Edit | Click a step, a flow or a lane title. The inspector shows name, shape, task type, lane, IT system, linked FrogFrame document and documentation; or the flow label (condition); or the lane name and order. |
| Lanes | **Add lane**; select a lane title to rename it, move it up or down, or delete it (only when empty). |
| Undo / delete | Ctrl+Z (up to 50 steps); Delete removes the selected step or flow. |
| Auto layout | Arranges the steps left to right along the flow, each in its own lane. |
| Save | Saves the diagram to the document. **Discard** reloads the saved version. |

The canvas reuses the pointer handling of the workflow editor (`frogframe.wfCanvas` in `desk.js`).

### Shapes

| Shape | Meaning |
|---|---|
| Thin green circle | Start event: where the process begins (a trigger). |
| Rounded box | Task. Task type *User* (a person in a system), *System* (automatic), *Manual* (no system). |
| Rounded box with + | Sub-process (detailed in another process model). |
| Diamond with X | Exclusive gateway (XOR): exactly one branch, chosen by a condition. Label every outgoing flow. |
| Diamond with + | Parallel gateway (AND): all branches run; a second AND gateway joins them. |
| Thick red circle | End event: an outcome of the process. |

## Modeling checks

Shown in the designer and on the form, with the culprit highlighted (dashed outline) on the canvas.

Errors (block review and publishing):
- no lane, no start event or no end event;
- a step with no way in (except start events) or no way out (except end events);
- a flow into a start event or out of an end event;
- a task or sub-process without a name;
- a step outside every lane, an unknown shape, a missing or duplicate id, or a flow to a step that does not exist.

Warnings:
- a step that cannot be reached from a start event;
- a gateway that neither splits nor joins the flow;
- a branch out of an exclusive (XOR) gateway without a condition label;
- an empty or unnamed lane.

The counts are kept on the document (*Lanes*, *Steps*, *Modeling errors*, *Modeling warnings*, tab *Revision*), so
the list and reports can filter on them.

## BPMN 2.0 export

**BPMN 2.0** (form panel and designer) downloads `<code>_<name>_rev<n>.bpmn`: one pool with the lanes, start and end
events, `userTask` / `serviceTask` / `manualTask` / `task`, `callActivity` for sub-processes, exclusive and parallel
gateways, sequence flows with their labels, and diagram interchange (shapes and edges with waypoints). It opens in
BPMN tools such as SAP Signavio Process Manager, Camunda Modeler and bpmn.io. IT system and linked DocType are written
to each step's documentation.

## Process dictionary

*Core › Business Processes › Process Dictionary* (`/app/ProcessDictionaryEntry`, numbered `PDE-00001`…). The shared
vocabulary of all models, as in Signavio's dictionary: define a name once, reuse it everywhere, see where it is used.

| Type | Used on | Example |
|---|---|---|
| Role, Organization unit | Lanes (who does the work) | Buyer, Finance department |
| IT system | Steps | FrogFrame ERP, Email |
| Business object | Steps | Purchase order (*FrogFrame DocType* `PurchaseOrder`) |
| Risk, Control | Steps | Duplicate payment; Four-eyes approval |

- In the designer, a lane picks its **Dictionary entry** (the lane takes the entry's name); a step picks any number
  of **Dictionary references**. Inactive entries are not offered for new use.
- One name per type (case-insensitive). *FrogFrame DocType* must be an existing DocType.
- The entry's form shows **Used in process models**. An entry still used cannot be deleted: deactivate it instead.
  Models that use an inactive entry, or a name that is no longer in the dictionary, get a warning.
- Modelers may add and edit entries; process owners may also delete them; employees read them.

## Modeling conventions

*Core › Business Processes › Modeling Conventions* (`/app/ProcessModelingSettings`, process owners). Each rule
switched on is checked in the designer, on the form and before review and publishing:

| Setting | Effect |
|---|---|
| Every task has a task type | Error on tasks without user / system / manual. |
| Every user or system task names its IT system | Error unless the task has *IT system* text or references an IT system entry. Manual tasks are exempt. |
| Every task and sub-process is documented | Error on empty documentation. |
| Every lane is a role or organization unit from the dictionary | Error on lanes without a dictionary entry. |
| Every branch out of an XOR decision is labeled | The unlabeled-branch warning becomes an error. |
| Start and end events are named | Error on unnamed events. |
| Maximum steps per model | Warning above the limit (0 = none): split into sub-processes. |

The designer header shows *Conventions on* when any rule is active. Changing a rule does not touch saved models; their
counts are refreshed the next time they are saved.

## Pictures (SVG, PNG)

**SVG** and **PNG** (form panel and designer) download the diagram with a title band (name, code, revision, state).
SVG is built on the server (`ProcessGraph.ToSvg`, plain colours, no CSS variables) and opens in any browser or
office tool; PNG is the same picture drawn at 2× in the browser (`frogframe.downloadSvgAsPng` in `desk.js`).

## Process Hub

The read-only portal of published processes for every employee, like Signavio's Process Collaboration Hub. Only the
**Published** revision of each process is shown; drafts, models in review and retired revisions are not.

| Page | What it shows |
|---|---|
| `/processes` | All published processes as a hierarchy (by parent process), or as cards when searching or filtering. Search matches the name, code, purpose **and the diagram**: step names, lanes, decision labels, IT systems, linked DocTypes and dictionary terms (kept in the hidden `search_text` field on save). Filters: category, level, *Only processes I own*. |
| `/processes/{code}` | One process by its **code**, so links keep working when a new revision is published. Breadcrumb to the parent, the diagram (click a step), the step's details (who, system, document, dictionary terms, documentation, next steps), an *At a glance* summary, the **Who does what** table in flow order, and the processes that detail it. Downloads PNG, SVG, BPMN; *Discuss* opens the model's form (comments and history). |
| `/processes/glossary` | Active dictionary entries by type, with the published processes that use each one. Steps link to their terms here. |

The form of a published model has a **Process Hub** button. The hub reads with the user's own permissions.

### Sub-process links

A sub-process step can name the process that details it (*Detailed in process*, a process **code**). In the hub the
step links to the published revision of that process; in BPMN the `callActivity` gets `calledElement="Process_<code>"`.
Parent links (*Parent process*) point at a document; the hub resolves them to the parent's code, so a child stays
under its parent after the parent is revised.

## Process mining

*Core › Business Processes › Process Mining* (`/process-mining`, process owners, modelers and system managers).
It shows how work really flows, from the history FrogFrame already keeps for every document.

### Event log

- **Case** = one document of the chosen DocType. Only documents the user may read are included (row permissions
  apply), and the user needs *report* permission on the DocType. At most 5,000 cases (most recently changed first)
  and 200,000 events; a warning says when the limit was reached.
- **Activities** come from the audit trail (`AuditEventLog.FromAudit`): creation → `Created`; each workflow
  transition → the **state reached** (e.g. `Approved`); submit / cancel without a workflow → `Submitted` /
  `Cancelled`; amend → `Amended`; and, when a **status field** is chosen, each new value of that Select field. Edits,
  comments, prints and deletions are not activities.
- **Period**: cases that *started* in the last 30 / 90 / 365 days, or all. Each case keeps its whole history.
- A case is **completed** when its last activity locks or cancels the document (workflow states with document
  status 1 or 2; otherwise `Submitted` / `Cancelled`).
- **Event log (CSV)** downloads `case_id,activity,timestamp` (UTC) for Celonis, Disco, ProM or pm4py. Values that
  a spreadsheet would run as a formula are neutralised.

### What it shows

| Part | Meaning |
|---|---|
| Cases, completed, throughput | Median and P90 time from the first to the last event of completed cases. |
| Process map | One box per activity (cases, and events when repeated); one arrow per "A was directly followed by B". Thicker = more often. *Waiting time* labels and colours arrows by the median time between the two activities. Start activities have a green border, end activities a red one. |
| Bottlenecks | Directly-follows pairs ranked by total waiting time (median × times), with P90. |
| Rework | Activities repeated within a case (e.g. sent back and resubmitted). |
| Variants | Distinct paths, most frequent first, with share, median time and example documents (links). |

### Conformance with a process model

Pick a published process in *Compare with process*, or click **Analyze** on a process page in the hub. In the
designer, give the steps that happen in FrogFrame a *FrogFrame document* and an **Activity (process mining)**: the
workflow state reached, `Created`, `Submitted`, `Cancelled`, `Amended`, or a status value.

From the model, the steps with an activity give directly-follows rules: activity A may be followed by B when the model
leads from A's step to B's step through steps without an activity, events and gateways (so XOR and AND branches are
followed). A case **follows the model** when it starts with a modeled start and every next activity is allowed. Cases
still in progress are not deviations. The result shows the share of conforming cases, each kind of deviation
(unexpected start, unexpected step A → B) with example documents, activities that happen but are not modeled, and
modeled steps that never happened. On the map, arrows the model does not allow are dashed red and unmodeled
activities dashed.

### Storage and performance

`IAuditLogReader` (implemented by the in-memory and PostgreSQL document stores) reads the audit of many documents in
one query; migration `046_audit_doctype_time.sql` adds the index `ix_audit_doctype_at (tenant_id, doctype, at)`. On
a very large `frogframe_audit` table, create it `CONCURRENTLY` by hand before upgrading. The analysis runs on demand
and is not stored.

## Storage

The diagram is JSON in the hidden `diagram` field (type JSON, at most 100,000 characters):

```json
{
  "lanes": [{ "id": "req", "name": "Requester", "ref": "PDE-00001" }],
  "nodes": [
    { "id": "s", "kind": "start", "name": "Need identified", "lane": "req", "x": 70, "y": 50 },
    { "id": "t1", "kind": "task", "name": "Create purchase request", "lane": "req", "taskType": "user",
      "docType": "PurchaseRequest", "refs": ["PDE-00002", "PDE-00003"], "x": 230, "y": 40 }
  ],
  "flows": [{ "id": "f1", "from": "s", "to": "t1" }]
}
```

`kind` is one of `start`, `end`, `task`, `subprocess`, `exclusive`, `parallel`. Positions are the top-left corner in
diagram units; each lane is a 150-unit band. `ref` / `refs` are process dictionary entry names; the hook copies
them to the hidden `dictionary_refs` field as `|PDE-00001|PDE-00002|` for where-used lookups. A sub-process node
may carry `"process": "P2P-03"` (the linked process code); a step done in FrogFrame may carry `"activity": "Approved"`
for process mining. The model, the checks, the edits and the BPMN export are pure functions
in `Framework.Core/Metadata/ProcessGraph.cs` (like `WorkflowGraph`), covered by `tests/Framework.Tests/ProcessModelTests.cs`, `ProcessDictionaryTests.cs`, `ProcessHubTests.cs` and
`ProcessMiningTests.cs`.

## Code map

| Part | File |
|---|---|
| Model, checks, edits, layout, BPMN export | `src/Framework.Core/Metadata/ProcessGraph.cs` |
| Conventions, dictionary references | `src/Framework.Core/Metadata/ProcessConventions.cs` |
| SVG picture | `src/Framework.Core/Metadata/ProcessSvg.cs` |
| Reading order, search text, sub-process links | `src/Framework.Core/Metadata/ProcessReading.cs` |
| Process Hub service (list, tree, by code, glossary) | `src/Apps.Erp/Processes/ProcessHubService.cs` |
| Process Hub pages | `src/Apps.Erp/Components/Pages/ProcessHub.razor`, `ProcessView.razor`, `ProcessGlossary.razor` |
| Mining analysis (variants, map, waits, rework, conformance, CSV) | `src/Framework.Core/Mining/ProcessMining.cs` |
| Event log from the audit trail, `IAuditLogReader` | `src/Framework.Core/Mining/AuditEventLog.cs` (+ both document stores, migration 046) |
| Mining service and page | `src/Apps.Erp/Processes/ProcessMiningService.cs`, `Components/Pages/ProcessMiningPage.razor`, `Components/Process/MiningMap.razor` |
| Dictionary and settings DocTypes | `ProcessDictionaryEntry.doctype.json`, `ProcessModelingSettings.doctype.json` |
| Conventions loader, dictionary rules | `src/Apps.Erp/Hooks/ProcessDictionaryHooks.cs` |
| Where-used panel | `src/Apps.Erp/Components/Process/ProcessDictionaryUsagePanel.razor` |
| DocType and workflow | `src/Apps.Erp/Metadata/ProcessModel.doctype.json`, `ProcessModelReview.workflow.json` |
| Rules (summary, review lock, publish stamp, revision) | `src/Apps.Erp/Hooks/ProcessModelHooks.cs` |
| Canvas | `src/Apps.Erp/Components/Process/ProcessDiagram.razor` |
| Form panel | `src/Apps.Erp/Components/Process/ProcessModelPanel.razor` |
| Designer page | `src/Apps.Erp/Components/Pages/ProcessDesigner.razor` |
| Edit rule, BPMN / SVG / PNG download | `src/Apps.Erp/Components/Process/ProcessDesignerSupport.cs` |
| Roles | `src/Apps.Erp/ErpRoles.cs` (`BPM-Process-Modeler`, `BPM-Process-Owner`) |
| Styles | `src/Framework.Web/wwwroot/desk.css` (`.pm-*`, `.hub-*`, `.mine-*`) |

## Not yet (roadmap)

- Mining across documents: one case spanning several DocTypes (purchase request → purchase order → goods receipt →
  invoice → payment) by following Link fields, so an end-to-end model like Procure to Pay can be checked as a whole.
- Mining by attribute (department, supplier, amount band) and over time (throughput trend per month); waiting time
  per role (who the case waits for) from the actors.
- Scheduled mining with stored results and alerts when conformance drops or a wait grows.
- **BPMN import** (open `.bpmn` files from other tools), PDF export, intermediate events, message flows between pools.
- Hub feedback in place, favourites, and a "processes I take part in" view.
- Performance: the hub lists up to 1,000 published models and reads every readable field (the diagram too); add a
  lighter list query if a tenant has many large models. Conventions and the dictionary are read on every save of a
  model (up to 5,000 entries); cache them if needed.
