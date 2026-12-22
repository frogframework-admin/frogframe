#!/usr/bin/env python3
"""
Northwind -> FrogFrame Accounting Transaction Importer (Zero external dependencies)

Reads northwind_orders.json (exported by northwind_export_transactions.sql) and posts:
  1. SalesInvoice (Draft -> Submit via REST API so GL entries + SHA-256 hash chain are generated)
  2. PaymentEntry (simulates ~70% full payment, ~15% partial payment, ~15% unpaid/overdue for AR Aging)

Usage:
  python3 import_northwind_accounting.py \
    --input northwind_orders.json \
    --base-url http://localhost:5080 \
    --user admin \
    --password YOUR_PASSWORD \
    --company "PT Acme Nusantara" \
    --bank-account "BANK-BCA-01" \
    --income-account "4100" \
    --cost-center "CC-200" \
    --currency IDR \
    --rate-multiplier 15000
"""
import argparse
import datetime
import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request


class FrogFrameClient:
    def __init__(self, base_url: str):
        self.base_url = base_url.rstrip("/")
        self.token = None

    def _req(self, method: str, path: str, payload=None, extra_headers=None, max_retries: int = 5):
        url = self.base_url + path
        data = json.dumps(payload).encode("utf-8") if payload is not None else None
        headers = {"Content-Type": "application/json", "Accept": "application/json"}
        if self.token:
            headers["Authorization"] = f"Bearer {self.token}"
        if extra_headers:
            headers.update(extra_headers)
        for attempt in range(max_retries + 1):
            req = urllib.request.Request(url, data=data, headers=headers, method=method)
            try:
                with urllib.request.urlopen(req, timeout=30) as resp:
                    raw = resp.read().decode("utf-8")
                    return resp.status, (json.loads(raw) if raw else {}), dict(resp.headers)
            except urllib.error.HTTPError as e:
                err_body = e.read().decode("utf-8", errors="replace")
                if e.code == 429 and attempt < max_retries:
                    retry_after = e.headers.get("Retry-After")
                    wait_sec = int(retry_after) + 2 if (retry_after and retry_after.isdigit()) else 62
                    print(f"    [RATE LIMIT 429] Waiting {wait_sec}s before retrying {method} {path}...", flush=True)
                    time.sleep(wait_sec)
                    continue
                raise RuntimeError(f"HTTP {e.code} {method} {path}: {err_body}") from e

    def list_docs(self, doctype: str, limit: int = 500):
        _, body, _ = self._req("GET", f"/api/data/{urllib.parse.quote(doctype)}?limit={limit}")
        if isinstance(body, dict):
            return body.get("items") or body.get("data") or []
        return body if isinstance(body, list) else []

    def login(self, username: str, password: str):
        _, body, _ = self._req("POST", "/api/auth/login", {"userName": username, "password": password})
        token = body.get("accessToken")
        if not token:
            raise RuntimeError(f"Login failed: no accessToken returned ({body})")
        self.token = token

    def create_doc(self, doctype: str, payload: dict):
        _, body, headers = self._req("POST", f"/api/data/{urllib.parse.quote(doctype)}", payload)
        etag = next((v for k, v in headers.items() if k.lower() == "etag"), None)
        if not etag and isinstance(body, dict) and body.get("version") is not None:
            etag = f'"{body["version"]}"'
        return body, etag

    def submit_doc(self, doctype: str, name: str, etag: str | None = None):
        hdrs = {"If-Match": etag} if etag else None
        path = f"/api/data/{urllib.parse.quote(doctype)}/{urllib.parse.quote(name)}/actions/submit"
        _, body, _ = self._req("POST", path, {}, extra_headers=hdrs)
        return body


def add_days(iso_date: str, days: int) -> str:
    d = datetime.date.fromisoformat(iso_date) + datetime.timedelta(days=days)
    # Keep payment date inside the same fiscal year so AccountingPeriod stays valid
    year_end = datetime.date(d.year, 12, 28)
    if d > year_end:
        d = year_end
    return d.isoformat()


