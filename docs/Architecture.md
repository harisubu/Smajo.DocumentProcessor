# Smajo.Epicor.POProcessor – Architecture

Status: **Phase 5: rules-based purchase-order header extraction** (section 10), built on Phase 4 (canonical purchase-order model, evidence and extraction contracts), Phase 3 (local PDF rendering and OCR), Phase 2 (page classification, coordinate normalisation) and Phase 1 (foundation, digital PDF text extraction)

## 1. Solution architecture

The solution is a **modular monolith** organised with **Clean Architecture** dependency rules. All internally
developed assemblies and namespaces use the root `Smajo.Epicor.POProcessor`.

```
Smajo.Epicor.POProcessor.sln
├── src/
│   ├── Smajo.Epicor.POProcessor.Domain          (no dependencies)
│   ├── Smajo.Epicor.POProcessor.Application     → Domain
│   ├── Smajo.Epicor.POProcessor.Infrastructure  → Application (PdfPig, PDFium, Tesseract, EF Core, Npgsql)
│   ├── Smajo.Epicor.POProcessor.API             → Application, Infrastructure (composition root)
│   └── Smajo.Epicor.POProcessor.Worker          → Application, Infrastructure (composition root)
├── tests/
│   ├── Shared/TestPdfFactory.cs                 (synthetic PDFs via PdfPig's writer, linked into both test projects)
│   ├── Shared/RawPdfBuilder.cs                  (byte-level synthetic PDFs: /Rotate, page boxes, images, invisible text)
│   ├── Shared/SyntheticRaster.cs, SyntheticDocuments.cs (rendered rasters, synthetic scans and mixed pages for OCR tests)
│   ├── Shared/OcrTestEnvironment.cs             (locates local test language data; OCR tests skip with a reason without it)
│   ├── Smajo.Epicor.POProcessor.UnitTests
│   └── Smajo.Epicor.POProcessor.IntegrationTests
└── docs/
```

## 2. Project responsibilities

| Project | Responsibility | Key types |
|---|---|---|
| **Domain** | Core models and invariants. No external libraries. | `Documents/` (`ExtractedDocument`, `ExtractedPage`, `ExtractedWord`, `ExtractedImage`, `PageGraphics`, `ExtractionMethod`), `Geometry/` (`PageBox`, `PageRotation`, `PageGeometry`, `CoordinateFrame`, `NormalizedBoundingBox`), `Classification/` (`PageContentType`, `DocumentContentType`, `PageClassificationRule`, `PageContentEvidence`, `PageClassification`, `DocumentClassification`), OCR facts (`PageOcrResult`, `OcrErrorCode`, `RasterImageInfo`, `PixelBoundingBox`), `PurchaseOrders/` (canonical PO model, field catalogue, evidence, candidates, resolutions, lifecycle; see PurchaseOrderModel.md) |
| **Application** | Use cases, ports (interfaces), options, validation, reading order, normalisation, classification. | `IPdfTextExtractor`, `ITemporaryFileStore`, `IReadingOrderStrategy`, `ICoordinateNormalizer` + `Coordinates/PageCoordinateNormalizer`, `IPdfPageClassifier` + `Classification/RuleBasedPageClassifier`, `PageContentEvidenceCalculator`, `PageClassificationOptions`, `DocumentTextExtractionService`, rendering/OCR ports `IPdfPageRenderer` and `IOcrEngine`, `Ocr/DocumentOcrProcessor`, `OcrWordMapper`, `OcrDuplicateDetector`, `Rendering/RenderSizeCalculator`, `PurchaseOrders/` (`PurchaseOrderExtractionContext`, extraction contracts, JSON contract) |
| **Infrastructure** | Adapters for external libraries and local resources. | `Pdf/PdfPigTextExtractor` (document level), `Pdf/PdfPigPageReader` (page → domain: geometry, words, images, paths), `Rendering/PdfiumPageRenderer`, `Ocr/TesseractOcrEngine`, `Ocr/OcrEnvironmentValidator`, `Storage/FileSystemTemporaryFileStore`, `Persistence/POProcessorDbContext`, migrations |
| **API** | HTTP endpoints, contracts, ProblemDetails error handling, OpenAPI/Swagger UI, auth middleware. | `DocumentsController`, `ExtractTextResponse`, `GlobalExceptionHandler` |
| **Worker** | Generic host for future asynchronous processing. Phase 1: DI setup + idle placeholder service. | `DocumentProcessingWorker` |

## 3. Dependency direction

```
API ─────┐                      ┌──── Worker
         ▼                      ▼
     Infrastructure ──► Application ──► Domain
```

* Domain references nothing.
* Application references only Domain (plus `Microsoft.Extensions.*` abstractions).
* PdfPig, the PDFium and Tesseract native libraries, EF Core and Npgsql are referenced **only** by Infrastructure. No PdfPig type appears in a public
  Infrastructure signature.
* API and Worker reference Infrastructure only to register it (`AddInfrastructure`) – they are composition roots.

These rules are enforced by `UnitTests/Architecture/ArchitectureTests.cs` (assembly references, PdfPig leakage
and the naming convention).

## 4. PDF extraction flow

```
DocumentTextExtractionService.ExtractTextAsync(upload)
 1. PdfUploadValidator.ValidateMetadata    – file name (sanitised), extension, content type, declared size
 2. ITemporaryFileStore.CreateAsync(".pdf") – random GUID name in private temp directory
 3. Copy upload → temp file                – first 1024 bytes checked for "%PDF-" signature,
                                             actual byte count enforced against MaxFileSizeBytes
 4. IPdfTextExtractor.ExtractAsync(path)    – with linked CancellationToken + ProcessingTimeout
      PdfPigTextExtractor:
        PdfDocument.Open (lenient parsing)
        page-count checks (0 pages → NoPages, > MaxPageCount → PageLimitExceeded)
        for each page (cancellation checked between pages): PdfPigPageReader.Read
          geometry      → MediaBox, CropBox, PageRotation, visible Width/Height
          words         → envelope box (visible-page space), IsVisible (render mode), normalised box
          reading order → IReadingOrderStrategy.Arrange
          images        → envelope box, pixel size, inline flag, normalised box (no decoding)
          vector paths  → count only
        → ExtractedDocument(ExtractionMethod.PdfText)
 5. For each page: IPdfPageClassifier.Classify → PageClassification (type + rule + evidence)
    DocumentClassification.FromPages      → document type + per-type page counts
 6. IDocumentOcrProcessor.ProcessAsync (Phase 3, §8) – pages classified ImageBased / MixedContent only:
      render (PDFium) → recognise (Tesseract) → map pixels to page coordinates → drop duplicates → merge
 7. Temp file deleted (await using / DisposeAsync) on success, validation failure, parse failure or cancellation
```

Steps 4–6 share one time limit (`DocumentProcessing:ProcessingTimeoutSeconds`).

## 4a. Coordinate systems

Two coordinate representations are returned side by side. The Phase 1 fields keep their meaning.

### Original coordinates (`x`, `y`, `width`, `height`): visible-page space

| Property | Value |
|---|---|
| Reference box | **CropBox**, clipped to the MediaBox by PdfPig (a CropBox defaults to the MediaBox) |
| Rotation | `/Rotate` is **already applied**: this is the page as displayed |
| Origin | Bottom-left corner of the displayed page |
| Y axis | Up |
| Unit | PDF point (1/72 inch) |
| Page size | `width`/`height` on the page are the visible size, swapped for 90/270° pages |
| Box | Axis-aligned envelope of the (possibly rotated or inverted) PdfPig rectangle |

