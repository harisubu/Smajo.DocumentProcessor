# Smajo Document Processor

Purchase order document intelligence engine for Epicor ERP integration. The solution is `Smajo.Epicor.POProcessor`.

## Features

### Document processing

* Extracts the text layer from PDFs with PdfPig.
* Classifies each page as text-based, image-based, mixed, empty or unknown.
* Renders image-based and mixed pages locally with PDFium and recognises them with a local Tesseract engine. OCR
  words are merged with the PDF text, without duplicates.
* Every word carries its origin (`PdfText` or `OCR`), its original coordinates, normalised coordinates (top-left
  origin, 0–1, identical for both origins) and, for OCR words, the engine confidence.

### Purchase order extraction

Deterministic, rules-based extraction with word-level evidence:

* **Header:** PO number, dates, parties, addresses, terms, currency, totals (bare header amounts inherit the resolved
  document currency) and the document type (from a printed "Purchase Order" title); see
  [docs/PurchaseOrderModel.md](docs/PurchaseOrderModel.md) §9.
* **Line items:** table detection and row segmentation (repeated headers, wrapped lines, release sub-tables, page
  breaks, totals), then line number, item code, revision, description, quantity, unit, unit price, pricing quantity,
  line amount and supplier item code, with row provenance (`lineItemRows`). Printed discounts, taxes, delivery dates
  and line currencies are also extracted. OCR input (grid glyphs, dropped line/release numbers) and multi-page tables
  (release schedules and pages without a repeated header) are handled; see §10–11.
* **Consistency validation:** line amount, discount, tax and subtotal arithmetic, reported in `validation` without
  changing any extracted value (OCR misreads are flagged, never corrected). Unlabelled amounts are compared as one
  document-local currency; a mismatch makes the status `RequiresReview`; see §12.

### Review platform

* User accounts with JWT authentication and roles (Administrator, Approver, Viewer).
* Background Worker that processes uploaded documents from a PostgreSQL job queue.
* Review, correction, approval and rejection workflow with optional four-eyes approval and a full audit trail.
* Customer master data, identification mappings and a dashboard.
* Customer rules that can auto-approve or auto-reject documents, with a Shadow mode for safe rollout.
* Sales Order integration outbox with retries (Epicor connectivity not yet included).

All processing runs in-process on internal infrastructure. No cloud, external OCR or AI services are used, and
nothing is downloaded at runtime.

See [docs/Architecture.md](docs/Architecture.md), [docs/TechnicalDecisions.md](docs/TechnicalDecisions.md) and
[docs/Deployment.md](docs/Deployment.md) (PDFium/Tesseract deployment and language data).

## Prerequisites

| Tool | Version |
|---|---|
| .NET SDK | **10.0.x** (10.0.404 or later recommended). `global.json` uses `rollForward: latestFeature`, so SDK 11 is not used; without an SDK 10 the build fails with "A compatible .NET SDK was not found" |
| .NET runtime | 10.0.x (ASP.NET Core 10 runtime for the API) |
| PostgreSQL | 15 or later. Required by the API and Worker; optional for running the unit tests |
| OS | Windows (primary target). Linux and macOS are supported for development; OCR has been verified on Windows x64 only |
| Visual C++ 2015–2022 Redistributable (x64) | Required by the Tesseract native libraries; see docs/Deployment.md |

## Solution layout

```
src/   Domain · Application · Infrastructure · API · Worker
tests/ UnitTests · IntegrationTests · Shared (synthetic PDF generator)
docs/  Architecture.md · TechnicalDecisions.md · Deployment.md · PurchaseOrderModel.md
```

## Build

```powershell
dotnet restore
dotnet build Smajo.Epicor.POProcessor.sln -c Release
```

## Test

```powershell
dotnet test --solution Smajo.Epicor.POProcessor.sln
```

Unit and API tests need no external services and run offline. `dotnet test` needs `global.json` (it selects the
Microsoft.Testing.Platform runner); when it is absent, run the test executables directly (see
[tests/README.md](tests/README.md), which also lists every optional test variable and the fixture approval workflow).

Local tools (`.config/dotnet-tools.json`, `dotnet-ef` 10.0.15, pinned to the EF Core package version) are needed only
for migrations: `dotnet tool restore` installs them from the configured NuGet feed.

**Fixtures:** only allowlisted synthetic or sanitized test documents may be committed; `FixtureProtectionTests` fail
on any other PDF in the working tree. Data-handling and logging rules: [docs/Security.md](docs/Security.md).

