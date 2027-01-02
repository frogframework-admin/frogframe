# IT Service Management (ITSM)

The **ITSM** module (application *IT*) runs the IT department on FrogFrame: employees report problems and request services, the service desk works the tickets against service levels, and IT keeps a record of its systems and assets. It is modelled on ServiceNow ITSM, adapted to the FrogFrame metadata engine and linked to the HR, Procurement and Finance modules that already exist.

All DocTypes are in `src/Apps.Erp/Metadata/IT*.doctype.json`, the workflows in `IT*.workflow.json`, the menu in `NavigationMenuDefaults` (module code `ITSM`), and the roles in `ErpRoles`.

## What is in the module

| Area | DocTypes | ServiceNow equivalent |
|---|---|---|
| Tickets | `ITIncident`, `ITServiceRequest`, `ITAccessRequest`, `ITProblem`, `ITChangeRequest`, `ITTask` | incident, sc_request / sc_req_item, problem, change_request, sc_task / change_task |
| Activity | `ITWorkNote` (child: comments and work notes on tickets) | journal fields |
| Service levels | `ITSLADefinition`, `ITTaskSLA`, `ITBusinessSchedule`, `ITEscalationPolicy` (+ `ITEscalationStep`) | contract_sla, task_sla, cmn_schedule |
| Routing & teams | `ITAssignmentGroup` (+ `ITAssignmentGroupMember`), `ITAssignmentRule`, `ITOnCallSchedule` (+ `ITOnCallRotation`) | sys_user_group, assignment rules, on-call scheduling |
| Catalog & knowledge | `ITServiceCategory`, `ITServiceCatalogItem`, `ITKnowledgeBase`, `ITKnowledgeArticle` | sc_category, sc_cat_item, kb_knowledge_base, kb_knowledge |
| CMDB | `ITConfigurationItem`, `ITCIRelationship`, `ITBusinessService` (+ `ITBusinessServiceCI`) | cmdb_ci, cmdb_rel_ci, business services |
| Assets | `ITProductModel`, `ITAsset`, `ITSoftwareLicense` (+ `ITLicenseAssignment`), `ITSoftwareInstallation`, `ITContract` (+ `ITContractAsset`) | cmdb_model, alm_hardware, alm_license, cmdb_sam_sw_install, ast_contract |
| Settings | `ITSettings` (single) | system properties |

Design choices:
- **One configuration item DocType.** ServiceNow has a class hierarchy (`cmdb_ci_server`, `cmdb_ci_appl`, …). Here the class is the *Class* field and class-specific attributes go in the *Attributes* JSON field, so no DocType per class is needed.
- **Tickets share a common set of fields** (requested by, short description, priority, assignment group, assigned to, work notes), the same way ServiceNow tables extend `task`.
- **Tickets stay editable while they are worked.** All working states have document status Draft (0); only the final state (Closed, Fulfilled, Completed) submits the document. FrogFrame does not allow edits to submitted documents.

## Roles

| Role | Owns |
|---|---|
| `IT-Admin` | IT settings, assignment groups and rules, categories, catalog items, SLA definitions, schedules, escalation, on-call |
| `IT-Service-Desk` | Incidents, service requests, access requests, IT tasks; opens problems and changes |
| `IT-Problem-Manager` | Problems and known errors |
| `IT-Change-Manager` | Change assessment, CAB authorization and closure |
| `IT-Asset-Manager` | Hardware assets, product models, software licenses and installations, IT contracts |
| `IT-Configuration-Manager` | Configuration items, CI relationships, business services |
| `IT-Knowledge-Manager` | Knowledge bases; publishing and retiring articles |

`IT` is a role group that grants all of them (see [Roles](roles.md)). Every employee (`Employee`) can report incidents, order from the catalog, request access, read knowledge articles and see the assets assigned to them.

On tickets, the fields that only IT fills in (priority, assignment, configuration item, resolution, work notes) are **permission level 1**: the requester sees them but cannot change them. What the requester typed becomes read-only once the ticket leaves *New* / *Draft*.

## Workflows

### Incident (`ITIncidentLifecycle`)

New → In Progress ⇄ On Hold → Resolved → Closed, or Cancelled.

- *Start work* needs an assignment group.
- *Resolve* needs a resolution code and resolution notes.
- The requester (or the service desk) closes a resolved incident, or reopens it with a comment.