> **Correction of Phase 1 documentation.** Phase 1 stated that coordinates were raw user space with rotation not
> applied. Measurements on synthetic PDFs with 0/90/180/270° rotation and non-zero MediaBox/CropBox origins show
> that PdfPig 0.1.16 reports letters, words, images and paths in the visible-page space described above. The
> returned values were always in this space. Only the description was wrong. Phase 1 did contain one real bug:
> rotated words were returned as inverted rectangles (Left > Right) and their `x` was taken from `Left`. Phase 2
> uses the envelope of the four corners instead.

Page boxes are returned separately: `mediaBox` and `cropBox` (`x0, y0, x1, y1`) in **unrotated PDF user space**.

### Normalised coordinates (`normalized`): common page space

| Property | Value |
|---|---|
| Origin | Top-left corner of the displayed page |
| X axis / Y axis | Right / Down |
| Unit | Fraction of the displayed page width/height (0.0–1.0) |
| Reference box | CropBox (the same visible page as above) |
| Clipping | Parts outside the page are clipped (`isClipped: true`); fully outside → `normalized: null` |

### Transformation

`PageCoordinateNormalizer` works with an explicit `CoordinateFrame`: origin (Ox, Oy), size (W, H), Y direction and
the clockwise rotation r that remains to be applied.

```
1. u = (x − Ox) / W                     v = (y − Oy) / H               (unit square, unrotated)
2. a = u                                b = 1 − v  (Y-up)   |   b = v  (Y-down)   (top-left origin)
3. clockwise display rotation of each corner:
      0°: (a, b)    90°: (1 − b, a)    180°: (1 − a, 1 − b)    270°: (b, 1 − a)
4. envelope of the transformed corners, clipped to [0, 1]
Inverse (Denormalize): 0°: (x, y)  90°: (y, 1 − x)  180°: (1 − x, 1 − y)  270°: (1 − y, x), then steps 2 and 1 reversed.
```

| Source | Frame |
|---|---|
| PdfPig words and images (Phase 2) | `CoordinateFrame.VisiblePdfPage(width, height)`: origin (0,0), Y up, **r = 0** because PdfPig already rotated |
| Raw PDF user space (e.g. other libraries) | `CoordinateFrame.PdfUserSpace(cropBox, /Rotate)`: origin = CropBox lower-left, Y up, r = /Rotate |
| OCR words on the rendered page image (Phase 3) | `CoordinateFrame.RasterImage(px width, px height)`: origin top-left, Y down, **r = 0** because PDFium renders the page upright (see §8.3) |

Correctness is verified two ways:
1. **Mathematically:** corners, centre, landscape, non-zero origin, all rotations, clipping and the inverse.
2. **End to end:** for every rotation and for offset Media/CropBoxes, the normalised box PdfPig produces must equal
   `Normalize(userSpaceBox, PdfUserSpace(cropBox, rotation))`. Here `userSpaceBox` is measured on an unrotated
   page at the origin. Images match to 1e-6; words match within 1 pt (see TechnicalDecisions known limitations).

### Reading order (initial strategy)

`LineBasedReadingOrderStrategy`:

1. Sort words by top edge (descending), then X.
2. Assign each word to an existing line when the vertical overlap is ≥ 50 % of the smaller height, otherwise start
   a new line.
3. Within a line, order words left-to-right. Words are joined by a space; a gap larger than 2× the line height is
   emitted as a tab (`\t`) to hint at column boundaries. Lines are joined by `\n`.

Word coordinates are never modified, so line grouping, column detection and table reconstruction can be built on
top later.

## 4b. Page and document classification

Each page is classified **independently** from evidence measured on the normalised boxes. The document type is
then **derived from the page results**; there is no single document-wide text flag. Thresholds and their defaults
are documented in TechnicalDecisions §6.1.

**Evidence** (`PageContentEvidence`, returned per page):
- visible and invisible word counts, and letter/digit counts (OCR text layers use text render modes 3/7);
- text coverage (sum of visible word areas) and text extent (the area of the box enclosing all visible words);
- image count, largest-image coverage and total image coverage (CropBox-clipped, capped at 1);
- whether images were inspected, and the vector path count.

**Page rules**, evaluated in order (first match wins). *Sufficient text* means at least `MinimumWordCount` visible
words and at least `MinimumCharacterCount` visible letters/digits.

| # | Condition | Type | Rule |
|---|---|---|---|
| 1 | Images could not be inspected and text is not sufficient | Unknown | `ContentInspectionIncomplete` |
| 2 | Total image coverage ≥ `FullPageImageCoverageRatio`, with sufficient text and ≥ `MixedContentMinimumCharacterCount` visible characters | MixedContent | `TextOverFullPageImage` |
| 3 | Same coverage, sufficient **invisible** text | ImageBased | `FullPageImageWithInvisibleText` |
| 4 | Same coverage, some other text | ImageBased | `FullPageImageWithMinorText` |
| 5 | Same coverage, no text | ImageBased | `FullPageImage` |
| 6 | Total image coverage ≥ `SignificantImageCoverageRatio`, sufficient text | MixedContent | `TextWithSignificantImages` |
| 7 | Same coverage, text not sufficient | ImageBased | `SignificantImagesWithoutSufficientText` |
| 8 | Sufficient text, with minor images (for example a logo or signature) | TextBased | `TextWithMinorImages` |
| 9 | Sufficient text, no images, or images could not be inspected (then `evidence.imagesInspected = false`) | TextBased | `TextOnly` |
| 10 | Sufficient invisible text only | Unknown | `InvisibleTextWithoutSignificantImages` |
| 11 | Some text, but not sufficient | Unknown | `InsufficientText` |
| 12 | Only minor images | Unknown | `MinorImagesOnly` |
| 13 | Vector paths could not be inspected | Unknown | `ContentInspectionIncomplete` |
| 14 | Vector paths only (outlined text, drawings) | Unknown | `VectorGraphicsOnly` |
| 15 | Nothing at all | Empty | `NoContent` |

Images and text drawn through Form XObjects are included, as are inline images (verified by tests).
A page is never called ImageBased merely because it has no text; image coverage is required. A digital PO with a
logo stays TextBased. A scan with an OCR text layer is ImageBased, and its words are returned with `isVisible: false`.

**Document rules** (`DocumentClassification.FromPages`):
1. All pages Empty → Empty.
2. Set Empty and Unknown pages aside; if none remain → Unknown.
3. All remaining pages TextBased → TextBased; all ImageBased → ImageBased.
4. Otherwise (TextBased and ImageBased pages together, or any MixedContent page) → MixedContent.

`pageCounts` always reports every type, including Unknown pages, so they can be routed for review.

## 5. API request/response flow

```
POST /api/documents/extract-text  (multipart/form-data, field "file")
  Kestrel MaxRequestBodySize / FormOptions.MultipartBodyLengthLimit  (MaxFileSizeBytes + 64 KiB)
  → [ApiController] model validation (missing file → 400)
  → [Consumes("multipart/form-data")] (other bodies → 415)
  → DocumentsController → IDocumentTextExtractionService
  → ExtractTextResponseMapper → 200 JSON (Phase 1 fields + additive Phase 2 fields: classification,
    normalizedCoordinateSystem, page mediaBox/cropBox/images/classification, word isVisible/normalized
    + additive Phase 3 fields: extractionMethods, ocr, pixelCoordinateSystem, page ocr/extractionMethods,
    word extractionMethod/pixelBounds)
  Exceptions → GlobalExceptionHandler → application/problem+json
```

