# Supply Chain & Industry Settings

Every tenant chooses the supply chain features it needs in **Stock › Supply Chain Settings**. Choosing an **industry** switches on its usual features; each feature can still be switched on or off. The feature's menus appear or disappear, and creating its documents is refused while it is off. Existing documents stay readable.

A tenant that never opens the settings keeps the previous behaviour: basic inventory only.

## Industries

| Feature | Trading & Distribution | Retail | Manufacturing | Food & Beverage | Pharma & Healthcare | Electronics & Equipment | Construction & Projects | Professional Services |
|---|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|
| Inventory | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | |
| Delivery notes, physical returns | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | |
| Landed cost, stock reservations | ✓ | | ✓ | | ✓ | ✓ | | |
| Automatic replenishment | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | | |
| Demand planning & MRP | | ✓ | ✓ | ✓ | | | | |
| Batch / lot & expiry | | | ✓ | ✓ | ✓ | | | |
| Serial numbers | | | | | ✓ | ✓ | | |
| Storage locations | ✓ | | | | ✓ | ✓ | | |
| Pick lists & packing slips | ✓ | | | ✓ | ✓ | ✓ | | |
| Shipments | ✓ | | | | ✓ | ✓ | | |
| Quality inspection | | | ✓ | ✓ | ✓ | ✓ | | |
| Two-step transfers | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | |
| Blanket orders | ✓ | ✓ | ✓ | | | | ✓ | |
| Supplier scorecards | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | |
| Import documents | ✓ | | | | ✓ | ✓ | | |
| Manufacturing | | | ✓ | ✓ | | | | |

*Custom* changes nothing. The presets are in `Scm.Presets` (`src/Apps.Erp/Hooks/ScmSettings.cs`). A feature that needs another one switches it on (for example pick lists need delivery notes).

## Setup

1. Choose the industry and save.
2. On the *Accounts* tab set purchase price variance, landed cost clearing and production cost absorbed. On the *Rules* tab set the transit and damaged goods warehouses and the tolerances.
3. Give each warehouse its type. Only *Storage* counts as available in planning. Give the work in progress warehouse its own inventory account.
4. On each item set what applies: other units, batch or serial tracking, inspection, safety stock, lead time, preferred supplier, barcode, weight.

## Processes

**Sales.** Sales Order → *Reserve stock* (optional) → *Create pick list* (optional) → *Create delivery note* → *Create Sales Invoice*. Partial deliveries are tracked per order line. Cost of goods sold is posted by the delivery note (Dr cost of goods sold / Cr inventory). An invoice with *Update stock* is refused when a delivery note already moved the goods. With delivery notes off, an invoice created from the order ticks *Update stock* itself.

**Customer returns.** *Return goods* on the delivery note. Goods come back at the cost they left with; damaged goods go to their own warehouse. *Create credit note* credits them at the invoice price. *Send a replacement* reopens the order line.

**Purchasing.** Purchase orders convert to company currency before the approval limit is checked. A purchase request can be ordered in parts; ordering more than requested is stopped (or only warned about, per setting). Empty rates come from the blanket order, then the supplier's price, then the purchase price list. *Purchase Order Closure* ends an order that will not be delivered in full.

**Bill and receipt differ.** The purchase invoice clears *stock received not billed* at the receipt value; the price or exchange difference goes to purchase price variance. If a bill comes before the receipt, an exchange rate change between the two dates stays on the account.

**Supplier returns.** *Return to supplier* on the goods receipt, then *Create debit note* if it was billed.

**Landed cost.** Freight, insurance and duty are spread over receipts by value, quantity or weight. The share of goods already gone is posted to cost of goods sold.

**Quality.** Items marked *Inspect on receipt* or *Inspect before delivery* need a submitted inspection of the draft document that accepts the quantity.

**Replenishment.** A *Replenishment Plan* suggests purchases and work orders and creates the drafts. *Reorder point* tops items up to their minimum; *Requirements (MRP)* covers open orders and submitted forecasts within the horizon, exploding bills of materials over all levels. Open orders and requests count as incoming, so planning again does not order twice. *Run every day* does a reorder point plan each night. MRP compares totals over the horizon; it does not schedule by day or by machine capacity.

**Manufacturing.** Bill of Materials → Work Order → *Issue materials* (Dr work in progress) → *Finish goods* (Dr finished goods at materials + operations − by-products). Without a work in progress warehouse the materials are consumed when goods are finished. Operation cost is planned, or actual from job cards.

## Stock engine

- **Moving average** per item and warehouse, as before. Batches and serial numbers are tracked by quantity; they do not have their own cost.
- **Units.** Lines store `conversion_factor` and `stock_qty`; all stock calculations use the stock unit. A stock item in a unit without a conversion is refused.
- **Concurrent postings.** Each posting reads the version of the item + warehouse (and order or receipt) before calculating and commits only if it is unchanged (`erp_stock_guard`, migration `1004`). The second of two simultaneous postings gets "Stock was changed by another user… Try again".
- **Stock Closing** stores all balances at a date and locks earlier dates. Later postings start from it instead of reading all history. Close stock regularly, for example monthly.
- **Batches** are issued first expired, first out. Expired and blocked batches cannot be delivered or consumed; a *Material Issue* can write them off.

## Limits

- No supplier portal, route planning or carrier integration.
- Consignment: stock at a customer is a warehouse of that type, filled by transfer and billed by a delivery note from it. Supplier-owned stock is not supported.
- Barcode: scanners that type into the *Scan barcode* field work on delivery notes, stock entries and stock counts; there is no camera scanning.

## Upgrade notes

- Migration `1004_stock_guard.sql` adds one table. Update all nodes together: an older node does not take part in the stock lock.
- Draft purchase orders saved before the upgrade have no company-currency total and always need approval; save them again to recalculate.
- Existing stock items used with a unit other than their own need a conversion under *Other units of measure* before new documents can be saved.
- New roles: `Stock-Quality`, `Manufacturing-Admin`, `Manufacturing-Operator`.