### PostgreSQL migration test (optional, needs a disposable database)

`PostgreSqlMigrationTests` (trait `Category=PostgreSQL`) is skipped unless `POPROCESSOR_TEST_POSTGRES` holds a
connection string. When it runs, it applies **all migrations** to that database, creating the database itself if
it does not exist. Never point it at a shared or production database.

**Option A: throwaway Docker container (recommended).** Start Docker Desktop or Rancher Desktop first. If Docker
cannot bind port 55432 ("permission denied"), Windows has reserved it (`netsh int ipv4 show excludedportrange
protocol=tcp`); use another host port, for example `-p 56432:5432`, and the same port in the connection string.

```powershell
# 1. Start a disposable PostgreSQL 17 on port 55432. --rm deletes the container and its data when stopped.
docker run --rm -d --name po-processor-test-db `
  -e POSTGRES_USER=po_test -e POSTGRES_PASSWORD=po_test_only -e POSTGRES_DB=po_processor_test `
  -p 55432:5432 postgres:17-alpine

# 2. Wait until it reports "accepting connections"
docker exec po-processor-test-db pg_isready -U po_test -d po_processor_test

# 3. Run only the PostgreSQL test
$env:POPROCESSOR_TEST_POSTGRES = "Host=localhost;Port=55432;Database=po_processor_test;Username=po_test;Password=po_test_only"
dotnet test --project tests/Smajo.Epicor.POProcessor.IntegrationTests --filter-trait "Category=PostgreSQL"

# 4. Optional: inspect the result
docker exec po-processor-test-db psql -U po_test -d po_processor_test -c "SELECT * FROM po_processor.__ef_migrations_history;"

# 5. Clean up
Remove-Item Env:POPROCESSOR_TEST_POSTGRES
docker stop po-processor-test-db
```

**Option B: an existing PostgreSQL server.** Use a dedicated throwaway database and role, for example
`CREATE ROLE po_test LOGIN PASSWORD '...' CREATEDB;`. Set `POPROCESSOR_TEST_POSTGRES` to
`Host=...;Port=5432;Database=po_processor_test;Username=po_test;Password=...`, run step 3, then
`DROP DATABASE po_processor_test;` afterwards.

Expected result: `total: 1, succeeded: 1`. Without the variable the result is `skipped: 1`.

### OCR tests (real Tesseract engine, needs local language data)

The PDFium tests always run. The Tesseract and end-to-end OCR tests need `eng.traineddata`, which is provisioned per
environment and must not be committed (`.gitignore` excludes `**/tessdata/*.traineddata`; container provisioning:
[docs/Deployment.md](docs/Deployment.md) §8). Download it once into a folder outside the repository, verify its hash
(`tessdata_fast`: `7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2`) and point the tests at it:

```powershell
New-Item -ItemType Directory -Force "$env:LOCALAPPDATA\Smajo\tessdata" | Out-Null
Invoke-WebRequest https://github.com/tesseract-ocr/tessdata_fast/raw/main/eng.traineddata -OutFile "$env:LOCALAPPDATA\Smajo\tessdata\eng.traineddata"
$env:POPROCESSOR_TEST_TESSDATA = "$env:LOCALAPPDATA\Smajo\tessdata"
dotnet test --solution Smajo.Epicor.POProcessor.sln
```

Without the variable, the OCR tests are reported as **skipped** with that reason. The API tests then run with
`Ocr:Enabled=false`. Performance smoke tests carry the trait `Category=Performance`.

### Local-only document tests

Committed real-layout fixtures are sanitized replicas (see `tools/FixtureSanitizer/README.md`). Regression tests on the
unredacted originals run only when `POPROCESSOR_LOCAL_FIXTURES` points to a local folder containing them; otherwise
they are reported as **skipped** with that reason. The folder must be **outside the repository working tree**. With
the sanitizer profiles available, the fixture-protection test also checks that none of their original values appears
anywhere in the repository:

```powershell
$env:POPROCESSOR_LOCAL_FIXTURES   = 'D:\LocalFixtures'
$env:POPROCESSOR_FIXTURE_PROFILES = 'D:\LocalFixtures\FixtureProfiles'
```

## Run the API locally

```powershell
# OCR is enabled by default; the API will not start until it finds the language data.
$env:Tesseract__DataPath = "$env:LOCALAPPDATA\Smajo\tessdata"   # or: $env:Ocr__Enabled = "false"
dotnet run --project src/Smajo.Epicor.POProcessor.API --launch-profile http
```

