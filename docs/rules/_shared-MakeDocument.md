<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama MakeDocument

Dipakai oleh: DeliveryNote, GoodsReceipt, PickList, PurchaseReturn, SalesOrder, SalesReturn, WorkOrder.

Shared by the form actions that create a draft document and open it.

## Aksi gagal

- "Could not create the {label}: {ex.Message}" (MakeDocument, OutboundHooks.cs:29)
