<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama EssEndpoints

Dipakai oleh: Batch, BillOfMaterials, BlanketOrder, DeliveryNote, DemandForecast, Employee, GoodsReceipt, HRSettings, LandedCostVoucher, Location, PackingSlip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, ShiftType, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

ESS (Employee Self-Service) Mobile Application API, version 1: /api/ess/v1. Documentation: docs/guides/ess-mobile-api.md. All endpoints use Bearer tokens from POST /api/auth/login (refreshed via POST /api/auth/refresh) and always operate in the context of the employee bound to the account (employee claim); API keys are rejected.

## Validasi (dokumen ditolak)

- `to`: "Date range cannot exceed 62 days and 'to' cannot be earlier than 'from'" — terjadi bila `end < start || end.DayNumber - start.DayNumber > 62` (EssEndpoints, EssEndpoints.cs:165)
- `photo`: "Upload a photo in the 'photo' form field" — terjadi bila `form.Files.GetFile("photo") ?? form.Files.FirstOrDefault() tidak ditemukan/kosong` (EssEndpoints, EssEndpoints.cs:245)
- `to`: "Date range cannot exceed 62 days and 'to' cannot be earlier than 'from'" — terjadi bila `end < start || end.DayNumber - start.DayNumber > 62` (EssEndpoints, EssEndpoints.cs:265)
- `answer`: "Use accept, decline or withdraw" (EssEndpoints, EssEndpoints.cs:452)
- `comment`: "A reason is required to decline" — terjadi bila `!(doc.Data.Str(field) != emp) && action == "Decline swap" && string.IsNullOrWhiteSpace(body?.Comment)` (EssEndpoints, EssEndpoints.cs:456)
- `photos`: "Send multipart/form-data with photo files and a 'template' field" — terjadi bila `!http.Request.HasFormContentType` (EssEndpoints, EssEndpoints.cs:497)
- `{file.Name}`: "Each photo can be at most 2 MB" — terjadi bila `file.Length > FileService.MaxImageBytes` (EssEndpoints, EssEndpoints.cs:503)
- `file`: "Send multipart/form-data with a 'file' field" — terjadi bila `!http.Request.HasFormContentType` (EssEndpoints, EssEndpoints.cs:563)
- `file`: "Upload a file in the 'file' form field" — terjadi bila `!(!http.Request.HasFormContentType)` (EssEndpoints, EssEndpoints.cs:566)
- `action`: "action is required" — terjadi bila `string.IsNullOrWhiteSpace(body.Action)` (EssEndpoints, EssEndpoints.cs:610)
- `{field}`: "Date format must be yyyy-MM-dd" — terjadi bila `"/api/ess/v1"; public static IEndpointRouteBuilder MapEssApi(this IEndpointRouteBuilder app) { var g = app.MapGroup(Prefix).RequireRateLimiting(ServiceCollectionExtensions.ApiRateLimit); // ---------------- Profile & Home ---------------- g.MapGet("/me", (Func<HttpContext, Task<IResult>>)(http => Ess(http, async (user, emp, sp, ct) => { var svc = sp.GetRequiredService<EssAttendanceService>(); var p = await svc.GetProfileAsync(user.TenantId, emp, ct) tidak ditemukan/kosong` (EssEndpoints, EssEndpoints.cs:679)