| Condition | Status | `errorCode` |
|---|---|---|
| Missing file field | 400 | (model validation) |
| Missing file name / wrong extension | 400 | `MissingFileName` / `UnsupportedFileExtension` |
| Empty file | 400 | `EmptyFile` |
| Content is not a PDF | 400 | `InvalidFileSignature` |
| Content type not allowed | 415 | `UnsupportedContentType` |
| File larger than `MaxFileSizeBytes` but request body within the transport limit (`MaxFileSizeBytes` + 64 KiB) | 413 | `FileTooLarge` |
| Request body larger than the transport limit | 400 | (model validation: "Request body too large"); the body is not buffered |
| Corrupted / encrypted / no pages / too many pages / timeout | 422 | `InvalidPdf`, `EncryptedPdf`, `NoPages`, `PageLimitExceeded`, `ProcessingTimeout` |
| OCR environment unavailable at runtime (native library cannot be loaded, language data unusable) | 503 | `RendererUnavailable`, `EngineUnavailable`, `LanguageDataMissing` |
| OCR fails on individual pages | **200** | partial result: page `ocr.status = Failed` + `ocr.errorCode`; document `ocr.isPartial = true` |
| Anything else | 500 | – generic message only |

ProblemDetails always contains `traceId`. Internal exception messages and stack traces are never returned.

## 6. PostgreSQL integration

* `POProcessorDbContext` (schema `po_processor`, history table `po_processor.__ef_migrations_history`).
* Connection string name: `POProcessorDatabase`. Production: environment variable
  `ConnectionStrings__POProcessorDatabase`. Development: `appsettings.Development.json` (no password; supply via
  user-secrets or environment variable).
* The connection string is resolved lazily when a `DbContext` is first requested, so the API and all PDF tests run
  without a database.
* Baseline migration `InitialCreate` only creates the schema.
* PDF binaries are never stored in PostgreSQL; they will live on internal file storage.
* `DesignTimeDbContextFactory` supports `dotnet ef` without starting a host.

### 6.1 Document review data model (Phase 1B, migration `AddDocumentReviewPlatform`)

Schema only; nothing reads or writes these tables yet (Phases 1C–1H). Persistence entities live in
`Infrastructure/Persistence/Entities`, their mappings in `Persistence/Configurations`; status enums are Domain types
(`Domain/Workflow`, `Domain/Documents/DocumentStorage.cs`, `Domain/Customers`, `Domain/Identity/Roles`).

