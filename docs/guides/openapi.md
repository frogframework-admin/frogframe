# OpenAPI & API Explorer

Every FrogFrame instance describes its REST API in **OpenAPI 3.0.3** and has an interactive explorer:

| URL | What |
|---|---|
| `/api-docs` | API explorer: browse the operations, fill in parameters, send requests, see the answer. `/swagger` redirects here. |
| `/openapi/v1.json` | The OpenAPI document, for Postman, Insomnia, Swagger Editor, Scalar, client generators (`openapi-generator`, NSwag, Kiota). |
| `/openapi/v1.json?doctypes=Customer,UOM` | The same plus typed paths and schemas for those DocTypes; `?doctypes=*` for every DocType you may read. |

Both need a signed-in account (browser session or `Authorization: Bearer <token>`), because the document lists the
DocTypes, fields and workflow actions **the caller may use**: field permissions and DocType read permissions apply, as
in `GET /api/meta/{doctype}`. Two users can get different documents. Responses are `Cache-Control: no-store`.

No extra NuGet package is used: the document is built at request time from the routing endpoints, the handlers'
parameters and the metadata, so endpoints added by applications (ESS, careers portal, custom modules) appear without
extra work.

---

## What is documented

- **Every endpoint under `/api`**: path parameters with their route constraints (`{id:guid}` → `format: uuid`,
  `regex(...)` → `pattern`), query parameters from the handler signature (`string? search` → optional,
  `bool acknowledgeRisk` → required), JSON bodies from the record types (camelCase properties), anonymous endpoints
  (`security: []`).
- **Wording** from `OpenApiCatalog` (src/Framework.Web/OpenApi/OpenApiCatalog.cs) for the framework endpoints:
  summary, description, the **API key scope** (`x-frogframe-scope`, e.g. `doc:{doctype}:update`), the `If-Match`
  header for changes, the `ETag` response header, success codes (201, 202, 204) and file / PDF responses.
- **Errors**: RFC 7807 `application/problem+json` (`Problem` schema with `errors[]` of `{ path, message }`) for 400,
  401, 403, 404, 409, 422, 429 and 500.
- **Security**: `bearerAuth` (token from `POST /api/auth/login`) and `apiKeyAuth` (`Authorization: ApiKey <key>`).
  ESS endpoints accept bearer tokens only.
- **Generic document API** (`/api/data/{doctype}`): `doctype` is an enum of the API-enabled DocTypes you may read.

### Typed DocType paths

With `?doctypes=PurchaseRequest` the document also contains, for each listed DocType and only for the operations its
metadata enables (`api.operations`) and you are allowed to perform:

| Path | Schema |
|---|---|
| `GET /api/data/PurchaseRequest` | list of `Doc_PurchaseRequest` |
| `POST /api/data/PurchaseRequest` | body `Doc_PurchaseRequestInput` (required fields listed), answers `Doc_PurchaseRequest` |
| `GET /api/data/PurchaseRequest/{name}` | `Doc_PurchaseRequest` |
| `PATCH /api/data/PurchaseRequest/{name}` | body `Doc_PurchaseRequestUpdate` |
| `DELETE /api/data/PurchaseRequest/{name}` | |
| `POST /api/data/PurchaseRequest/{name}/actions/{action}` | `action` is an enum of the workflow actions; the description lists every transition (from → to, roles, comment required) |

Field types map to JSON types (Check → boolean, Int → integer, Currency/Float/Percent → number, Date → `date`,
Datetime → `date-time`, Select → enum of its options, Table → array of `Row_<ChildDocType>`, Link → string naming the
target DocType). Computed and fetched fields, and fields you may read but not write, are `readOnly` and left out of the
input schemas. Labels and descriptions become schema descriptions; `maxLength`, `minimum`, `maximum` and `pattern`
come from the field definition.

---

## Using the explorer

1. Open `/api-docs` while signed in. Reads (`GET`) work with the browser session.
2. Requests that change data need a bearer token, as for any API client (cookies are refused for changes, CSRF
   protection): type user and password and press **Get token**, paste a token, or paste `ApiKey dfk_…`.
3. Pick an operation, fill in the parameters, edit the generated JSON body, **Send request**. The status, time,
   `ETag` / `Location` / `Retry-After` headers and the formatted body are shown.
4. **DocTypes** in the header reloads the document with typed paths for one DocType (or all).

The page is self-contained (no CDN): it works on air-gapped installations and under the application's
Content-Security-Policy. The token is kept in the page only and is gone when the tab closes.

---

## Settings

| Setting | Default | |
|---|---|---|
| `OpenApi:Enabled` | `true` | `false` removes `/openapi/v1.json`, `/api-docs` and `/swagger`. |
| `OpenApi:AllowAnonymous` | `false` | `true` serves both without sign-in. Anonymous callers see the endpoints but no DocTypes. |
| `App:PublicBaseUrl` | | Used as the `servers` URL; otherwise the request's scheme and host. |

---

## Documenting your own endpoints

Application endpoints are picked up automatically. Add the standard ASP.NET Core metadata to improve them:

```csharp
group.MapGet("/leave-balance", handler)
     .WithName("essLeaveBalance")              // operationId
     .WithSummary("Leave balance of the signed-in employee")
     .WithDescription("Per leave type, for the current year.")
     .WithTags("ESS mobile");
```

`.ExcludeFromDescription()` hides an endpoint. For framework endpoints, add an entry to `OpenApiCatalog.Operations`
(method and OpenAPI path, e.g. `"/api/data/{doctype}/{name}"`).

## Generating a client

```bash
curl -H "Authorization: Bearer $TOKEN" "https://erp.example.com/openapi/v1.json?doctypes=Customer,SalesInvoice" -o frogframe.json
npx @openapitools/openapi-generator-cli generate -i frogframe.json -g typescript-fetch -o ./frogframe-client
```

Generate from an account with the same roles as the integration's API key, so the client contains exactly what the
key can call.