The assignment group defaults from the category. The system records the first response, resolved and closed times and counts how often an incident was reopened.
A new incident, an answer and a reopened one are notified to the assignee, otherwise the group; the requester hears of a reply and of each step.

Priority follows the usual impact × urgency matrix (shown in the field help and in IT Settings).

### Service request (`ITServiceRequestApproval`)

Draft → Pending Approval → In Fulfillment → Fulfilled, or Rejected / Cancelled.

- The approver is the line manager (`reports_to`) of the employee the request is for, or the substitute the manager appointed (Approval Delegation). When that employee has no line manager, IT-Admin approves (*Approve (no line manager)*, with a comment).
- Catalog items without *Needs manager approval* go straight to fulfillment.
- The fulfillment group comes from the catalog item. *Mark fulfilled* needs fulfillment notes.

### Access request (`ITAccessRequestApproval`)

Draft → Pending Manager → Pending Service Owner → In Fulfillment → Completed.

- The service owner is the owner of the chosen business service. When the service has no owner, IT-Admin approves; when the employee has no line manager, IT-Admin also takes the manager step (*Approve (no line manager)*).
- **Revoke** requests skip both approvals (submitted by the service desk, HR-Employee-Management or the requester), so offboarding can remove access at once.

### Change request (`ITChangeApproval`)

| Type | Path |
|---|---|
| Standard (pre-approved) | Draft → Scheduled → Implement → Review → Closed |
| Normal | Draft → Assess → Authorize (CAB) → Scheduled → Implement → Review → Closed |
| Emergency | Draft → Authorize → Scheduled → Implement → Review → Closed |

- *Submit to CAB* needs risk, implementation plan, backout plan and planned dates.
- A change manager cannot approve a change they requested.
- The list has a calendar view on planned start and end (change calendar).

### Problem (`ITProblemLifecycle`)

New → Assess → Root Cause Analysis → Fix in Progress → Resolved → Closed. *Root cause found* needs the root cause; *Mark resolved* needs fix notes. Mark *Known error* and link a knowledge article once the workaround is documented.

### Knowledge article (`ITKnowledgeArticleReview`)

Draft → Review → Published → Retired. Published articles are locked. To update one, retire it and use **Amend**, which creates the next version.

## Links to other modules

| From | To | Use |
|---|---|---|
| Tickets, assets, licenses | `Employee` | requester, assignee, approver (`reports_to`), custodian |
| `ITAsset` | `PurchaseOrder`, `GoodsReceipt`, `Vendor` | where the device came from |
| `ITAsset` | `Asset` (Finance) | the fixed asset that depreciates the device |
| `ITServiceCatalogItem`, `ITProductModel` | `Item` | stock or purchase item for hardware |
| `ITServiceRequest` | `PurchaseRequest` | when the item has to be bought |
| `ITBusinessSchedule` | `HolidayList` | holidays excluded from SLA time |
| `ITAccessRequest` | onboarding / offboarding | *Source* and *Source document* record why access was granted or revoked |

`IT-Asset-Manager` can read Purchase Orders and Fixed Assets so these links can be set.

## Setting up

1. Give IT staff their roles (or the `IT` group).
2. **IT Settings**, **Business Schedule** (working hours + holiday list).
3. **Assignment Groups** with members, then **Service Categories** and **Assignment Rules**.
4. **Business Services** that employees will see (tick *Offered in self-service*), with their owner and support group.
5. **SLA Definitions** per ticket type, priority and metric (response, resolution), and **Escalation Policies**.
6. **Catalog Items** and a **Knowledge Base**.
7. Load the CMDB and assets: **Product Models**, then **Configuration Items** and **IT Assets** (Excel import works for all of them), then **CI Relationships**.

## Not automated yet

The metadata defines the data, permissions and workflows. These behaviours need server hooks or scheduled jobs (C#) that are not part of this module yet:

- computing priority from impact and urgency (the expression language has no `if`), and raising it for major incidents;
- applying assignment rules to new tickets and picking the on-call engineer;
- creating and updating `ITTaskSLA` records (start, pause, breach, business-hours time) and running escalation policies;
- closing resolved incidents after *Auto-close resolved after (days)*;
- creating an `ITAccessRequest` (Revoke) from an offboarding or separation checklist, and an `ITAsset` from a goods receipt of IT hardware;
- license and contract expiry reminders;
- enforcing the knowledge base *IT staff only* audience (today every employee can read every article).