def main():
    p = argparse.ArgumentParser(description="Import Northwind orders into FrogFrame as submitted SalesInvoices & PaymentEntries.")
    p.add_argument("--input", required=True, help="Path to northwind_orders.json")
    p.add_argument("--base-url", default="http://localhost:5080", help="FrogFrame base URL")
    p.add_argument("--user", required=True, help="FrogFrame username")
    p.add_argument("--password", required=True, help="FrogFrame password")
    p.add_argument("--company", required=True, help="Company name in FrogFrame (exact Document name)")
    p.add_argument("--bank-account", required=True, help="BankAccount name in FrogFrame for PaymentEntry")
    p.add_argument("--income-account", default="4100", help="Default income account code (default: 4100)")
    p.add_argument("--cost-center", default="CC-200", help="Default cost center code (default: CC-200)")
    p.add_argument("--uom", default="PCS", help="Default UOM (default: PCS)")
    p.add_argument("--currency", default="IDR", help="Transaction currency (default: IDR)")
    p.add_argument("--rate-multiplier", type=float, default=15000.0, help="Multiply Northwind USD unit_price (default: 15000 for IDR)")
    p.add_argument("--mode-of-payment", default="Bank transfer", help="Mode of payment (default: Bank transfer)")
    p.add_argument("--skip-payments", action="store_true", help="Only create & submit SalesInvoices without PaymentEntries")
    p.add_argument("--limit", type=int, default=0, help="Max orders to import (0 = all in JSON)")
    p.add_argument("--dry-run", action="store_true", help="Print payloads without calling FrogFrame API")
    args = p.parse_args()

    with open(args.input, "r", encoding="utf-8") as fh:
        orders = json.load(fh)
    if args.limit > 0:
        orders = orders[: args.limit]

    print(f"Loaded {len(orders)} Northwind orders from {args.input}")

    client = FrogFrameClient(args.base_url)
    existing_invoices = {}
    existing_payments = {}
    if not args.dry_run:
        client.login(args.user, args.password)
        print(f"Authenticated as '{args.user}' on {args.base_url}", flush=True)
        for doc in client.list_docs("SalesInvoice"):
            d = doc.get("data") if isinstance(doc.get("data"), dict) else doc
            po = d.get("customer_po_no")
            if po:
                existing_invoices[po] = doc
        for doc in client.list_docs("PaymentEntry"):
            d = doc.get("data") if isinstance(doc.get("data"), dict) else doc
            ref = d.get("reference_no")
            if ref:
                existing_payments[ref] = doc
        if existing_invoices or existing_payments:
            print(f"Found {len(existing_invoices)} existing SalesInvoices and {len(existing_payments)} PaymentEntries (will resume/skip).", flush=True)

    ok_inv = 0
    ok_pay = 0
    failed = 0

    for idx, order in enumerate(orders, start=1):
        items = []
        for it in order["items"]:
            rate = round(float(it["rate"]) * args.rate_multiplier, 2)
            items.append({
                "item": it["item"],
                "item_name": it["item_name"],
                "qty": float(it["qty"]),
                "uom": args.uom,
                "rate": rate,
                "discount_percent": float(it.get("discount_percent", 0)),
                "is_vat_applicable": False,
                "income_account": args.income_account,
                "cost_center": args.cost_center,
            })

        inv_payload = {
            "company": args.company,
            "customer": order["customer"],
            "posting_date": order["posting_date"],
            "due_date": order["due_date"],
            "currency": args.currency,
            "exchange_rate": 1,
            "cost_center": args.cost_center,
            "update_stock": False,
            "customer_po_no": f"NW-ORD-{order['order_id']}",
            "sales_channel": order.get("sales_channel", "Direct"),
            "remarks": f"Imported from Northwind Order #{order['order_id']}",
            "items": items,
        }

        if args.dry_run:
            print(f"[DRY-RUN #{idx}] SalesInvoice for {order['customer']} ({order['posting_date']}, {len(items)} items)")
            continue

        try:
            po_key = f"NW-ORD-{order['order_id']}"
            if po_key in existing_invoices:
                ex_inv = existing_invoices[po_key]
                inv_name = ex_inv["name"]
                ex_data = ex_inv.get("data") if isinstance(ex_inv.get("data"), dict) else ex_inv
                if ex_inv.get("docstatus", 0) == 0:
                    etag = f'"{ex_inv.get("version", 1)}"'
                    submitted = client.submit_doc("SalesInvoice", inv_name, etag)
                    grand_total = float(submitted.get("data", {}).get("grand_total") or submitted.get("grand_total") or 0)
                    ok_inv += 1
                    print(f"[{idx}/{len(orders)}] Submitted existing Draft SalesInvoice {inv_name} ({order['customer']}, {args.currency} {grand_total:,.0f})", flush=True)
                else:
                    grand_total = float(ex_data.get("grand_total") or 0)
                    print(f"[{idx}/{len(orders)}] Skipped existing SalesInvoice {inv_name} ({po_key})", flush=True)
            else:
                created, etag = client.create_doc("SalesInvoice", inv_payload)
                inv_name = created["name"]
                submitted = client.submit_doc("SalesInvoice", inv_name, etag)
                grand_total = float(submitted.get("data", {}).get("grand_total") or submitted.get("grand_total") or 0)
                ok_inv += 1
                print(f"[{idx}/{len(orders)}] Submitted SalesInvoice {inv_name} ({order['customer']}, {args.currency} {grand_total:,.0f})", flush=True)

            if args.skip_payments or grand_total <= 0:
                continue

            # Simulate realistic AR Aging distribution:
            # 70% paid in full, 15% partial payment (50%), 15% unpaid (overdue)
            bucket = idx % 20
            if bucket < 14:
                paid = round(grand_total, 2)
                pay_date = add_days(order["posting_date"], 12)
            elif bucket < 17:
                paid = round(grand_total * 0.5, 2)
                pay_date = add_days(order["posting_date"], 18)
            else:
                continue  # leave unpaid for AR Aging

            pay_key = f"NW-PAY-{order['order_id']}"
            if pay_key in existing_payments:
                ex_pay = existing_payments[pay_key]
                p_name = ex_pay["name"]
                if ex_pay.get("docstatus", 0) == 0:
                    p_etag = f'"{ex_pay.get("version", 1)}"'
                    client.submit_doc("PaymentEntry", p_name, p_etag)
                    ok_pay += 1
                    print(f"    -> Submitted existing Draft PaymentEntry {p_name} ({args.currency} {paid:,.0f})", flush=True)
                else:
                    print(f"    -> Skipped existing PaymentEntry {p_name} ({pay_key})", flush=True)
            else:
                pay_payload = {
                    "payment_type": "Receive",
                    "company": args.company,
                    "posting_date": pay_date,
                    "mode_of_payment": args.mode_of_payment,
                    "party_type": "Customer",
                    "party": order["customer"],
                    "bank_account": args.bank_account,
                    "currency": args.currency,
                    "exchange_rate": 1,
                    "paid_amount": paid,
                    "reference_no": pay_key,
                    "reference_date": pay_date,
                    "remarks": f"Payment for {inv_name} (Northwind Order #{order['order_id']})",
                    "references": [
                        {
                            "reference_doctype": "SalesInvoice",
                            "reference_name": inv_name,
                            "allocated_amount": paid,
                        }
                    ],
                }
                p_created, p_etag = client.create_doc("PaymentEntry", pay_payload)
                p_name = p_created["name"]
                client.submit_doc("PaymentEntry", p_name, p_etag)
                ok_pay += 1
                print(f"    -> Submitted PaymentEntry {p_name} ({args.currency} {paid:,.0f})", flush=True)

        except Exception as ex:
            failed += 1
            print(f"[ERROR #{idx} Order {order['order_id']}] {ex}", file=sys.stderr)

    print(f"\nDone. SalesInvoices submitted: {ok_inv}, PaymentEntries submitted: {ok_pay}, Failed: {failed}")


if __name__ == "__main__":
    main()