* Swagger UI: <http://localhost:5080/swagger>
* OpenAPI document: <http://localhost:5080/openapi/v1.json>
* Health: <http://localhost:5080/health>

### Sign in

Every endpoint except `/health` and the OpenAPI document requires a bearer token. Accounts live in PostgreSQL, so
the database must be configured and migrated first (see "Database configuration"). Create the first Administrator
once, through secrets (never a committed file), then restart the API:

```powershell
dotnet user-secrets --project src/Smajo.Epicor.POProcessor.API set "Authentication:BootstrapAdministrator:UserName" "admin"
dotnet user-secrets --project src/Smajo.Epicor.POProcessor.API set "Authentication:BootstrapAdministrator:Email" "admin@example.invalid"
dotnet user-secrets --project src/Smajo.Epicor.POProcessor.API set "Authentication:BootstrapAdministrator:Password" "<a long password>"
# Outside Development a signing key is required (at least 32 bytes):
#   Authentication__Jwt__SigningKey=<random secret>   (environment variable / Kubernetes secret)
```

The bootstrap account is only created while no active Administrator exists. Sign in with
`POST /api/auth/login` (`{ "login": "admin", "password": "..." }`), copy `accessToken` into Swagger UI's
**Authorize** dialog, or send it as `Authorization: Bearer <token>`. Self-registered users
(`POST /api/auth/register`) are Viewers; an Administrator grants roles with `PUT /api/users/{id}/roles`.
Details: [docs/Architecture.md](docs/Architecture.md) §7.1.

Extract text (Administrator or Approver):

```powershell
curl.exe -X POST http://localhost:5080/api/documents/extract-text `
  -H "Authorization: Bearer $token" `
  -F "file=@C:\path\to\order.pdf;type=application/pdf"
```

## Run the Worker

```powershell
dotnet run --project src/Smajo.Epicor.POProcessor.Worker
```

The Worker processes uploaded documents (`POST /api/documents`) from the PostgreSQL job queue: OCR, purchase-order
extraction and persistence. It needs the **same** database and the **same** document store as the API, and validates
the OCR configuration at startup like the API:

```powershell
$env:ConnectionStrings__POProcessorDatabase = "Host=localhost;Port=5432;Database=smajo_po_processor;Username=...;Password=..."
$env:DocumentStorage__RootPath = "D:\POProcessor\documents"      # shared with the API; restrict to the service accounts
$env:Tesseract__DataPath = "$env:LOCALAPPDATA\Smajo\tessdata"    # or: $env:Ocr__Enabled = "false" (digital PDFs only)
```

Upload with the API (`POST /api/documents`, Administrator or Approver; 202 with the document id) and poll
`GET /api/documents/{id}/processing` until `processingStatus` is `Processed` (with `reviewStatus` `PendingReview` or
`NeedsCorrection`) or `ProcessingFailed` (with `processingErrorCode`). Without a running Worker, uploads stay `Queued`.
Settings: `ProcessingQueue:*` (poll interval, lease, attempts, retry delay); details in
[docs/Architecture.md](docs/Architecture.md) §7.2. **Containers:** the bundled PDFium/Tesseract binaries are
Windows-only (docs/Deployment.md §8); on Linux images only digital (text-layer) PDFs can be processed until Linux
native libraries are packaged.

## API overview

**Review (every role):** `GET /api/documents` (search, filters, sort, paging), `GET /api/documents/{id}` (detail with
`allowedActions` and `ETag`), `…/file` (original PDF), `…/pages`, `…/text?page=n`, `…/extraction` (original
extraction), `…/purchase-order` (current values with per-field state, confidence and evidence) and
`…/fields/{fieldPath}/candidates`. Details: [docs/Architecture.md](docs/Architecture.md) §7.2a. The OpenAPI contract
for the Angular front end is [docs/openapi/v1.json](docs/openapi/v1.json); after an API change regenerate it with
`$env:POPROCESSOR_UPDATE_OPENAPI = "1"; dotnet test --project tests/Smajo.Epicor.POProcessor.IntegrationTests --filter-class "*OpenApiDocumentTests"`.
`Workflow:RequireFourEyesApproval` (default `true`) controls the four-eyes rule.

