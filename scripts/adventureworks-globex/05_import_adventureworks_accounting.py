#!/usr/bin/env python3
"""
AdventureWorks -> FrogFrame Accounting Transaction Importer (Zero external dependencies)

Reads adventureworks_transactions.json and posts via REST API (Draft -> Submit):
  1. SalesInvoice + Receive PaymentEntry (70% full, 15% partial 50%, 15% unpaid for AR Aging)
  2. PurchaseInvoice + Pay PaymentEntry  (65% full, 15% partial 50%, 20% unpaid for AP Aging)

Usage:
  python3 import_adventureworks_accounting.py \
    --input adventureworks_transactions.json \
    --base-url http://localhost:5080 \
    --user admin \
    --password YOUR_PASSWORD \
    --company "PT Acme Nusantara" \
    --bank-account "BANK-BCA-01" \
    --income-account "4100" \
    --expense-account "5100" \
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
    year_end = datetime.date(d.year, 12, 28)
    if d > year_end:
        d = year_end
    return d.isoformat()


def main():
    p = argparse.ArgumentParser(description="Import AdventureWorks sales & purchasing transactions into FrogFrame.")
    p.add_argument("--input", required=True, help="Path to adventureworks_transactions.json")
    p.add_argument("--base-url", default="http://localhost:5080", help="FrogFrame base URL")
    p.add_argument("--user", required=True, help="FrogFrame username")
    p.add_argument("--password", required=True, help="FrogFrame password")
    p.add_argument("--company", required=True, help="Company name in FrogFrame")
    p.add_argument("--bank-account", required=True, help="BankAccount name in FrogFrame")
    p.add_argument("--income-account", default="4100", help="Income account code (default: 4100)")
    p.add_argument("--expense-account", default="5100", help="Expense account code (default: 5100)")
    p.add_argument("--cost-center", default="CC-200", help="Cost center code (default: CC-200)")
    p.add_argument("--uom", default="PCS", help="Default UOM (default: PCS)")
    p.add_argument("--currency", default="IDR", help="Transaction currency (default: IDR)")
    p.add_argument("--rate-multiplier", type=float, default=15000.0, help="Multiply AdventureWorks USD unitprice (default: 15000)")
    p.add_argument("--mode-of-payment", default="Bank transfer", help="Mode of payment (default: Bank transfer)")
    p.add_argument("--skip-sales", action="store_true", help="Skip SalesInvoice import")
    p.add_argument("--skip-purchases", action="store_true", help="Skip PurchaseInvoice import")
    p.add_argument("--skip-payments", action="store_true", help="Skip PaymentEntry generation")
    p.add_argument("--dry-run", action="store_true", help="Print payloads without calling API")
    args = p.parse_args()

    with open(args.input, "r", encoding="utf-8") as fh:
        bundle = json.load(fh)

    sales_orders = [] if args.skip_sales else bundle.get("sales_orders", [])
    purchase_orders = [] if args.skip_purchases else bundle.get("purchase_orders", [])
    print(f"Loaded {len(sales_orders)} sales orders and {len(purchase_orders)} purchase orders from {args.input}")

    client = FrogFrameClient(args.base_url)
    if not args.dry_run:
        client.login(args.user, args.password)
        print(f"Authenticated as '{args.user}' on {args.base_url}")

    stats = {"sinv": 0, "pinv": 0, "pay_in": 0, "pay_out": 0, "err": 0}

    # --- 1. SalesInvoice + Receive PaymentEntry ---
    for idx, order in enumerate(sales_orders, start=1):
        items = [
            {
                "item": it["item"],
                "item_name": it["item_name"],
                "qty": float(it["qty"]),
                "uom": args.uom,
                "rate": round(float(it["rate"]) * args.rate_multiplier, 2),
                "discount_percent": float(it.get("discount_percent", 0)),
                "is_vat_applicable": False,
                "income_account": args.income_account,
                "cost_center": args.cost_center,
            }
            for it in order["items"]
        ]
        inv_payload = {
            "company": args.company,
            "customer": order["customer"],
            "posting_date": order["posting_date"],
            "due_date": order["due_date"],
            "currency": args.currency,
            "exchange_rate": 1,
            "cost_center": args.cost_center,
            "update_stock": False,
            "customer_po_no": f"AW-SO-{order['order_id']}",
            "sales_channel": order.get("sales_channel", "Direct"),
            "remarks": f"Imported from AdventureWorks SalesOrder #{order['order_id']}",
            "items": items,
        }
        if order.get("sales_rep"):
            inv_payload["sales_rep"] = order["sales_rep"]

        if args.dry_run:
            print(f"[DRY-RUN SINV #{idx}] {order['customer']} {order['posting_date']} ({len(items)} items)")
            continue

        try:
            created, etag = client.create_doc("SalesInvoice", inv_payload)
            inv_name = created["name"]
            submitted = client.submit_doc("SalesInvoice", inv_name, etag)
            grand_total = float(submitted.get("data", {}).get("grand_total") or submitted.get("grand_total") or 0)
            stats["sinv"] += 1
            print(f"[SINV {idx}/{len(sales_orders)}] {inv_name} ({order['customer']}, {args.currency} {grand_total:,.0f})", flush=True)

            if args.skip_payments or grand_total <= 0:
                continue
            bucket = idx % 20
            if bucket < 14:
                paid, pay_date = round(grand_total, 2), add_days(order["posting_date"], 10)
            elif bucket < 17:
                paid, pay_date = round(grand_total * 0.5, 2), add_days(order["posting_date"], 16)
            else:
                continue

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
                "reference_no": f"AW-RCPT-{order['order_id']}",
                "reference_date": pay_date,
                "remarks": f"Receipt for {inv_name} (AdventureWorks SO #{order['order_id']})",
                "references": [{"reference_doctype": "SalesInvoice", "reference_name": inv_name, "allocated_amount": paid}],
            }
            p_created, p_etag = client.create_doc("PaymentEntry", pay_payload)
            client.submit_doc("PaymentEntry", p_created["name"], p_etag)
            stats["pay_in"] += 1
        except Exception as ex:
            stats["err"] += 1
            print(f"[ERROR SINV #{idx} SO {order['order_id']}] {ex}", file=sys.stderr)

    # --- 2. PurchaseInvoice + Pay PaymentEntry ---
    for idx, po in enumerate(purchase_orders, start=1):
        items = [
            {
                "item": it["item"],
                "item_name": it["item_name"],
                "qty": float(it["qty"]),
                "uom": args.uom,
                "rate": round(float(it["rate"]) * args.rate_multiplier, 2),
                "is_vat_applicable": False,
                "is_wht_applicable": False,
                "expense_account": args.expense_account,
                "cost_center": args.cost_center,
            }
            for it in po["items"]
        ]
        pinv_payload = {
            "company": args.company,
            "vendor": po["vendor"],
            "posting_date": po["posting_date"],
            "due_date": po["due_date"],
            "currency": args.currency,
            "exchange_rate": 1,
            "cost_center": args.cost_center,
            "update_stock": False,
            "bill_no": f"AW-BILL-{po['po_id']}",
            "bill_date": po["posting_date"],
            "remarks": f"Imported from AdventureWorks PurchaseOrder #{po['po_id']}",
            "items": items,
        }

        if args.dry_run:
            print(f"[DRY-RUN PINV #{idx}] {po['vendor']} {po['posting_date']} ({len(items)} items)")
            continue

        try:
            created, etag = client.create_doc("PurchaseInvoice", pinv_payload)
            pinv_name = created["name"]
            submitted = client.submit_doc("PurchaseInvoice", pinv_name, etag)
            grand_total = float(submitted.get("data", {}).get("grand_total") or submitted.get("grand_total") or 0)
            stats["pinv"] += 1
            print(f"[PINV {idx}/{len(purchase_orders)}] {pinv_name} ({po['vendor']}, {args.currency} {grand_total:,.0f})", flush=True)

            if args.skip_payments or grand_total <= 0:
                continue
            bucket = idx % 20
            if bucket < 13:
                paid, pay_date = round(grand_total, 2), add_days(po["posting_date"], 14)
            elif bucket < 16:
                paid, pay_date = round(grand_total * 0.5, 2), add_days(po["posting_date"], 20)
            else:
                continue

            pay_payload = {
                "payment_type": "Pay",
                "company": args.company,
                "posting_date": pay_date,
                "mode_of_payment": args.mode_of_payment,
                "party_type": "Vendor",
                "party": po["vendor"],
                "bank_account": args.bank_account,
                "currency": args.currency,
                "exchange_rate": 1,
                "paid_amount": paid,
                "reference_no": f"AW-PAY-{po['po_id']}",
                "reference_date": pay_date,
                "remarks": f"Payment for {pinv_name} (AdventureWorks PO #{po['po_id']})",
                "references": [{"reference_doctype": "PurchaseInvoice", "reference_name": pinv_name, "allocated_amount": paid}],
            }
            p_created, p_etag = client.create_doc("PaymentEntry", pay_payload)
            client.submit_doc("PaymentEntry", p_created["name"], p_etag)
            stats["pay_out"] += 1
        except Exception as ex:
            stats["err"] += 1
            print(f"[ERROR PINV #{idx} PO {po['po_id']}] {ex}", file=sys.stderr)

    print(
        f"\nDone. SalesInvoices: {stats['sinv']}, PurchaseInvoices: {stats['pinv']}, "
        f"Receipts: {stats['pay_in']}, Vendor Payments: {stats['pay_out']}, Failed: {stats['err']}"
    )


if __name__ == "__main__":
    main()