| Layer | Tables | Rules |
|---|---|---|
| Identity | `users`, `roles` (seeded: Administrator 1, Approver 2, Viewer 3), `user_roles`, `refresh_tokens` | unique normalised user name and e-mail; refresh tokens stored as SHA-256 hashes only |
| Customers (we are the seller; the PO's buyer is our customer) | `customers` (Epicor company / CustID / CustNum), `customer_identification_mappings` (configurable `FieldPath` → customer) | one local customer per Epicor customer; one customer per mapped value |
| Originals (immutable) | `purchase_order_documents` (aggregate root, statuses, xmin concurrency), `document_files` (original PDF + text extraction, SHA-256, storage key), `processing_jobs`, `extraction_results` (exact extraction JSON, jsonb) | one original PDF per document; at most one open job per document |
| Current values | `purchase_order_headers`, `purchase_order_lines` | `numeric` without scale (printed scale preserved); parties/addresses as jsonb DTOs |
| History (append-only) | `purchase_order_corrections`, `document_status_transitions`, `approved_snapshots`, `audit_events` (no foreign keys) | mandatory comments for corrections, rejections and correction requests; one **active** approval per customer + normalised customer PO number (`ux_approved_snapshots_customer_po`) |

Conventions:
* snake_case identifiers, applied by `ModelConventions.ApplySnakeCaseNames` (no package); names over 63 characters
  or truncated by EF fail the model build; foreign keys are named `fk_{table}_{columns}`;
* enums stored as their member names (text) with a CHECK constraint per column, so members must never be renamed;
* review, processing and integration statuses are separate columns; integration never changes the review status;
* documents and history are never deleted (`ON DELETE RESTRICT`; documents are archived via `archived_at`).

Database-enforced immutability (hand-written SQL in the migration): `po_processor.reject_modification()` rejects
UPDATE, DELETE and TRUNCATE on `document_files`, `extraction_results`, `purchase_order_corrections`,
`document_status_transitions` and `audit_events` (SQLSTATE 23001). `po_processor.guard_approved_snapshot()` allows only
the deactivation of an approved snapshot (`is_active` true → false, every other column unchanged), which releases its
business key. The migration's `Down` drops the tables and both functions. Integration tables
(`integration_jobs`, `integration_attempts`, `sales_order_links`) and customer rule tables follow in Phases 1G/1H.

## 7. Security controls

### 7.1 Authentication and authorisation (Phase 1C)

| Element | Implementation |
|---|---|
| Accounts | `users` / `user_roles` (Phase 1B tables); use cases in `Application/Identity` (`AuthenticationService`, `UserAdministrationService`, `AdministratorBootstrapService`) behind ports (`IUserStore`, `IRefreshTokenStore`, `IPasswordHasher`, `IAccessTokenIssuer`, `IAuditWriter`, `IUnitOfWork`); EF stores in `Infrastructure/Persistence/Stores`; JWT, hasher and current user in `API/Security`. Registered by `AddAccountManagement` (API only; the Worker does not need it) |
| Passwords | ASP.NET Core Identity `PasswordHasher` (PBKDF2-HMAC-SHA512, salted; shared framework, no package). Policy: 12–256 characters, not the user name (length-based, no composition rules) |
| Access token | JWT, HMAC-SHA256, 15 minutes; claims `sub`, `name`, `role`, `sstamp`, `jti`; issuer/audience/lifetime/signature validated, 30 s clock skew. Signing key from the secret `Authentication__Jwt__SigningKey` (≥ 32 bytes); required outside Development, a random per-process key in Development |
| Refresh token | 256-bit random, stored only as SHA-256 hex, 14 days, HTTP-only `Secure` `SameSite=Strict` cookie `po_refresh` limited to `/api/auth`. Rotated on every refresh (conditional revoke in one transaction, so two concurrent refreshes cannot both succeed); presenting a rotated token revokes the whole family. Revoked on logout, password change, role change and deactivation |
| Login | User name or e-mail. One generic 401 `InvalidCredentials` for unknown user, wrong password, locked and inactive accounts (unknown users are hashed against a dummy hash for similar timing). Lockout after 5 failures for 15 minutes |
| Registration | Always **Viewer**; the request has no role field and extra JSON properties are ignored. Can be disabled (`Authentication:AllowSelfRegistration`) |
| Elevation | Only `PUT /api/users/{id}/roles` (Administrator). The last active Administrator cannot be demoted or deactivated |
| First Administrator | `Authentication:BootstrapAdministrator:*` from secrets/environment, created at startup only while no active Administrator exists |
| Authorisation | Fallback policy: every endpoint requires an authenticated user (`/health` and the OpenAPI document are anonymous). Endpoints require **permissions** (`Application/Identity/Permissions.cs`), mapped from roles in one place. The existing `extract-*` endpoints require `documents.extract` (Administrator, Approver) |
| Abuse protection | Fixed-window rate limit on register/login/refresh (default 10 per minute per remote IP; 429) |
| CORS | `Cors:AllowedOrigins` (Development: `http://localhost:4200`), credentials allowed, `ETag`/`Location` exposed |
| Audit | `audit_events` in the same transaction: registration, creation, login success/failure, lockout, logout, password change, role change, (de)activation, refresh-token reuse, bootstrap. Never passwords, hashes or tokens |
| Logs | Outcomes and reason codes only; never user names, e-mail addresses, passwords or tokens |

| Endpoint | Access |
|---|---|
| `POST /api/auth/register`, `/login`, `/refresh`, `/logout` | anonymous (register/login/refresh rate-limited) |
| `GET /api/auth/me`, `POST /api/auth/change-password` | authenticated |
| `GET/POST /api/users`, `GET /api/users/{id}`, `PUT /api/users/{id}/roles`, `POST /api/users/{id}/activate|deactivate`, `GET /api/roles` | `users.manage` (Administrator); responses carry `ETag`, changes accept `If-Match` (412 on mismatch) |
| `POST /api/documents/extract-text`, `/extract-purchase-order` | `documents.extract` (Administrator, Approver) |

### 7.2 Document intake and background processing (Phase 1D)

```
POST /api/documents (Administrator, Approver)                       Worker (DocumentProcessingWorker, one job at a time)
  PdfUploadValidator (name, type, declared size)                      claim: UPDATE … WHERE id = (SELECT … FOR UPDATE SKIP LOCKED)
  stream → IDocumentFileStore (CreateNew, read-only)                         pending & due, or running with an expired lease
    %PDF- signature, actual size, SHA-256                             open the stored original PDF
  one commit: document (Queued) + original file + pending job          IDocumentTextExtractionService   (unchanged pipeline)
              + audit Document.Uploaded (+ DuplicateDetected)          IPurchaseOrderExtractor with the real DocumentId
  202 + Location /api/documents/{id}/processing                       write text-extraction artifact (gzip JSON, read-only)
                                                                      one commit: text file, extraction_results (immutable),
GET /api/documents/{id}/processing (all roles)                          current header/lines, customer match, initial review
                                                                        status, transitions, audit Document.Processed, job done
```

* **Storage keys** come from ids only: `documents/yyyy/MM/{documentId}/original.pdf` and
  `…/text-{extractionId}.json.gz`. The file store resolves keys strictly inside `DocumentStorage:RootPath`, never
  overwrites (`FileMode.CreateNew`) and makes files read-only. If a database commit fails, the file written for it
  is removed, so no orphan remains. **The API and the Worker must share the same store** (in Kubernetes a
  ReadWriteMany volume).
* **Text-extraction artifact:** exactly the `ExtractTextResponse` shape of `POST /api/documents/extract-text`
  (`Application/Documents/Serialization`, moved from the API project in Phase 1D, wire format unchanged). Evidence
  word references (`words[] { pageNumber, wordIndex }`) resolve against it.
* **Initial review status:** extraction `Completed` → `PendingReview`; `PartiallyCompleted`, `RequiresReview` or
  `Failed` → `NeedsCorrection`.
* **Customer identification** (`CustomerMatcher`): enabled mappings of active customers, by priority; the first
  priority level with a match decides (one customer → `Matched`, several → `Conflict`), otherwise `Unidentified`.
  Match types `Exact`, `NormalizedText`, `TaxId` (separators and country prefix ignored), `EmailDomain`.
* **Duplicates:** a byte-identical earlier upload (same SHA-256) is reported in `duplicateOfDocumentIds` and audited,
  not rejected. Duplicate **Sales Orders** are prevented later by the customer + PO-number key at approval.
* **Failures:** validation and PDF errors (`InvalidPdf`, `EncryptedPdf`, `PageLimitExceeded`, `ProcessingTimeout`, …)
  fail permanently (`ProcessingFailed` + error code). Environment errors (OCR engine or language data unavailable,
  database or storage errors) are retried with exponential back-off (`ProcessingQueue:MaxAttempts`, default 3,
  first delay 30 s), then fail. A crashed worker's job is claimed again after `ProcessingQueue:LeaseMinutes`.
* **Same extraction everywhere:** the Worker's `PurchaseOrderExtraction` settings (layout profiles) must equal the
  API's; a unit test compares both `appsettings.json` files.
* Not yet: reprocessing a document that already has current values (explicit later feature).

### 7.2a Document retrieval for review (Phase 1E)

All endpoints are read-only and require `documents.read` (every role). `DocumentRetrievalService` (Application) reads
through `IDocumentQueries` (Infrastructure `EfDocumentQueries`, untracked) and `IDocumentFileStore`. The OpenAPI
contract for the Angular repository is published as [docs/openapi/v1.json](openapi/v1.json). `OpenApiDocumentTests`
fails when it is out of date and regenerates it when `POPROCESSOR_UPDATE_OPENAPI=1` is set.

| Endpoint | Returns |
|---|---|
| `GET /api/documents` | Paged list. Filters: `search` (contains: file name, customer PO number (normalised), buyer, supplier, customer name), `processingStatus` / `reviewStatus` / `integrationStatus` / `customerMatchStatus` (repeatable), `customerId`, `uploadedFrom`/`uploadedTo`, `orderDateFrom`/`orderDateTo`, `isCorrected`, `ocrConfidenceBelow`, `includeArchived`. Sort `UploadedAt` (default, descending), `StatusChangedAt`, `PurchaseOrderNumber`, `OrderDate`, `BuyerName`, `FileName`, `MinOcrConfidence`. Paging: `page`, `pageSize` (1–100, default 25). |
| `GET /api/documents/{id}` | Detail: statuses, header summary, users, original file, current extraction, `allowedActions`, `actionBlockers`, `eTag` (also the `ETag` header; `If-None-Match` → 304). |
| `GET …/{id}/file` | The original PDF, unchanged (inline; `download=true` → attachment; range requests; ETag = SHA-256). |
| `GET …/{id}/pages` | Page list of the stored text extraction (no words). |
| `GET …/{id}/text?page=1&page=2` | The stored text extraction (`ExtractTextResponse`, words with coordinates), optionally limited to pages. |
| `GET …/{id}/extraction` | The original extraction run: metadata, engine info and the unchanged result in the `PurchaseOrderExtractionJson` format. |
| `GET …/{id}/purchase-order` | The current purchase order plus `fields[]`: per field current and original value, `source` (`Extraction`, `Correction`, `None`), extraction `state`, OCR confidence, selected candidate, candidate count, evidence, last correction; `lineItemRows`; `eTag`. |
| `GET …/{id}/fields/{fieldPath}/candidates` | Every candidate of one field with decision, evidence and confidences (unknown path → 400). |

* **Allowed actions** (`DocumentActionPolicy`, enforced again by the Phase 1F commands): `correct` and `reject` while
  `PendingReview` or `NeedsCorrection`; `requestCorrection` and `approve` while `PendingReview`; only for processed,
  non-archived documents and only with the matching permission. **Approval blockers** (listed in `actionBlockers`):
  missing or ambiguous customer PO number (decision D4) and four-eyes (`Workflow:RequireFourEyesApproval`, default
  `true`, decision D3: a user who corrected the document cannot approve it).
* **Indexes** (migration `AddDocumentRetrievalIndexes`): extension `pg_trgm` with GIN trigram indexes for the
  contains-search (`original_file_name`, `normalized_purchase_order_number`, `buyer_name`, `supplier_name`) and
  `status_changed_at` for sorting. `pg_trgm` is a trusted extension (PostgreSQL 13+): the database owner can create
  it without superuser rights.
* **Large documents:** the text artifact is read from the file store per request; `page` keeps `…/text` small.

### 7.2b Review workflow, history and audit (Phase 1F)

`ReviewService` (Application) runs each command as one commit: version check, transition check, current values,
status transition, corrections, approved snapshot, and audit event. `IReviewStore` is implemented by
`EfReviewStore`. Every command requires the document's ETag in **`If-Match`**: without it the response is 428, and
when the document has changed since it was read the response is 412 (xmin concurrency token). The response is the
updated document detail with its new ETag.

| Endpoint | Permission | Transition | Comment |
|---|---|---|---|
| `POST …/{id}/corrections` `{ comment, corrections: [{ field, value \| candidateId }] }` | `documents.correct` | `PendingReview`/`NeedsCorrection` → `PendingReview` | required |
| `POST …/{id}/request-correction` `{ comment }` | `documents.approve` | `PendingReview` → `NeedsCorrection` | required |
| `POST …/{id}/approve` `{ comment? }` | `documents.approve` | `PendingReview` → `Approved` | optional |
| `POST …/{id}/reject` `{ comment }` | `documents.reject` | `PendingReview`/`NeedsCorrection` → `Rejected` | required |
| `PUT …/{id}/party` `{ customerId, comment }` | `documents.correct` | none; customer `ManuallyAssigned` | required |
| `GET …/{id}/corrections`, `GET …/{id}/history` | `documents.read` | – | – |
| `GET …/{id}/audit`, `GET /api/audit-events` (filters `eventType`, `entityType`, `entityId`, `documentId`, `actorUserId`, `from`, `to`; paged) | `audit.read` | – | – |

* **Corrections** are made by value (`FieldValueDto`; `null` clears the field) or by choosing an extraction
  candidate (`candidateId`, which keeps the evidence link). A row in `purchase_order_corrections` stores the original,
  previous and corrected value. Unchanged values are skipped. Decision **D12 (confirmed):** only header and party fields can be corrected. Line items and releases are
  read-only: they cannot be edited, added or removed (400 `LineItemsReadOnly`); a PO with wrong line values is
  rejected. `fields[].isEditable` in `…/purchase-order` tells the UI which fields can be corrected. Corrections never approve.
* **Approval** is refused with 409 `CustomerPoNumberMissing`/`CustomerPoNumberAmbiguous` (D4), with 403
  `FourEyesApproval` when `Workflow:RequireFourEyesApproval` is set and the user made any correction (D3), and with
  409 `DuplicatePurchaseOrder` (plus `relatedDocumentId`) when an active approved snapshot already has the same
  business key. Approval writes `approved_snapshots`, which holds the current values as `PurchaseOrderDto` JSON, its
  SHA-256 and the business key `customer:{id}`. Without an assigned customer the key is `unmapped:{normalised buyer
  name}`, or `unmapped:document:{id}` when there is no buyer name. The unique index on active snapshots enforces the
  same rule if two approvals race. The integration status stays `NotRequested` until Phase 1H.
* **Errors:** `ReviewException` is mapped to ProblemDetails with `errorCode`: `CommentRequired`, `InvalidCorrection`,
  `CustomerNotFound` (400), `FourEyesApproval` (403), `InvalidTransition`, `CustomerPoNumberMissing`/`Ambiguous`,
  `DuplicatePurchaseOrder` (409), `PreconditionRequired` (428).
* **Transactions (R11):** each command is a single `SaveChanges`, so it is atomic without an explicit transaction and
  the retrying execution strategy applies unchanged.
* Audit events: `Document.Corrected` (batch id, comment, previous and corrected value per field),
  `Document.CorrectionRequested`, `Document.Approved` (snapshot id, key, hash), `Document.Rejected`,
  `Document.CustomerAssigned`.

### 7.2c Customer master and dashboard (Phase 1G-1)

**Customers** (`CustomerAdministrationService`, `EfCustomerStore`). Every role can read them, because the reviewer
needs the list for manual assignment. Only Administrators (`customers.manage`) can change them, and every change is
audited (`Customer.Created`, `Customer.Updated`, `CustomerMapping.Added`, `CustomerMapping.Updated`). Customers are
deactivated, never deleted.

| Endpoint | Purpose |
|---|---|
| `GET /api/customers?search=&includeInactive=&page=&pageSize=` | Paged list sorted by name (search in name, code, Epicor customer id), with mapping and document counts |
| `GET /api/customers/{id}` | Customer with its identification mappings (`ETag`) |
| `POST /api/customers` `{ code, name, epicorCompany?, epicorCustId?, epicorCustNum? }` | Create (code unique → 409; immutable) |
| `PUT /api/customers/{id}` `{ name, isActive, epicor… }` | Update; optional `If-Match` (412) |
| `POST /api/customers/{id}/mappings` `{ sourceField, matchType, matchValue, priority, isEnabled }` | Add an identification mapping. `sourceField` must be a header or party field (for example `buyer.name`, `buyer.taxRegistrationId`); match types `Exact`, `NormalizedText`, `TaxId`, `EmailDomain`. The same field, type and value can map to only one customer (409). |
| `PUT /api/customers/{id}/mappings/{mappingId}` `{ priority, isEnabled }` | Change priority or enable/disable. To change the value, add a new mapping. |

Mappings apply to documents processed afterwards. Already processed documents keep their match, and a wrong match is
fixed with `PUT /api/documents/{id}/party`.

**Dashboard** (`DashboardService`, `EfDashboardQueries`: parameterised SQL aggregations; `dashboard.read`, every
role). Days are UTC calendar days, and archived documents are excluded.

* `GET /api/dashboard/summary` shows the current workload: awaiting review, needs correction, awaiting action (both),
  approved, rejected, corrected, in processing, processing failed, integration failed, documents awaiting action by
  age since their last status change (< 1 day, 1–3, 3–7, > 7 days), and the oldest pending timestamp.
* `GET /api/dashboard/trends?days=30` (or `from`/`to`, inclusive, at most 366 days) shows uploads per day, decisions
  per day (manual and automatic approve/reject), volume per customer including "Unassigned" (with approved, rejected
  and awaiting counts), and the distribution of the lowest field OCR confidence (< 0.5, 0.5–0.7, 0.7–0.9, ≥ 0.9,
  and "not applicable" for PDF text, risk R9).

### 7.2d Customer rules (Phase 1G-2)

Rules automatically approve or reject a customer's purchase orders. Release 1 decisions: both actions are allowed.
Rules run **once, right after processing** (`RuleEngine`, called by `DocumentProcessingService` after the processing
commit), so a corrected document is always approved by a person (D6). Rules run only when a mapping identified the
customer (`Matched`); unidentified, conflicting and manually assigned documents stay in manual review. A rule failure
never fails processing.

* **Model** (migration `AddCustomerRules`): `customer_rules` holds the customer, name, action (`AutoApprove`,
  `AutoReject`), mode (`Active`, `Shadow`), priority and enabled flag. `customer_rule_versions` (append-only) holds
  the conditions (jsonb), the reject reason and the effective period. `rule_evaluations` (append-only) records every
  evaluation with its outcome, condition results and guard failures. `approved_snapshots.approved_by` is null for an
  automatic approval, and `approved_by_rule_version_id` names the rule version instead (check: exactly one of the
  two). Automatic transitions use actor `Rule` with `rule_version_id`.
* **Conditions** (all must hold) cover header and party fields (amounts compare their value, dates use ISO format,
  text ignores case) and the document facts `document.minOcrConfidence`, `.lineCount`, `.warningCount`,
  `.extractionStatus` and `.validationOutcome`. Operators: `Equals`, `NotEquals`, `Contains`, `StartsWith`, `In`,
  `NotIn`, `LessThan`, `LessOrEqual`, `GreaterThan`, `GreaterOrEqual`, `Exists`, `NotExists`. A missing value only
  satisfies `NotExists`. Numbers use the invariant form (`1000.00`; `1,000` is refused). A rule has 1 to 20
  conditions; line-item fields cannot be used.
* **Guard rails** (`RuleGuards`): no automatic action on a corrected document or an unidentified customer.
  *Auto-approve* additionally needs: status `PendingReview` (extraction complete), a customer PO number, no
  `Ambiguous`, `LowConfidence` or `Rejected` field, validation not `Failed`, and no active approval of the same
  customer PO. *Auto-reject* needs an open review and a `rejectReason` (it becomes the rejection comment).
* **Order:** enabled rules with a version effective now are evaluated by priority. All of them are recorded, and only
  the first applicable *active* rule acts. Outcomes: `Applied`, `ShadowMatched`, `NotMatched`, `BlockedByGuard`,
  `Superseded`. New rules default to **Shadow**.
* **API** (`rules.manage`, Administrators; audited as `Rule.Created`, `Rule.Updated`, `Rule.VersionAdded`, and
  `Document.AutoApproved`/`Document.AutoRejected` with actor `Rule`):

| Endpoint | Purpose |
|---|---|
| `GET /api/rules?customerId=` · `GET /api/rules/{id}` | List; detail with all versions (`ETag`) |
| `POST /api/rules` `{ customerId, name, action, conditions[], mode?, priority?, isEnabled?, rejectReason?, effectiveFrom?, effectiveTo? }` | Create the rule and its version 1 |
| `PUT /api/rules/{id}` `{ name, mode, priority, isEnabled }` | Metadata, for example Shadow → Active (optional `If-Match`) |
| `POST /api/rules/{id}/versions` `{ conditions[], rejectReason?, effectiveFrom?, effectiveTo?, comment? }` | New version; earlier versions are unchanged |
| `POST /api/rules/{id}/simulate?days=30&versionId=` | Dry run over the customer's documents processed in that period (≤ 500), with their values at processing time; nothing is written |
| `GET /api/rules/{id}/evaluations` · `GET /api/documents/{id}/rule-evaluations` (every role) | Recorded evaluations |

### 7.2e Sales Order integration readiness (Phase 1H)

Target: an Epicor **Sales Order** per approved customer PO, with the customer PO number as the order reference.
There is no Epicor connectivity yet. The real adapter (REST, `Erp.BO.SalesOrderSvc`) will implement
`ISalesOrderGateway`; until then the only target is **NoOp**.

* **Outbox:** when `Integration:Enabled` is `true`, every approval, whether by a user or a rule, writes an
  `integration_jobs` row in the same commit as the approval and its snapshot. The document's integration status
  becomes `IntegrationPending`, with transition action `IntegrationRequested`. The `idempotency_key` (document id +
  snapshot hash) is unique, so the same approval is never queued twice. With `Enabled: false` (the default) approvals
  queue nothing and the integration status stays `NotRequested`.
* **Worker** (`IntegrationWorker` → `IntegrationProcessingService`): claims due jobs with
  `FOR UPDATE SKIP LOCKED` (a crashed worker's lease expires) and sets the document to `IntegrationInProgress`. It
  sends the **frozen approved snapshot**, never live values. Steps per attempt:
  1. Check the customer (snapshot customer, current master data): it must be assigned and must have an Epicor customer
     id or number. Otherwise the job fails permanently with `CustomerNotAssigned` or
     `CustomerEpicorReferenceMissing`. The reference is resolved at integration time, not at approval.
  2. `FindExistingAsync(idempotencyKey)`: an order created by an interrupted earlier attempt is reused, never
     duplicated.
  3. `SubmitAsync`.

  Every attempt is recorded in `integration_attempts` (append-only). Temporary failures (unexpected errors,
  unreachable target) are retried after `RetryDelaySeconds` × 2^(attempt−1), up to `MaxAttempts`; then, or on a
  permanent failure, the job is `Failed` and the document `IntegrationFailed`. Success stores the external reference
  on the job, and the document becomes `Integrated`. **The review status is never changed:** an integration failure
  cannot undo an approval.
* **NoOp target:** sends nothing. It accepts an order that has a customer PO number and at least one line, and returns
  the reference `noop:{idempotency key}`, which can never be mistaken for an Epicor Sales Order number. An order
  without lines fails permanently (`OrderIncomplete`).
* **API:** `GET /api/integration/jobs?status=` and `GET /api/integration/jobs/{id}` (with attempts), and
  `GET /api/documents/{id}/integration` (`integration.read`, every role). `POST /api/integration/jobs/{id}/retry`
  (`integration.retry`, Administrators; only `Failed` jobs) gives a fresh set of attempts, with transition
  `IntegrationRetried` and audit `Integration.RetryRequested`. Audit also records `Integration.Succeeded` and
  `Integration.Failed`. The dashboard already counts `IntegrationFailed`.
* **Settings** (`Integration`, identical in API and Worker): `Enabled` (false), `Target` (`NoOp`; validated at
  start), `PollIntervalSeconds` (10), `LeaseMinutes` (10), `MaxAttempts` (5), `RetryDelaySeconds` (60).
* Still open for the real adapter: idempotent lookup in Epicor (for example by customer PO number + customer), part
  cross-reference (customer part → Epicor part), ship-to (D15: the customer's Epicor default), REST credentials.

### 7.3 Document processing controls

* All processing is in-process; no external HTTP calls, cloud OCR, or telemetry exporters.
* Uploaded file name and MIME type are untrusted: content signature and actual size are verified.
* Temp files: random names, `CreateNew`, `FileShare.None`, owner-only permissions on Unix, inherited per-user ACL
  under `%TEMP%` on Windows; always deleted after processing.
* Logs contain only correlation id, size, page count, duration and exception **type** – never file names or content.
* Server header disabled; request body limits enforced; HSTS outside Development.
* Rendering and OCR run in-process with locally deployed native libraries (PDFium, Tesseract). Nothing is
  downloaded at runtime; language data must be installed beforehand and is validated at startup.
* Rendered page images live only in process memory (unmanaged buffers freed after OCR); they are never written to
  disk, logged or returned. OCR logs contain page numbers, pixel sizes, word counts, durations and error codes only,
  never recognised text.
* The PDFium build has no JavaScript (V8) or XFA support, so active content embedded in a PDF cannot run.
* The native Tesseract library may print its own diagnostics to the process's standard error, for example when
  language data cannot be opened. These messages come from the engine, not from application logging, and contain
  file paths of the language data but never recognised text (based on Tesseract's behaviour; not exhaustively
  verified).

## 8. Rendering and OCR (Phase 3)

### 8.1 Components

| Layer | Type | Responsibility |
|---|---|---|
| Application/Abstractions | `IPdfPageRenderer`, `IPdfRenderingSession`, `RenderedPageImage` | Render one page at a time; the caller owns and disposes the image |
| Application/Abstractions | `IOcrEngine`, `OcrRecognitionResult`, `OcrRecognizedWord` | Recognise words (text, pixel box, confidence 0..1, block/line index) |
| Application/Rendering | `PageRenderingOptions`, `RenderSizeCalculator` | DPI and pixel-limit policy, shared by renderer and pipeline |
| Application/Ocr | `DocumentOcrProcessor` (`IDocumentOcrProcessor`) | Page selection, sequential render → OCR → merge, failure isolation, pixel budget |
| Application/Ocr | `OcrWordMapper` | Raster pixels → visible-page points and normalised space |
| Application/Ocr | `OcrDuplicateDetector` | Conservative PDF-text vs OCR duplicate removal (§8.4) |
| Application/Ocr | `OcrConcurrencyLimiter`, `OcrProcessingOptions` | Process-wide bound on pages in flight; pipeline policy |
| Application/Exceptions | `OcrProcessingException` (`OcrErrorCode`) | Typed failures; environment vs page-level |
| Domain/Documents | `PageOcrResult`, `PageOcrStatus`, `OcrErrorCode`, `RasterImageInfo`, `RasterPixelFormat` | Page-level OCR facts (no text) |
| Domain/Geometry | `PixelBoundingBox` | OCR word box in raster pixels |
| Infrastructure/Rendering | `PdfiumPageRenderer`, `PdfiumLibrary`, `NativeRenderedPageImage`, `PdfiumOptions` | PDFium C API binding, progressive rendering, unmanaged pixel buffers |
| Infrastructure/Ocr | `TesseractOcrEngine`, `TesseractEngine`, `TesseractLibrary`, `TesseractOptions`, `OcrEnvironmentValidator` | Tesseract C API binding, engine pool, startup validation |
| Infrastructure/Native | `NativeLibraryLocator` | Loads native DLLs from explicit local paths only |

The Domain changes are additive: `ExtractedWord.ExtractionMethod` (default `PdfText`) and `PixelBounds`,
`ExtractedPage.Ocr` (default `NotRequired`) and `ExtractionMethods`, `ExtractedDocument.HasOcrFailures`,
`ExtractionMethods` and `WithPages`.

### 8.2 Per-page processing

```
DocumentOcrProcessor.ProcessAsync(path, document, classification)
  targets = pages whose classification ∈ Ocr:PageContentTypes (default ImageBased, MixedContent)
  none → document unchanged           Ocr:Enabled = false → targets marked Skipped
  IPdfPageRenderer.OpenAsync(path)    RendererUnavailable → throw (503); cannot open → targets Failed(RenderingFailed)
  for each page, in order (sequential):
    TextBased / Empty / Unknown (not targeted) → unchanged, ocr.status = NotRequired
    RenderSizeCalculator → pixel budget check (MaxPixelsPerDocument) → Failed(DocumentPixelLimitExceeded)
    OcrConcurrencyLimiter.Acquire (Ocr:MaxConcurrentPages across all requests)
    session.RenderPageAsync  → RenderedPageImage (unmanaged Gray8 buffer)
    page-size cross-check PDFium vs PdfPig (±Ocr:PageSizeTolerancePoints) → Failed(PageGeometryMismatch)
    IOcrEngine.RecognizeAsync → words in pixels
    image disposed (buffer freed) ─────────────────────────────── at most one bitmap per document
    OcrWordMapper → ExtractedWord(ExtractionMethod.Ocr, pixelBounds, confidence, normalised)
    MinimumWordConfidence filter → OcrDuplicateDetector.Filter(PDF words, OCR words)
    merged = PDF words + new OCR words → IReadingOrderStrategy.Arrange → page text
    ocr = Completed(raster, languages, recognised/added/duplicate counts, mean confidence, duration)
  page-level OcrProcessingException → page Failed(errorCode), PDF words kept, continue with next page
  environment error / cancellation / document timeout → abort the document
```

Page and document `extractionMethod`: a page is `"OCR"` when OCR completed and every word on it came from OCR;
otherwise `"PdfText"`. The document is `"OCR"` only when every page is. `extractionMethods` lists all origins
present, and each word carries its own `extractionMethod`. Digital documents are byte-for-byte unaffected:
their pages are never rendered.

**Partial results.** A response is partial when `ocr.isPartial` is true. Then at least one page has
`ocr.status = "Failed"` with a typed `ocr.errorCode`, and that page contains only its PDF-text words (often
none). A failed page is never reported as a successful empty page.

### 8.3 Coordinate conversion

PDFium is called with `rotate = 0`, so it applies the page's own /Rotate, and it renders the CropBox clipped to
the MediaBox. This was verified for all four rotations and for non-zero box origins (`PdfiumPageRendererTests`).
The raster is therefore an upright image of the same visible page that PdfPig's coordinates describe, and OCR
boxes are mapped **without any further rotation**:

```
image pw × ph pixels, visible page W × H points, OCR box (l, t, w, h) in pixels
normalised:        x = l / pw     y = t / ph     width = w / pw     height = h / ph
visible-page pts:  X = l·W/pw     Y = H − (t + h)·H/ph     Width = w·W/pw     Height = h·H/ph
```

Only ratios are used, so the result does not depend on the DPI. `OcrCoordinateTests` compares OCR and PdfPig
boxes for the same synthetic words at 0/90/180/270° and 150/200/300 DPI. Measured maximum differences were
0.0027 of the page width for the left and right edges and 0.0016 of the page height for vertical centres. The
documented tolerances are 0.006 and 0.008. OCR boxes enclose the ink, while PdfPig boxes use font glyph boxes,
which accounts for these differences.

### 8.4 Duplicate detection on mixed pages

OCR reads the whole rendered page, including digital text, so OCR words that repeat existing PDF text must be
removed. An OCR word is dropped only when it sits at the **same place** as PDF text **and** says the same thing.
Text is compared case- and punctuation-insensitively, as similarity = 1 − Levenshtein distance / length.

1. one-to-one: box overlap (intersection / smaller box) ≥ 0.5 and similarity ≥ 0.8;
2. one OCR word over several PDF words (merged tokens): the PDF words inside the OCR box are concatenated and compared;
3. OCR fragment of a PDF word: the OCR box is mostly inside the PDF box and its key is contained in the PDF key.

**Digits must match exactly** in rules 1 and 2. The similarity tolerance only absorbs letter misreads, so
`1,375.00` and `1,875.00` at the same place are both kept (AD-40).

Identical values in different places never overlap, so both are kept (two `100`s in different table rows).
Overlapping but different text is also kept: for example digital text stamped over different scanned content.
When unsure, the word is kept, because a duplicate is safer than lost content. Invisible OCR text layers
(render mode 3) take part in the comparison as PDF text, so re-OCRing a searchable scan does not double its
words. Limitations: there is no layout analysis, and badly misrecognised text at the position of PDF text is
kept. Both thresholds are configurable.

### 8.5 Resources and concurrency

* **PDFium** is not thread-safe: all calls go through one process-wide lock (`PdfiumLibrary.Gate`). It is
  initialised once and never unloaded. Documents, pages and bitmaps are closed in `finally` blocks.
* **Bitmaps** are allocated with `NativeMemory` (rows aligned to 4 bytes) and rendered directly by PDFium. They are
  freed on `Dispose`, with a finaliser as a safety net, and registered with `GC.AddMemoryPressure`. There is no
  managed copy and no file.
* **Tesseract** instances (`TessBaseAPI`) are pooled, at most `Ocr:MaxConcurrentPages`. Each holds the loaded
  language model and is used by one caller at a time. `TessBaseAPIClear` releases the image and results after each
  page, and a failed instance is discarded.
* **Cancellation and timeouts** are enforced inside the native work: PDFium's progressive renderer polls a pause
  callback (about every 100 page objects), and Tesseract's monitor polls a cancel callback. Both check the request
  token and their per-page limit (`PdfRendering:RenderTimeoutSeconds`, `Tesseract:PageTimeoutSeconds`). The render
  limit also counts `FPDF_LoadPage` content parsing, which cannot be interrupted itself and is followed by an
  immediate check (AD-42).
* **Callback safety:** callbacks are static `[UnmanagedCallersOnly]` functions, so there are no delegates the GC
  could collect. Their state is passed through a `GCHandle` that is freed only after the native operation has
  completed (`FPDF_RenderPage_Close`, `TessMonitorDelete`), and they never let a managed exception reach native
  code.
* **Engine ownership:** an engine is taken from the pool exclusively (`ConcurrentBag.TryTake`) and returned only
  after the awaited `Task.Run` running the native call has completed. A cancellation token never abandons a running
  delegate, so a cancelled request cannot return an engine that is still recognising. `ConcurrentMultiPageDocuments_…`
  measured a peak of 2 concurrent OCR calls, 2 live bitmaps and 2 engines for 12 pages from 6 concurrent documents
  with `MaxConcurrentPages = 2`.
* **No background work:** no queues, retries or extra threads. Native work runs on thread-pool threads through
  `Task.Run`, bounded by the limiter.
* Peak memory per request is about one bitmap (8.7 MB for A4 at 300 DPI in Gray8, up to `MaxPixelsPerPage` bytes)
  plus Tesseract's working set. Overall it is bounded by `MaxConcurrentPages` × that amount, plus one loaded
  language model per pooled engine. The model's size depends on the traineddata variant and the number of
  languages; it was not measured in Phase 3 and is an assumption to verify during load testing. What was measured:
  ten repeated scanned-page runs showed no managed or private-memory growth and no leaked handles
  (`OcrPerformanceTests`).

### 8.6 Remaining extension points

| Extension point | Notes |
|---|---|
| Worker host | Long-running OCR could move to the Worker behind a job queue (not in Phase 3). |
| `IReadingOrderStrategy` | One line-based strategy orders both PDF and OCR words; Tesseract's own block/line order is available on `OcrRecognizedWord`. |
| Additional OCR engines | Implement `IOcrEngine`; the mapper, duplicate detection and API contract are engine-independent. |

## 9. Purchase-order data foundation (Phase 4)

Phase 4 adds a customer-independent model for purchase-order data on top of the unified extracted document. It
is a **foundation only**: there are no extraction rules, no line-item reconstruction, no customer profiles, no
business validation, no persistence and no endpoint. Full description: [PurchaseOrderModel.md](PurchaseOrderModel.md).

```
ExtractedDocument + DocumentClassification (Phases 1–3, unchanged)
        │  PurchaseOrderExtractionContext (Application): read-only, creates evidence by word reference
        ▼
IFieldExtractionStrategy*  →  FieldCandidate[] (value + FieldEvidence[] + ExtractionConfidence?)
        ▼
IFieldResolver*            →  FieldResolution[] (Selected / Rejected+reason / Undecided, outcome, explanation)
        ▼
PurchaseOrderAssembler     →  PurchaseOrder (canonical header, parties, addresses, line items, Money)
        ▼
IPurchaseOrderValidator*   →  ValidationReport (Structural / Business issues)
        ▼
PurchaseOrderExtractionResult (NotStarted → InProgress → Completed | PartiallyCompleted | RequiresReview | Failed)
        ▼
PurchaseOrderExtractionJson (DTO contract: exact decimal strings, explicit nulls, string enums)

* = contract only in Phase 4; implemented by the header and line-item extraction phases
```

| Layer | Types |
|---|---|
| Domain/PurchaseOrders | `PurchaseOrder`, `PurchaseOrderHeader`, `PurchaseOrderLineItem`, `LineItemReference`, `PurchaseOrderDocumentType`; `Party`, `PostalAddress`, `Money`, `CurrencyCode`; `DocumentId`, `PurchaseOrderExtractionId`, `CandidateId`, `ExtractionStrategyId`; `FieldPath`, `PurchaseOrderFields`, `PurchaseOrderFieldCatalog`, `FieldValue`, `FieldValueKind`; `WordReference`, `FieldEvidence`, `ExtractionConfidence`; `FieldCandidate`, `CandidateDecision`, `FieldResolution`; `ValidationIssue`, `ValidationReport`; `PurchaseOrderExtractionStatus`, `PurchaseOrderExtractionLifecycle`, `PurchaseOrderExtractionResult`, `ExtractionWarning`, `ExtractionFailure`, `PurchaseOrderAssembler` |
| Application/PurchaseOrders | `PurchaseOrderExtractionContext`; `IPurchaseOrderExtractor`, `IFieldExtractionStrategy`, `IFieldResolver`, `IPurchaseOrderValidator`; `Serialization/PurchaseOrderExtractionJson` + DTO records |

Key properties:
* **Provenance:** every candidate has at least one `FieldEvidence` (page, text, word references into
  `ExtractedPage.Words`, PdfText/OCR origin, normalised box, OCR confidence, strategy, time). Evidence references
  words and never copies page content or images.
* **Three separate confidences:** OCR (characters), extraction (field identification) and business validation.
  They have different types and are never combined.
* The Domain project still references only `System.*`. No DI registrations are added, because nothing in Phase 4
  has an implementation to register.
* Unchanged: `POST /api/documents/extract-text`, its response contract, PostgreSQL schema and migrations.

## 10. Purchase-order header extraction (Phase 5)

The first extraction that produces purchase-order data. It implements the Phase 4 contracts for the **header**
only; line items are Phase 6. Details: [PurchaseOrderModel.md §9](PurchaseOrderModel.md).

| Type (Application/PurchaseOrders/Header) | Role |
|---|---|
| `HeaderLayout`, `HeaderLabels`, `LabelValueFinder`, `HeaderValueParsers`, `RegionalData` (internal) | Line grouping, label vocabulary (longest match), value location (right/below/block), deterministic parsing; country and currency data from .NET `RegionInfo` |
| `HeaderIdentificationStrategy`, `HeaderDateStrategy`, `HeaderTermsStrategy`, `HeaderCurrencyStrategy`, `HeaderAmountStrategy`, `HeaderPartyStrategy` | `IFieldExtractionStrategy` implementations; each candidate's strategy id names the rule (`header.dates.right`, `header.parties.block`, …) |
| `HeaderFieldResolver`, `HeaderFields` | `IFieldResolver`: one value → Resolved (duplicates rejected with a reason); conflicting values → Ambiguous; none → NoCandidate |
| `PurchaseOrderHeaderExtractor` | `IPurchaseOrderExtractor`: lifecycle NotStarted → InProgress → Completed / PartiallyCompleted / RequiresReview, or Failed |

* **Registration:** in `AddApplication` (singletons, plus `TimeProvider.System` if none is registered). Nothing
  calls the extractor from the API or Worker yet.
* **Offline:** deterministic and stateless; no database, network, AI or new packages.
* **Shared rules:** the same rules apply to PDF-text and OCR words, because both use the same coordinate space.
* **Logs:** only status and counts, never document text. A failed extraction records the exception type only.