**Review commands (Administrator or Approver)** need the document's `ETag` in `If-Match`: `POST …/{id}/corrections`,
`…/request-correction`, `…/approve`, `…/reject` and `PUT …/{id}/party` (manual customer assignment). Corrections apply
to header and party fields only; line items are read-only. History: `GET …/{id}/corrections`, `…/history`, `…/audit`
and `GET /api/audit-events`. Rules, error codes and the approved snapshot:
[docs/Architecture.md](docs/Architecture.md) §7.2b.

**Customer master and dashboard:** `/api/customers` (list, detail, create, update, identification mappings; changes by
Administrators) and `GET /api/dashboard/summary`, `GET /api/dashboard/trends?days=30`. Details:
[docs/Architecture.md](docs/Architecture.md) §7.2c.

**Customer rules (Administrators):** `/api/rules` (create, versions, Shadow/Active, `…/simulate`, evaluations). Rules
auto-approve or auto-reject once right after processing, only for identified customers and behind guard rails; new
rules start in Shadow mode. Details: [docs/Architecture.md](docs/Architecture.md) §7.2d.

**Sales Order integration** (no Epicor connectivity yet): with `Integration:Enabled` set in the API **and** the
Worker, each approval queues an integration job that the Worker sends to the configured target (`NoOp` for now), with
retries; monitor with `/api/integration/jobs` and `/api/documents/{id}/integration`, retry failed jobs with
`POST /api/integration/jobs/{id}/retry` (Administrators). Details: [docs/Architecture.md](docs/Architecture.md) §7.2e.

## Database configuration

For local development, set the connection string once per project with user secrets
(deployment notes for a local PostgreSQL instance: [deployments/postgresql/README.md](deployments/postgresql/README.md)):

```powershell
$cs = "Host=localhost;Port=5432;Database=smajo_po_processor;Username=...;Password=..."
dotnet user-secrets set "ConnectionStrings:POProcessorDatabase" $cs --project src/Smajo.Epicor.POProcessor.API
dotnet user-secrets set "ConnectionStrings:POProcessorDatabase" $cs --project src/Smajo.Epicor.POProcessor.Worker
```

Credentials are never committed. In production, supply the connection string as an environment variable:

```powershell
$env:ConnectionStrings__POProcessorDatabase = "Host=db;Port=5432;Database=smajo_po_processor;Username=...;Password=..."
```

Migrations:

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/Smajo.Epicor.POProcessor.Infrastructure --startup-project src/Smajo.Epicor.POProcessor.Infrastructure --output-dir Persistence/Migrations
dotnet ef database update     --project src/Smajo.Epicor.POProcessor.Infrastructure --startup-project src/Smajo.Epicor.POProcessor.Infrastructure
dotnet ef migrations script --idempotent --project src/Smajo.Epicor.POProcessor.Infrastructure --startup-project src/Smajo.Epicor.POProcessor.Infrastructure
```

The design-time tooling reads `ConnectionStrings__POProcessorDatabase`.

## Key configuration

| Key | Default |
|---|---|
| `DocumentProcessing:MaxFileSizeBytes` | 20 MiB |
| `DocumentProcessing:MaxPageCount` | 200 |
| `DocumentProcessing:ProcessingTimeoutSeconds` | 60 |
| `TemporaryStorage:RootPath` | `%TEMP%\Smajo.Epicor.POProcessor` |
| `Swagger:Enabled` | `false` (always on in Development) |
| `PageClassification:MinimumWordCount` / `MinimumCharacterCount` | 3 / 20 |
| `PageClassification:MixedContentMinimumCharacterCount` | 100 |
| `PageClassification:SignificantImageCoverageRatio` / `FullPageImageCoverageRatio` | 0.10 / 0.70 |
| `PdfRendering:Dpi` / `PixelFormat` | 300 / `Gray8` |
| `PdfRendering:MaxPixelsPerPage` / `MaxPixelsPerDocument` | 40,000,000 / 500,000,000 |
| `Ocr:Enabled` / `PageContentTypes` | `true` / `["ImageBased","MixedContent"]` |
| `Ocr:MaxConcurrentPages` | 2 |
| `Tesseract:DataPath` / `Languages` | `tessdata` (relative to the app) / `eng` |

The classification rules and thresholds are described in `docs/Architecture.md` §4b and `docs/TechnicalDecisions.md` §6.1.
The rendering and OCR settings are in `docs/TechnicalDecisions.md` §6.2.

## Naming convention

All internal projects, assemblies and namespaces start with `Smajo.Epicor.POProcessor`. The unit tests in
`ArchitectureTests` enforce this rule.
