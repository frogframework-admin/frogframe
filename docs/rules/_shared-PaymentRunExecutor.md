<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama PaymentRunExecutor

Dipakai oleh: beberapa proses (job/event).

Event: one Payment Entry per party from a submitted run. Idempotent per (run, party); partial failures are rethrown for outbox retry.

## Validasi (dokumen ditolak)

- "{runName}: {failures.Count} payments failed — {string.Join("; ", failures.Take(5))}" — terjadi bila `!(run is null || run.DocStatus != DocStatus.Submitted || (run.WorkflowState is not null && run.WorkflowState != Approval.Approved)) && failures.Count > 0` (PaymentRunExecutor, PaymentRunHooks.cs:157)
