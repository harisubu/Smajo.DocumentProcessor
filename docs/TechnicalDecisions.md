# Smajo.Epicor.POProcessor – Technical Decisions

Last updated: 2026-11-26 (repository baseline: SDK policy, language data untracked)

## 1. Framework

| Item | Decision |
|---|---|
| Target framework | `net10.0` (all projects; set in `Directory.Build.props` and explicitly in each `.csproj`) |
| Language | C# 14 (SDK default for net10.0), nullable reference types enabled, warnings as errors |
| SDK | `global.json`: `version 10.0.100`, `rollForward: latestMajor` – see §1.1. |
| Test runner | Microsoft.Testing.Platform (`global.json` → `"test": { "runner": "Microsoft.Testing.Platform" }`), required by xUnit v3 4.x on .NET 10+ SDKs. |
| Package management | Central package management (`Directory.Packages.props`). |

### 1.1 SDK selection and `global.json`

The **target framework** (`net10.0`) decides which runtime and APIs the build output uses. The **SDK** only provides
the compiler and build tooling. A newer SDK can build an older target framework by downloading that framework's
targeting pack from NuGet. C# 14 is the default language version for `net10.0` under either SDK.

`global.json` settings:

* `version: 10.0.100` is the **minimum** SDK.
* `rollForward: latestMajor` (decided 2026-11-26) selects the newest installed SDK of **10.0.100 or later, including
  .NET 11**. The backend is built and deployed in Docker containers on Kubernetes, and the build must work with
  both .NET 10 and .NET 11 SDK base images. `latestFeature` would fail on an SDK 11-only image or machine.
* The `test` section selects Microsoft.Testing.Platform. `dotnet test --solution …` needs it.
* The SDK choice does not change the build output: the target framework stays `net10.0`.

**Runtime images:** `global.json` governs only the SDK. A `net10.0` application needs a .NET 10 runtime by default
(`mcr.microsoft.com/dotnet/aspnet:10.0`). Running it on an image that has only the .NET 11 runtime would additionally
need `RollForward=Major` (project property or `DOTNET_ROLL_FORWARD`). That is decided with the Dockerfile.

History: early Phase 1 used `latestMajor` (development machine with SDK 11.0.100 only). On 2026-11-23 it was
switched to `latestFeature` in the documentation, after build and test results were verified as identical under
SDK 10.0.404 and SDK 11.0.100. The committed `global.json` kept `latestMajor`. On 2026-11-26 `latestMajor` was confirmed
as the policy for container builds, so the file and this document agree again.

## 2. Database

PostgreSQL via EF Core 10 and the Npgsql provider. Schema `po_processor`. Connection string from configuration
(`ConnectionStrings:POProcessorDatabase`), production value via environment variable
`ConnectionStrings__POProcessorDatabase`. No credentials are committed.

## 3. PDF extraction library

**PdfPig** (NuGet id `PdfPig`, namespaces `UglyToad.PdfPig.*`), GitHub `UglyToad/PdfPig`.

* Verified on nuget.org: version 0.1.16 is the latest stable, licence expression **Apache-2.0**.
* Targets net462, net471, netstandard2.0/2.1, net6.0, net8.0, net9.0. There is no `net10.0`-specific asset;
  the `net9.0`/`net8.0` asset is consumed by `net10.0` (forward compatible). Verified by build and tests.
* Pure managed code, no native binaries, no network access, no runtime licence.
* Used only in `Smajo.Epicor.POProcessor.Infrastructure` (and in test projects to *generate* synthetic PDFs).

## 3a. Rendering and OCR dependencies (Phase 3 assessment, 2026-11-24)

Every statement below was checked against the NuGet registry, the package contents or the upstream release
archives on 2026-11-24, unless it is marked as an assumption.

### PDF rendering (PDFium)

| Option | Version / date | Licence (verified) | Assessment |
|---|---|---|---|
| **bblanchon.PDFium.Win32** (chosen) | 159.0.8152, 2026-11-10 (weekly releases; 160.0.8179 on 2026-11-23 was too new to adopt) | NuGet metadata: Apache-2.0. Repository LICENSE: MIT (build scripts). PDFium itself: BSD-3-Clause ("The PDFium Authors"). Bundled third-party code (in the GitHub release `licenses/` folder): FreeType (FTL), ICU, libjpeg-turbo (IJG/BSD), libpng, zlib, OpenJPEG (BSD-2), LittleCMS (MIT), Abseil (Apache-2.0), HarfBuzz, AGG, fast_float, dragonbox, highway, simdutf, llvm-libc | Native `pdfium.dll` only, for win-x64, win-x86 and win-arm64, with no managed code. `args.gn`: `pdf_enable_v8 = false`, `pdf_enable_xfa = false`, so no JavaScript engine. Imports only Windows system DLLs (KERNEL32, USER32, GDI32, GDIPLUS, ADVAPI32), so no VC++ runtime is needed. The NuGet `pdfium.dll` is byte-identical (SHA-256) to the GitHub release build. No network code paths are used. |
| PDFtoImage 5.4.0 | 2026-08 | MIT | Maintained, but brings SkiaSharp and its native libSkiaSharp (more native surface) and produces encoded images; rendering into our own buffer and pausing are not exposed. Not chosen. |
| PDFiumCore 4688.0.0 | | Apache-2.0 | Generated bindings with bundled binaries; its native build lags behind PDFium. Not chosen. |
| Docnet.Core 2.6.0 | 2023-09 (no release since) | MIT | Bundles an old PDFium build; unmaintained. Not chosen. |

**Wrapper decision:** a minimal internal binding (`Infrastructure/Rendering/PdfiumLibrary.cs`) calls about 15
PDFium C functions through unmanaged function pointers. The managed wrappers were rejected because none exposes
the progressive-render pause callback, which is needed for cancellation and timeouts. Rendering into a
caller-owned buffer and upright rendering of the visible CropBox were verified directly (`PdfiumPageRendererTests`).

**Licence discrepancy explained (final review):** the two declarations cover different things, and neither is wrong.
* PDFium's own licence (`licenses/pdfium.txt` in the release archive) is the BSD-3-Clause text followed by the
  full Apache License 2.0, which applies to parts of the code base. The nuspec expression `Apache-2.0` describes
  that binary content.
* The repository's MIT `LICENSE` ("Copyright 2014-2025 Benoit Blanchon") covers the build and packaging scripts.
  It states that the package also includes third-party software under the licences in `licenses/`.

The `.nupkg` contains none of these texts. They are now shipped from `third-party-notices/pdfium/`, copied
verbatim from the release archive whose `pdfium.dll` is byte-identical (SHA-256) to the NuGet one.

### OCR (Tesseract)

| Option | Version / date | Licence (verified) | Assessment |
|---|---|---|---|
| **TesseractOCR** (chosen, native binaries only) | 5.5.2, 2026-03-05 | Apache-2.0 (wrapper). Tesseract engine: Apache-2.0. Leptonica: BSD-2-style Leptonica licence | Ships Tesseract **5.5** (`tesseract55.dll`) and Leptonica 1.85 for x64 and x86. Needs the Microsoft Visual C++ 2015–2022 runtime (imports `VCRUNTIME140`, `VCRUNTIME140_1`, `MSVCP140`). No arm64 build. |
| Tesseract (charlesw) 5.2.0 | 2022-11 (no release since) | Apache-2.0 | Tesseract 5.0 / Leptonica 1.82; stale. Not chosen. |

**Wrapper decision:** the package is referenced with `ExcludeAssets="all"`, and only `x64\`/`x86\`
`tesseract55.dll` and `leptonica-1.85.0.dll` are copied (not `tesseract.exe`). The managed wrapper was not used:
its `Engine.Process` API has no cancellation or deadline hook and needs an encoded image. The internal binding
(`Infrastructure/Ocr/TesseractLibrary.cs`, 24 C API functions) passes the raw bitmap with
`TessBaseAPISetImage` and uses the `ETEXT_DESC` monitor cancel callback.

**Winsock dependency (verified in the final review, 2026-11-24):** `tesseract55.dll` imports from `WS2_32`
`getaddrinfo`/`freeaddrinfo` and ordinals 3, 4, 16, 18, 19, 23, 115 and 116 (`closesocket`, `connect`, `recv`,
`select`, `send`, `socket`, `WSAStartup`, `WSACleanup`). It also imports `CreateProcessA`. The embedded strings
identify the user as Tesseract's **ScrollView** debugging viewer:
* `localhost`, `Error resolving name for ScrollView host`, `ScrollView: Waiting for server...`;
* `java -Xms512m -Xmx1024m … -jar "%s/ScrollView.jar"`, `SCROLLVIEW_PATH`;
* debug parameters such as `interactive_display_mode` and "… (ScrollView)".

The viewer starts a local Java UI and talks to it over a local socket, and only runs when such debug parameters
are enabled. This application never sets Tesseract variables. There is **no libcurl** and no URL-input code in
the binary. `leptonica-1.85.0.dll` and `pdfium.dll` import no networking libraries. The runtime check is
described in "Offline operation" below.

**Bundled libraries in `leptonica-1.85.0.dll`** (identified from embedded version strings): libpng 1.6.37,
zlib 1.2.11, libjpeg-turbo 2.0.6 and libtiff 4.3.0, plus a liblzma of unknown version inferred from libtiff's
LZMA codec. WebP and OpenJPEG are not present (only Leptonica stubs). `tesseract55.dll` bundles no further
libraries.

**Notices:** the `.nupkg` files contain none. They are now shipped from `third-party-notices/` (copied to every
build and publish output), and the full inventory is in `third-party-notices/THIRD-PARTY-NOTICES.md`.

**Provenance (reported):**
* The TesseractOCR repository has **no LICENSE file**. Apache-2.0 is declared only in the nuspec and the README.
* The Tesseract and Leptonica DLLs are an individual maintainer's builds and are not reproducible; their contents
  were checked by import and string inspection only.
* For a fully controlled supply chain, build Tesseract 5.5.0 and Leptonica 1.85.0 from source internally.

### Language data

`eng.traineddata` comes from `tesseract-ocr/tessdata_fast` (Apache-2.0, verified through the GitHub licence
API; latest commit 2024-08-01; 4,113,088 bytes, SHA-256
`7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2`). `tessdata_best` (Apache-2.0, more accurate,
slower) and `tessdata` are drop-in alternatives because the engine runs in LSTM-only mode. Language files are
**not** stored in the repository. They are installed at deployment time and validated at startup, and they are
never downloaded by the application.

### Offline operation

At runtime nothing is downloaded: no packages, native libraries or language files. Native libraries are loaded
only from explicit paths (`NativeLibraryLocator`), never from PATH or the current directory. NuGet is used only at
build time.

**Verification (final review, 2026-11-24):**
1. **Static check:** the application source contains no HTTP client, socket, DNS, telemetry or download code.
   The only URLs are build-time NuGet and SourceLink metadata under `obj/`, and the developer `launchSettings.json`.
2. **Runtime check:**
   * The published win-x64 API was started from the publish folder as a standard, non-administrator user.
   * `HTTP_PROXY`, `HTTPS_PROXY` and `ALL_PROXY` pointed to a closed local port, so any managed HTTP attempt would
     fail.
   * A synthetic digital PDF, a 2-page scanned PDF and a mixed PDF were posted over loopback.
   * The TCP connections and UDP endpoints owned by the process were sampled every 50 ms (`Get-NetTCPConnection`,
     `Get-NetUDPEndpoint`).

   Result: all three returned 200 with the expected words. Digital: `PdfText` only. Scanned: OCR `Completed` on
   both pages. Mixed: 27 OCR duplicates removed, 12 OCR words added. The process owned only its loopback listener
   and the loopback test connections, with **no outbound TCP connection and no UDP socket**, and no temporary
   file remained.

   **Limitation:** outbound traffic was not *blocked* at the OS level. A firewall rule, packet capture or
   disconnected network all need administrator rights, which were not available. Short-lived sockets between two
   50 ms samples and DNS lookups made by the Windows DNS Client service on the process's behalf would not be
   seen. Network isolation is therefore strongly indicated but not fully proven. Repeat the test on a server with
   no network route (Deployment.md §7).

## 4. Packages

All versions verified against nuget.org on 2026-11-23. The 11.x lines of Microsoft/Npgsql packages target
`net11.0` and were deliberately **not** used.

| Package | Version | Licence | Project(s) | Purpose |
|---|---|---|---|---|
| PdfPig | 0.1.16 | Apache-2.0 | Infrastructure, tests | PDF text and word-box extraction; synthetic test PDFs |
| bblanchon.PDFium.Win32 | 159.0.8152 | Apache-2.0 (NuGet) / MIT (repo); PDFium BSD-3-Clause + third-party notices (§3a) | Infrastructure | Native `pdfium.dll` (non-V8, non-XFA) for page rendering |
| TesseractOCR | 5.5.2 | Apache-2.0; Tesseract Apache-2.0; Leptonica BSD-2-style (§3a) | Infrastructure (`ExcludeAssets="all"`) | Source of native `tesseract55.dll` / `leptonica-1.85.0.dll` only |
| Microsoft.EntityFrameworkCore | 10.0.15 | MIT | Infrastructure | ORM |
| Microsoft.EntityFrameworkCore.Design | 10.0.15 | MIT | Infrastructure (PrivateAssets) | Design-time migrations support |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL License (permissive, MIT/BSD-like) | Infrastructure | PostgreSQL provider (brings Npgsql 10.0.4, same licence) |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.15 | MIT | Application | DI registration |
| Microsoft.Extensions.Logging.Abstractions | 10.0.15 | MIT | Application | `ILogger`, `[LoggerMessage]` source generator |
| Microsoft.Extensions.Options.ConfigurationExtensions | 10.0.15 | MIT | Application | Options binding/validation |
| Microsoft.Extensions.Hosting | 10.0.15 | MIT | Worker | Generic host |
| Microsoft.AspNetCore.OpenApi | 10.0.15 | MIT | API | OpenAPI document generation (`/openapi/v1.json`) |
| Microsoft.AspNetCore.Authentication.JwtBearer | 10.0.15 (verified on the feed 2026-11-26; brings Microsoft.IdentityModel.* 8.19.2, MIT) | MIT | API | JWT access-token validation and issuing (Phase 1C) |
| Swashbuckle.AspNetCore.SwaggerUI | 10.3.1 | MIT | API | Swagger UI (assets embedded, served locally – no CDN) |
| xunit.v3 | 4.0.3 | Apache-2.0 | tests | Test framework |
| xunit.runner.visualstudio | 4.0.1 | Apache-2.0 | tests | Visual Studio Test Explorer integration |
| Microsoft.NET.Test.Sdk | 18.12.0 | MIT | tests | Test host |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.15 | MIT | IntegrationTests | In-memory API host (`WebApplicationFactory`) |
| dotnet-ef (local tool) | 10.0.15 | MIT | `.config/dotnet-tools.json` | Migrations CLI |

No commercial, paid or cloud packages. Not added (by design): OpenCV (no demonstrated need: PDFium renders clean
grayscale and Tesseract binarises internally), MediatR, AutoMapper, MassTransit, Redis, Swashbuckle generator
(built-in OpenAPI is used instead), managed PDFium/Tesseract wrappers (§3a).

## 5. Architectural decisions

| # | Decision | Rationale |
|---|---|---|
| AD-01 | Modular monolith with Clean Architecture layers | Mandated; keeps PdfPig/EF behind ports. |
| AD-02 | Extraction models live in **Domain** (`ExtractedDocument/Page/Word`) | They are the core, library-independent representation shared by PDF text and future OCR. Invariants (finite coordinates, non-negative sizes, confidence 0..1, consecutive page numbers) are enforced in constructors. |
| AD-03 | `IPdfTextExtractor.ExtractAsync(string filePath, CancellationToken)` | A local file path matches the temp-file design and future filesystem storage; no PdfPig types cross the boundary. |
| AD-04 | Errors are typed exceptions with an enum code (`PdfExtractionException`, `DocumentValidationException`) | Meaningful, client-safe messages; one central HTTP mapping. |
| AD-05 | PdfPig work runs via `Task.Run`, cancellation checked between pages | PdfPig is synchronous/CPU-bound. A single page cannot be interrupted mid-parse. |
| AD-06 | Word segmentation: `NearestNeighbourWordExtractor` | More robust than the default extractor for generated PDFs with irregular spacing. |
| AD-07 | Reading order via `IReadingOrderStrategy` (line-based) in Application | Library-independent, reusable for OCR, replaceable later. |
| AD-08 | Original coordinates passed through as PdfPig reports them | Raw double precision is preserved (values such as `88.89599999999996` are expected). **Corrected in Phase 2:** the space is PdfPig's *visible-page space* (CropBox-relative, rotation applied, bottom-left origin, points), not raw user space. See AD-18. |
| AD-09 | Upload is streamed to a temp file while checking signature and actual size | Do not trust declared length, file name or MIME type. |
| AD-10 | Built-in `Microsoft.AspNetCore.OpenApi` + Swashbuckle **UI only** | Recommended .NET 9+ approach; UI enabled in Development or with `Swagger:Enabled=true`. |
| AD-11 | DbContext connection string resolved lazily | API and tests run without PostgreSQL; missing configuration fails with a descriptive error on first use. |
| AD-12 | Baseline migration creates only the schema | "No unnecessary tables" in Phase 1, yet migrations pipeline is proven. |
| AD-13 | Controllers rather than minimal APIs | Familiar enterprise structure, attribute-based filters/auth, form binding without antiforgery configuration. |
| AD-14 | Synthetic test PDFs generated in code (`tests/Shared/TestPdfFactory.cs`) | No customer documents or binary fixtures in the repository. |
| AD-15 | Namespace `Smajo.Epicor.POProcessor.Infrastructure.Pdf` (folder `Pdf/`) | .NET acronym casing; consistent with `IPdfTextExtractor`, `PdfPigTextExtractor` and `ExtractionMethod.PdfText`. See §5.1. |
| AD-16 | Enum member `ExtractionMethod.Ocr` with `[JsonStringEnumMemberName("OCR")]` | .NET acronym casing in C#, while the JSON contract value stays `"OCR"`. See §5.1. |
| AD-17 | Enums are serialised as strings, and the converter is registered for both MVC (`AddJsonOptions`) and `ConfigureHttpJsonOptions` | The OpenAPI generator reads `Http.Json.JsonOptions`. Without the second registration the schema advertised `ExtractionMethod` as an integer while responses contained strings. The `["PdfText","OCR"]` values are locked by an integration test. |
| AD-18 | **Reference box = CropBox** (clipped to MediaBox) for original and normalised coordinates | The CropBox is the visible page, and PdfPig 0.1.16 already reports all content relative to it with `/Rotate` applied. This was verified empirically with synthetic PDFs for 0/90/180/270°, −90/450° (normalised by PdfPig to 270/90), non-zero MediaBox/CropBox origins and a CropBox larger than the MediaBox (clipped). APIs used: `Page.MediaBox.Bounds`, `Page.CropBox.Bounds`, `Page.Rotation.Value`, `Page.Width/Height`, `Word.BoundingBox`, `IPdfImage.BoundingBox`, `Page.Paths`, `Letter.RenderingMode`. Regression tests fail if a PdfPig upgrade changes this behaviour. |
| AD-19 | Generic `ICoordinateNormalizer` with an explicit `CoordinateFrame` (origin, size, Y direction, remaining rotation) | One transform for PdfPig output (rotation 0, already applied), raw user space (rotation = /Rotate) and future OCR raster output (Y down). Every rotation is unit-tested mathematically and checked end to end. |
| AD-20 | Boxes are the **axis-aligned envelope** of all four rectangle corners | PdfPig returns rotated/inverted rectangles (Left > Right) for rotated text, rotated images and inline images. This fixes a Phase 1 bug: rotated words were shifted by their own width. |
| AD-21 | Normalised boxes are clipped to the page; boxes fully outside the page are `null` and their raw coordinates are kept | Values are always valid 0..1, and content outside the CropBox (not visible) does not count as evidence. |
| AD-22 | Classification is split: Infrastructure collects raw signals, Application computes evidence and applies the rules, Domain derives the document type | Classification works on the library-independent model (works with OCR output later). The document-level rule is a pure domain invariant. |
| AD-23 | Deterministic, ordered, threshold-based rules with a stable rule code and the evidence returned per page | Auditable and testable; no ML. Unknown is returned rather than a guess when evidence is insufficient. |
| AD-24 | Image significance uses **total** (CropBox-clipped, capped) image coverage | Recognises scans stored as several strips and pages with several product images; a single logo or signature stays below the threshold. Overlapping images are counted per image (no union), which can only increase coverage. |
| AD-25 | Visible vs invisible text via `Letter.RenderingMode` (3 `Neither`, 7 `NeitherClip`) | A word is invisible if none of its letters is painted. This detects OCR text layers on scans, so a scanned page is ImageBased even though it has extractable text. |
| AD-26 | Unknown pages do not decide the document type but are always counted | A single logo-only or outlined-text page does not turn an otherwise digital PO into "Unknown". Callers can still route Unknown pages via `pageCounts.unknown` and the per-page results. |
| AD-27 | The API response is extended **additively**; no versioned endpoint | Every Phase 1 field keeps its name and meaning, so tolerant JSON clients are unaffected. New fields are listed in §9. |
| AD-28 | OCR runs **inside the existing endpoint and use case**, after classification and within the same processing timeout | No new endpoint or document model. Scanned and digital documents share one response. Pages are chosen by the Phase 2 classification (`ImageBased`, `MixedContent` by default; configurable). |
| AD-29 | Rendering and OCR ports (`IPdfPageRenderer`, `IOcrEngine`) in Application; PDFium and Tesseract adapters in Infrastructure | Keeps native libraries out of Application and Domain (enforced by `ArchitectureTests`), and allows another engine later. |
| AD-30 | Own minimal native bindings via `NativeLibrary` + unmanaged function pointers (no managed wrappers) | Enables real cancellation and timeouts (the PDFium progressive pause callback and the Tesseract monitor cancel callback), rendering into our own buffer, and no image encoding round trip. DLLs are loaded from explicit paths only. |
| AD-31 | Rendered images are `RenderedPageImage` objects backed by unmanaged memory and owned by the caller | One ownership model: renderer creates, pipeline disposes immediately after OCR. No byte[]/stream/file conversions, no disk, deterministic release (plus finaliser safety net and GC memory pressure). |
| AD-32 | Gray8 rendering at 300 DPI by default, with pixel limits enforced by `RenderSizeCalculator` (shared by renderer and pipeline) | 300 DPI is Tesseract's usual recommendation. Gray8 is 4× smaller than BGRA and is what Tesseract binarises anyway. Oversized pages are scaled down to `MinimumDpi` at most, otherwise they fail with `PageTooLarge`, so bitmap memory is always bounded. |
| AD-33 | OCR coordinates mapped with `CoordinateFrame.RasterImage` and **no rotation** | PDFium applies /Rotate and renders the visible CropBox (verified). Applying /Rotate again would rotate twice. The same normaliser is used as for PdfPig, so there is no second coordinate convention. |
| AD-34 | Conservative duplicate detection (position overlap + text similarity) instead of masking digital text before OCR | Simple, explainable and keeps content when unsure. Masking would also hide scanned content under transparent digital text. Strategy and limits are in Architecture §8.4. |
| AD-35 | Page-level failures produce a **partial** 200 response; environment failures produce 503 | One bad page must not discard the others, and failures are explicit (`ocr.status`, `ocr.errorCode`, `ocr.isPartial`), never an empty "success". A missing engine or missing language data would fail every page, so it fails the request. |
| AD-36 | Startup validation of the OCR environment when `Ocr:Enabled` | Missing `.traineddata` files or native DLLs stop the host with a clear message instead of failing on first upload. Only file existence is checked; loading happens lazily. |
| AD-37 | Sequential pages per document, process-wide `Ocr:MaxConcurrentPages` limiter, pooled Tesseract instances | PDFium is not thread-safe (global lock). Tesseract instances are not thread-safe and are expensive to initialise. No unbounded queues or extra threads; memory scales with `MaxConcurrentPages`. |
| AD-38 | Word confidence = Tesseract word confidence / 100 | Tesseract reports 0–100 (mean symbol certainty from the LSTM recogniser). The domain range is 0..1. It is **engine** confidence about the characters, not business confidence in any extracted value (none is computed in Phase 3). |
| AD-39 | Page `extractionMethod` is `"OCR"` only when OCR completed and every word came from OCR; new `extractionMethods` arrays and a per-word `extractionMethod` | Keeps the existing enum and JSON values (`"PdfText"`, `"OCR"`). Mixed pages are described exactly without a new enum value. |
| AD-40 | Duplicate detection requires **identical digits** (final review) | Letter tolerance absorbs OCR misreads of words, but quantities, amounts, dates and PO numbers that differ by one digit are different values. A misread digit keeps an extra OCR word rather than risking the loss of a value that really differs. |
| AD-41 | The Tesseract data path is passed in the process ANSI code page, falling back to the ASCII 8.3 short path; unrepresentable paths fail startup validation (final review) | The bundled Tesseract build opens files through narrow C APIs, so UTF-8 paths with non-ASCII characters failed (verified). PDFium's `FPDF_LoadDocument` correctly accepts UTF-8 (verified with CJK characters). |
| AD-42 | The render time limit starts **before** `FPDF_LoadPage`, and cancellation and the deadline are checked right after it (final review) | Content-stream parsing in `FPDF_LoadPage` cannot be interrupted. A page whose parsing alone exceeds the limit now fails with `Timeout` instead of being rasterised afterwards. |
| AD-43 | Pools and limiters do not dispose their semaphores; engine and image release is atomic | Shutdown while requests are in flight must not throw from `Release()`. Engines returned after `Dispose` are drained, and images are freed exactly once even under concurrent `Dispose`. |
| AD-44 | Canonical PO model in **Domain/PurchaseOrders** as immutable records with init-only, self-validating properties (C# 14 `field` accessors) | It expresses business meaning, independent of any customer. Every field is optional (`null` means absent), `with` expressions cannot bypass validation, and Domain gains no EF, JSON or native dependencies. |
| AD-45 | Amounts are `Money(decimal, CurrencyCode?)`; quantities and percentages are `decimal`; the scale is preserved; no rounding, conversion or calculation | Financial values stay exact, with any number of decimal places. The currency is optional per amount because documents often state it once. |
| AD-46 | `CurrencyCode` and `PostalAddress.CountryCode` validate the ISO **format** only, not a code list | Code lists change and historic documents use withdrawn codes. Validating against a list is a business rule for later. |
| AD-47 | Fields are addressed by `FieldPath` (`header.x`, `supplier.x`, `buyer.x`, `lineItems[i].x`), checked against one `PurchaseOrderFieldCatalog` (kind, getter, setter) | One generic candidate/evidence/resolution model serves every field without dozens of per-field classes. Unknown or customer-specific paths are rejected. |
| AD-48 | Evidence references words by `WordReference(page, index into ExtractedPage.Words)` and keeps only their short text, the envelope box, origins and OCR confidence | Full traceability without copying documents or images. References resolve to the original words (with coordinates and origin) of the same extraction result. |
| AD-49 | Evidence OCR confidence is the **lowest** OCR word confidence, or `null` if any OCR word lacks one | Conservative and explainable; an unknown confidence is never turned into 0 or 1. |
| AD-50 | OCR confidence (`double?` on evidence), extraction confidence (`ExtractionConfidence?` on candidates) and business validation (`ValidationReport`) are separate types, with no combined score | They answer different questions: characters, field identification and business rules. A universal formula would be arbitrary. A missing confidence is `null`. |
| AD-51 | Candidates are immutable proposals; decisions live in `FieldResolution` (Selected, Rejected with a reason, or Undecided; outcome Resolved, Ambiguous, NoCandidate or AllRejected) | All alternatives and the reasoning are kept for review. Selection is auditable and can be replaced by a later review. |
| AD-52 | The canonical `PurchaseOrder` of a result is **assembled from the selected candidates**, and the result verifies value equality for each resolved field | Data, candidates and resolutions can never disagree. |
| AD-53 | The lifecycle is enforced by the immutable `PurchaseOrderExtractionResult` (`Start`, `Finish`, `Fail`, `Approve`, plus `Restore` for rehydration) | Only valid transitions are possible and finished states carry data. Completed and Failed are final; partial and review results can be re-run. |
| AD-54 | The JSON contract is a set of Application DTOs (`PurchaseOrderExtractionJson`): camelCase, explicit nulls, string enums, ISO dates and **decimals as invariant strings** | Every client gets exact values (JavaScript numbers are doubles). Domain stays free of serialisation concerns, and deserialisation re-validates every invariant. |
| AD-56 | Header extraction is label- and layout-based (Phase 5), using a generic English label vocabulary matched longest-first on normalised tokens | Deterministic, explainable and offline. Customer-specific labels and languages belong to Phase 7 profiles. Longest-first matching prevents "Date", "Total" and "VAT" from capturing more specific labels. |
| AD-57 | Six small strategies (identification, dates, terms, currency, amounts, parties) sharing one layout/label toolkit, with the rule encoded in each candidate's strategy id | Independently testable. Every candidate says which rule found it (`.right`, `.below`, `.block`). |
| AD-58 | Ambiguous interpretations (`03/04/2026`, `1,375`) produce one candidate per reading, never a guess | The resolver then reports `Ambiguous` and the result requires review. There is no locale inference. |
| AD-59 | The resolver uses a fixed preference only to choose among **identical** values; different values are always `Ambiguous` | Conflicts are never silently resolved. There is no combined score, and OCR confidence is not used for selection. |
| AD-60 | Extraction confidence stays `null` in Phase 5 | Rule matches have no calibrated probability; inventing one would mislead. Scoring is Phase 8. |
| AD-61 | Header completeness: PO number and order date are key fields (`PartiallyCompleted` if missing); any ambiguity means `RequiresReview` | A transparent extraction-completeness rule, not business validation. |
| AD-62 | Amounts: same-line values only; a line containing further amounts is rejected; the currency only from adjacent ISO codes or unambiguous symbols | Prevents table rows and column headers from being taken as totals, and never invents a currency ("$" is shared by several currencies). |
| AD-63 | Country and currency reference data come from .NET globalisation data (`RegionInfo`), and two-letter country codes are not accepted on their own | No hand-maintained lists; two-letter codes clash with US/Canadian state codes. |
| AD-64 | Unexpected exceptions fail the extraction with a fixed code and the exception type only; cancellation propagates | Diagnosable without leaking document content; cancellation is not a failure. |
| AD-55 | Phase 4 adds contracts (`IPurchaseOrderExtractor`, `IFieldExtractionStrategy`, `IFieldResolver`, `IPurchaseOrderValidator`) without implementations, DI registrations or endpoints | Extraction algorithms, profiles and business rules belong to later phases. There is no placeholder logic that could be mistaken for extraction. |
| AD-65 | Phase 6a: **targeted run-order correction** of PdfPig word text (`WordRunOrder`), not a general letter-reordering step | Epicor POs draw the Order Qty unit run ("EA") before the right-aligned quantity run ("16.00"), touching it. `NearestNeighbourWordExtractor` merges the runs (correct) but builds the text in its letter-walk order from the first-drawn letter: "E00.61A". Letter positions were verified individually. The text is rebuilt only when PdfPig's letter order contradicts the positions **and** the word has ≥ 2 runs, all letters are horizontal on one baseline, each run is left to right in drawing order and the runs do not overlap: runs left to right, letters within a run in drawing order. Otherwise PdfPig's text is kept (right-to-left and overlapping text are never touched). On the three Epicor samples exactly the 7 scrambled cells change; the other 499 words and all boxes are identical. A synthetic test asserts that PdfPig itself still produces the scrambled order, so a PdfPig upgrade that fixes or changes it is noticed. |
| AD-66 | Real-layout fixtures are **sanitized replicas** (`tools/FixtureSanitizer`); unredacted originals are **local-only** (`POPROCESSOR_LOCAL_FIXTURES`, tests skipped with a reason otherwise); this narrows AD-14 | Layout, decimal-format and PDF-generator behaviour (AD-65) cannot be reproduced reliably by hand-written synthetic PDFs. A replica redraws every letter at its original position and drawing order (one show operator per original run), and replaces party data irreversibly (one representative letter per Helvetica width class, digits by 0) and commercial values (PO numbers, item identifiers, quantities, prices, amounts, dates) by consistent synthetic values of the same format; verified identical word and run counts. All three Epicor fixtures (380215, 380216, POForm1) are replicas. The profiles name the original values, so they are local-only like the originals; the tool's source contains no document data. Tests and documentation never assert party details or original values. Synthetic PDFs remain the default. |
| AD-67 | Phase 6b: line-item **table structure** is a separate internal model (`LineItemTableDetector` → `LineItemTable`) built on the header layout lines, before any field extraction | Structure (headers, columns, rows, releases, boundaries) is testable on its own and identical for PDF text and OCR. Column boundaries come from the header words of each header occurrence (midpoints), never from fixed coordinates. The detector is not registered in DI yet, so extraction output is unchanged until Phase 6c. |
| AD-68 | Phase 6c: line items come from an `ILineItemExtractor` called by the existing extractor, whose candidates go through the **same** resolver, assembler, evidence and JSON as header fields; row provenance (`lineItemRows`) is a separate, additive collection on the result | One table detection gives candidates, rows and warnings together. Candidates say where a value came from; rows say which part of the document is the line item, so a row with no resolved field stays visible (its line item is empty). New canonical fields `itemRevision` and `pricingQuantity` (never assumed to be 1); line amounts take only a printed currency (no header inheritance); ambiguous numbers stay ambiguous; release rows and totals are never line items. An "Item" column is interpreted only from the other header columns, otherwise it stays ambiguous (no field, warning). |
| AD-69 | Phase 6d: optional line fields only when printed: discount/tax from their columns (a "%" in an amount column makes it the percentage), the delivery date from a date column or from **exactly one** dated release, a currency from the line's own cell or currency column; ambiguous line fields warn with `LineItems.FieldAmbiguous` | Nothing is derived (no tax from a rate, no discount from a percentage). Several dated releases are a schedule, not one date, so none is chosen (`LineItems.MultipleReleaseDates`; the releases stay in the row provenance). Ambiguous dates such as `11/4/2026` stay unresolved (no locale inference, D9). A hyphen-wrapped unit is joined only when the continuation lies directly below it; `rawText` keeps the printed lines. |
| AD-70 | Phase 6e: OCR and multi-page hardening is **structural only**: rule glyphs ignored, release blocks resume after a repeated header, header-less continuation pages start at a strong row (line number + a number under a quantity/amount header), and rows/releases whose lone "1" OCR dropped are recognised from numbers under the column headers; several releases with identical unambiguous dates give that date (D2) | Real Tesseract on the synthetic forms reads 60 of 62 line fields identically; the misses are true misreads (`12.50/1` → `12.50/11`), which are extracted as read with their OCR confidence rather than corrected. All rules use column-header geometry, never page coordinates, and leave the existing sanitized fixtures' output identical (including word-level evidence). Synthetic fixtures are generated in code (`SyntheticEpicorForms`) with a committed-bytes check. |
| AD-71 | Phase 6f: arithmetic consistency is an `IPurchaseOrderValidator` (`LineItemConsistencyValidator`) on the resolved purchase order, reporting `Consistency.*` issues in `validation`; it never changes values, candidates or evidence and does not change the status | Validation is the established, already wired extension point, so extraction stays untouched (verified: every extracted value, candidate and evidence reference is identical with and without it on all five fixtures). Checks run only with resolved inputs in the same printed currency, never assume a pricing quantity of 1 and accept any rounding within half a unit of the printed precision; otherwise an `Information` "not checked" note explains why, so incomplete data never produces a misleading error. An OCR misread (pricing quantity 11 instead of 1) is flagged, not corrected. The 6e rule for rows without a line number now also requires the line-number column to be empty and reports `LineItems.LineNumberMissing`. |
| AD-72 | Phase 6f closure: amounts that print no currency are compared as one unnamed document-local currency; Warning/Error validation issues raise `Completed`/`PartiallyCompleted` to `RequiresReview` | Epicor lines print no currency, so without this the arithmetic checks never ran on real documents. Comparing amounts that all lack a currency is safe within one document and assigns no code; printed and unlabelled amounts mixed stay `NotChecked` (compatibility not established), two printed currencies remain `CurrencyMismatch`. A genuine inconsistency must reach the consumer through the status, with the same precedence as an ambiguous field; `Information` notes do not affect it, `Failed` is never overwritten, and validation still changes nothing else (verified: values, candidates, raw text, evidence, resolutions, rows and warnings identical on all five fixtures). Supersedes the "does not change the status" part of AD-71. |
| AD-73 | Phase 7a: fixture protection is a unit test (`FixtureProtectionTests`) over the whole working tree with a reviewable, hash-based allowlist (`tests/FixtureAllowlist.json`) | A test runs on every developer and CI test run without new tools or packages (PdfPig is already referenced). Detection by `%PDF-` content and approval by SHA-256 avoid false confidence from file names: a renamed, replaced or edited document fails until its allowlist change is reviewed. Approved PDFs must be text-only without metadata or active content, so a scan of an original cannot hide in an approved file. Customer values are never part of the policy: the original-value scan reads them from the local-only sanitizer profiles and reports only file and profile names. Generic words (product name, words of the third-party licence notices, a short address-word list) are excluded to avoid false alarms. |
| AD-74 | Phase 7a: `.gitattributes` marks `*.pdf`, `*.traineddata` and images as binary | The test PDFs are pure ASCII, so Git treated them as text; with `core.autocrlf=true` (system Git configuration on the development machine) a fresh Windows checkout would rewrite LF to CRLF, breaking the PDF cross-reference offsets, the committed-bytes checks and the approved hashes. |
| AD-75 | Phase 7a: Tesseract language data is never committed (`**/tessdata/*.traineddata` ignored) and is provisioned per environment | The file is public (Apache-2.0) but a 4–15 MB binary that varies by environment (`tessdata_fast` / `tessdata_best`, extra languages). Local development and CI use `POPROCESSOR_TEST_TESSDATA` / `Tesseract__DataPath`; containers bake a hash-verified copy into the image or mount it read-only (`docs/Deployment.md` §8). The host refuses to start without it, naming the missing file. The copy tracked since `e85576d` was removed from the index on 2026-11-26 (repository baseline); local copies are kept and ignored. |

### 5.1 Naming: PDF and OCR (approved and applied 2026-11-23)

The .NET naming guidelines capitalise only the first letter of acronyms longer than two letters (`Pdf`, `Ocr`).
Two-letter acronyms stay upper-case (`PO` in `POProcessor` is correct).

| Before | After | Contract impact |
|---|---|---|
| `Smajo.Epicor.POProcessor.Infrastructure.PDF` (folder `PDF/`) | `Smajo.Epicor.POProcessor.Infrastructure.Pdf` (folder `Pdf/`) | None (internal namespace). |
| `ExtractionMethod.OCR` | `ExtractionMethod.Ocr` + `[JsonStringEnumMemberName("OCR")]` | None. JSON stays `"OCR"`; `"PdfText"` is unchanged. |
| Project suffix `API` | Unchanged | Mandated by the naming standard. |

The contract values are locked by `ExtractionMethodJsonContractTests`, which cover the response serializer, the OpenAPI
serializer and the page-response property, and by `HostingTests.OpenApiDocument_DescribesExtractionMethodAsTheStringsSentOnTheWire`.
The attribute comes from the BCL (`System.Text.Json`), so Domain still has no third-party dependency.

## 6. Configuration reference

| Key | Default | Notes |
|---|---|---|
| `ConnectionStrings:POProcessorDatabase` | empty | Env var `ConnectionStrings__POProcessorDatabase` |
| `DocumentProcessing:MaxFileSizeBytes` | 20971520 (20 MiB) | Also drives Kestrel/multipart limits (+64 KiB) |
| `DocumentProcessing:MaxPageCount` | 200 | |
| `DocumentProcessing:ProcessingTimeoutSeconds` | 60 | |
| `DocumentProcessing:AllowedExtensions` | `[".pdf"]` | |
| `DocumentProcessing:AllowedContentTypes` | `["application/pdf"]` | |
| `TemporaryStorage:RootPath` | `%TEMP%\Smajo.Epicor.POProcessor` | Custom paths must be ACL-restricted to the service account |
| `Swagger:Enabled` | `false` (`true` in Development) | |
| `PageClassification:*` | see §6.1 | |
| `PdfRendering:*`, `Ocr:*`, `Tesseract:*`, `Pdfium:*` | see §6.2 | Phase 3 |

### 6.2 Rendering and OCR settings (Phase 3)

Every value is validated at startup (`ValidateOnStart`). Paths can be overridden per machine with environment
variables, for example `Tesseract__DataPath`; no machine-specific path is hardcoded.

| Key | Default | Validation | Meaning |
|---|---|---|---|
| `PdfRendering:Dpi` | 300 | 72–1200 | Target resolution |
| `PdfRendering:MinimumDpi` | 150 | 36–`Dpi` | Lowest DPI an oversized page may be reduced to |
| `PdfRendering:MaxPageWidthPixels` / `MaxPageHeightPixels` | 10000 / 10000 | 1–32767 | Bitmap dimension limits |
| `PdfRendering:MaxPixelsPerPage` | 40,000,000 | 1–500,000,000 | Per-page bitmap limit (40 MB in Gray8) |
| `PdfRendering:MaxPixelsPerDocument` | 500,000,000 | ≥ `MaxPixelsPerPage` | Document budget (about 57 A4 pages at 300 DPI); further pages fail with `DocumentPixelLimitExceeded` |
| `PdfRendering:PixelFormat` | `Gray8` | `Gray8`, `Bgra32` | Bitmap format |
| `PdfRendering:RenderTimeoutSeconds` | 30 | > 0 | Per-page rendering limit |
| `PdfRendering:RenderAnnotations` | true | | Render annotation appearances (stamps, form values) |
| `Ocr:Enabled` | true | | When false, OCR pages report `Skipped` and no OCR environment is required |
| `Ocr:PageContentTypes` | `["ImageBased","MixedContent"]` | not `TextBased` | Page classifications sent to OCR |
| `Ocr:MinimumWordConfidence` | 0.0 | 0–1 | OCR words below it are not added (0 keeps all) |
| `Ocr:MaxConcurrentPages` | 2 | 1–64 | Pages in flight across all requests; also the Tesseract pool size |
| `Ocr:DuplicateMinimumOverlapRatio` | 0.5 | (0, 1] | Duplicate detection: box overlap |
| `Ocr:DuplicateMinimumTextSimilarity` | 0.8 | (0, 1] | Duplicate detection: text similarity |
| `Ocr:PageSizeTolerancePoints` | 1.0 | 0–72 | PDFium vs PdfPig page-size agreement |
| `Tesseract:DataPath` | `tessdata` (relative to the app directory) | must exist and contain every language file | Language data directory |
| `Tesseract:Languages` | `eng` | codes `[A-Za-z0-9_]+` joined by `+` | For example `eng+deu` |
| `Tesseract:PageSegmentationMode` | `Auto` | `Auto`, `SingleColumn`, `SingleBlock`, `SparseText` | Tesseract PSM 3/4/6/11 |
| `Tesseract:NativeLibraryPath` | empty (`<app>\x64` or `<app>\x86`) | DLLs must exist | Directory of `tesseract55.dll` and `leptonica-1.85.0.dll` |
| `Tesseract:PageTimeoutSeconds` | 60 | > 0 | Per-page recognition limit |
| `Pdfium:NativeLibraryPath` | empty (`<app>\runtimes\win-<arch>\native` or `<app>`) | DLL must exist | Directory of `pdfium.dll` |

**DPI guidance (verified on synthetic documents, otherwise general Tesseract guidance):**
* Measured: at 300 DPI every asserted test word was recognised, including 8 pt text, in about 0.45–0.6 s per A4
  page with `tessdata_fast` on the development machine.
* Measured: at 150 and 200 DPI the 10–14 pt anchor words were still recognised. Speed at lower DPI was not
  benchmarked, but memory and time scale with pixel count (DPI²): 200 DPI has 44 % of the pixels of 300 DPI.
* Below about 150 DPI, small print (≤ 8 pt) degrades. This is general guidance, not measured here.
* Above 400 DPI accuracy rarely improves, while memory grows quadratically.
* Keep `DocumentProcessing:ProcessingTimeoutSeconds` (60 s) above the expected `pages × seconds per page` for
  scanned documents.

### 6.1 Page classification thresholds

Defaults are generic and not tuned to any customer layout. Ratios are fractions of the visible (CropBox) page area.
Characters are letters and digits only (punctuation does not count). Every comparison is inclusive (≥).

| Key | Default | Meaning | Validation |
|---|---|---|---|
| `MinimumWordCount` | 3 | Visible words needed for *sufficient text* | ≥ 1 |
| `MinimumCharacterCount` | 20 | Visible letters/digits needed for *sufficient text* | ≥ 1 |
| `MixedContentMinimumCharacterCount` | 100 | Visible letters/digits needed to call a full-page-image page MixedContent instead of ImageBased (so a stamp or caption on a scan doesn't count) | ≥ `MinimumCharacterCount` |
| `SignificantImageCoverageRatio` | 0.10 | Total image coverage at which images are page content rather than decoration. The synthetic logo and signature fixtures cover about 1–2.5 %; this has not been measured on real documents | (0, 1], < full-page ratio |
| `FullPageImageCoverageRatio` | 0.70 | Total image coverage at which the page is image-covered (a scan) | (0, 1] |

Invalid values fail at startup (`ValidateOnStart`). The rule order is documented in Architecture §4b.

**These values are not presented as universally correct.** They are conservative starting points, chosen so that:
- a digital page with sufficient visible text can never become ImageBased below 70 % image coverage;
- a scan stays ImageBased even with a short visible caption.

Tests lock the exact boundaries (inclusive ≥ at every threshold, one step below fails) and that every value is
configurable. They do **not** prove that the values are optimal for every customer. The image thresholds still need
validating against real scanned and mixed documents (limitation 14).

Text sufficiency is decided by **word and character counts only**. `textCoverageRatio` and `textExtentRatio` are
returned as audit evidence, but no rule uses them and there is no setting for them.

## 7. Known limitations

1. **Scanned PDFs** are classified as ImageBased and recognised with local OCR (Phase 3; see the OCR limitations
   16–24). An existing invisible OCR text layer is still extracted (`isVisible: false`), and OCR duplicates of it
   are removed.
2. **Encrypted PDFs** are rejected (`EncryptedPdf`); no password support. Not covered by an automated test because
   PdfPig cannot generate encrypted files.
3. **Rotated text within a page** (for example a vertical label on an upright page) is returned as its axis-aligned
   envelope. Text orientation is not used for reading order.
4. **Word boxes on 90/270° pages** are measured by PdfPig from the glyph *ink* edge rather than the glyph origin.
   They can differ by up to about 1 pt (a glyph's side bearing) from the same word on an upright page. The
   coordinate transform itself is exact; images match to 1e-6 at every rotation.
5. **Reading order** is line-based only: multi-column layouts interleave columns on the same line (separated by tabs);
   tables are not reconstructed.
6. **Cancellation/timeout** granularity is per page for PdfPig extraction. Rendering and OCR are interrupted
   *within* a page through native pause and cancel callbacks, with these limits (measured on the development machine):
   * PDFium polls the pause callback about every 100 page objects. A 3.6 s render was cancelled after 1.27 s, and
     a 1 s render limit fired at 1.09 s.
   * `FPDF_LoadPage` content parsing and `FPDF_ClosePage` cannot be interrupted. A page with 900,000 vector
     operators spends about 1.5 s parsing. Their cost is bounded by `MaxFileSizeBytes`.
   * Tesseract polls its cancel callback during recognition. A 4–5 s recognition was cancelled after about 0.9 s.
7. Synchronous HTTP processing; very large documents hold a request thread-pool worker for their duration.
8. Temp files orphaned by a hard process crash are not swept automatically.
9. ~~Authentication schemes are not configured yet~~ JWT bearer authentication since Phase 1C (Architecture §7.1). Role
   changes and deactivation reach an already issued access token only when it expires (default 15 minutes); the
   refresh token is revoked immediately. The auth rate limit partitions by the connection's remote IP; behind a
   reverse proxy or ingress, forwarded headers must be configured or all clients share one partition.
10. Right-to-left and vertical scripts are not considered by the reading-order strategy.
11. A request body larger than the transport limit (`MaxFileSizeBytes` + 64 KiB) is rejected with **400**
    ("Request body too large", no `errorCode`). The 413 `FileTooLarge` response appears only for files that exceed the limit by
    less than the 64 KiB allowance. Both are rejected before extraction; only the status code differs.
12. The PostgreSQL migration test runs only when `POPROCESSOR_TEST_POSTGRES` is set. It was executed successfully on
    2026-11-23 against a local PostgreSQL development database (`InitialCreate` applied). It is skipped in default runs.
13. **Classification signals that PdfPig cannot provide without rendering:**
    * Whether an image actually shows text (a photo of a document vs a product photo).
    * Image content, blank or near-blank scans, and whether an image is hidden behind other content or by a soft mask.
    * Exact visual overlap: coverage sums the image areas instead of computing their union.
    * Text hidden by being drawn in white or off-colour, or under an image. Only render modes 3/7 are recognised as invisible.
    * Annotations, form fields (AcroForm/XFA) and optional-content (layer) visibility are not considered.
14. **Classification thresholds** are generic defaults. On 2026-11-23 they were checked against 3 sample POs (4 pages)
    using structural metrics only. All pages were digital and classified TextBased/TextOnly, with large margins:
    370–793 letters/digits per page against a threshold of 20, no images, 96–206 vector paths, US Letter size,
    rotation 0, CropBox = MediaBox. Two of the samples share one template. **The image thresholds (10 % / 70 %),
    mixed-content and scanned-page rules have not yet been validated on real documents**, because the samples
    contain no images, scans or rotated pages. Observed edge cases:
    * About 40 % of letters use render mode 2 (fill then stroke, "fake bold"); they are correctly treated as visible
      (regression test added).
    * A few near-white letters that are not on a filled shape (likely white-on-white text) are counted as visible text.
15. **Vector-only pages** (outlined text, drawings) are reported as Unknown with only a path *count*. Path geometry is
    not used as evidence. Such pages are not sent to OCR by default (add `Unknown` to `Ocr:PageContentTypes`).

**OCR (Phase 3):**

16. **Accuracy has only been verified on synthetic, clean, computer-rendered text.** Every asserted test word was
    recognised: 8–24 pt text at 300 DPI, anchor words at 150/200/300 DPI, on 0/90/180/270° pages, with mean
    confidence above 0.85. Real scans
    with noise, skew, low contrast, stamps or handwriting have **not** been measured, and accuracy on them will
    be lower. Handwriting is not supported in practice.
17. **No orientation detection:** text that is upright on screen (after /Rotate) is read. Pages whose *scanned
    content* is sideways or upside down are not auto-rotated, because OSD requires `osd.traineddata` and is not
    enabled. Skew is not corrected beyond what Tesseract tolerates (a few degrees, an assumption not measured here).
18. **Vertical or rotated text within a page** (for example a sideways label) is generally not recognised in `Auto` mode.
19. **Duplicate detection** is heuristic (Architecture §8.4). Heavily misrecognised OCR text at the position of PDF
    text is kept; a correct OCR word is dropped only if it overlaps PDF text with similar content.
20. **Reading order** for OCR words uses the same line-based strategy as PDF text, not Tesseract's block order, so
    multi-column scans interleave columns like digital pages do.
21. **Confidence** is engine confidence only. It is not calibrated, and it is not a probability that a business value is correct.
22. **Windows-focused deployment:** x64 has been verified. x86 binaries are shipped but were not tested. arm64 is
    **not supported**: PDFium is available but Tesseract is not. Linux was not tested.
25. **Process-wide native configuration:** PDFium and Tesseract are loaded once per process from the first resolved
    location. Changing `*:NativeLibraryPath` requires a restart. All hosts in one process share the PDFium lock.
26. **Tesseract data path characters:** paths must be representable in the Windows ANSI code page, or have an
    ASCII 8.3 short name; otherwise startup validation rejects them (AD-41). ASCII-only paths are recommended.
23. **Memory per engine** depends on the traineddata variant and was not measured (assumption to verify in load testing).
24. **Document limits apply to OCR.** The default pixel budget (`MaxPixelsPerDocument` 500 M) covers about 57
    A4 pages at 300 DPI; further pages fail with `DocumentPixelLimitExceeded` (partial result). The 60 s document
    timeout also covers OCR. At the measured 0.45–0.6 s per page this is not reached within the budget on the
    development machine, but a slower server or `tessdata_best` may reach it. Exceeding it fails the whole request
    with `ProcessingTimeout` (all-or-nothing, as in Phase 1).

## 8. Future implementation considerations

* Validate OCR accuracy, DPI and duplicate thresholds on representative, anonymised scanned and mixed documents
  (metrics only, no content stored).
* Validate classification thresholds on representative, anonymised sample PDFs (structural metrics only).
* Move long OCR jobs to the Worker behind a job queue (asynchronous processing; not in Phase 3).
* Optional orientation detection (`osd.traineddata`, PSM 1) and deskew for rotated scans.
* A job table and storage path model in PostgreSQL once asynchronous processing is introduced.
* Authentication (Windows/Negotiate or JWT from the internal IdP) and per-endpoint authorisation.
* Startup sweep of stale temp files; health checks including database readiness.
* Rate limiting for the upload endpoint.

## 9. API contract changes in Phase 2 (all additive)

| Location | New member | Type |
|---|---|---|
| response | `normalizedCoordinateSystem` | `{origin, xAxis, yAxis, unit, referenceBox, rotationApplied}` |
| response | `classification` | `{contentType: DocumentContentType, pageCounts: {textBased, imageBased, mixedContent, empty, unknown}}` |
| response.coordinateSystem | `referenceBox`, `rotationApplied` | `"CropBox"`, `true`: they describe the behaviour Phase 1 already had |
| page | `mediaBox`, `cropBox` | `{x0, y0, x1, y1}` in unrotated user space |
| page | `classification` | `{contentType: PageContentType, rule: PageClassificationRule, evidence: {...}}` |
| page | `images` | `[{x, y, width, height, pixelWidth, pixelHeight, isInline, normalized}]` |
| word | `isVisible` | `bool` |
| word | `normalized` | `{x, y, width, height, isClipped}` or `null` |

Unchanged: `fileName`, `pageCount`, `extractionMethod` (`"PdfText"`/`"OCR"`), `hasExtractableText`, page
`pageNumber/width/height/rotation/extractionMethod/text/wordCount/words`, and word `text/x/y/width/height/confidence`.
For upright, non-rotated words the values are unchanged. For words on rotated pages, `x`/`width` are now the correct
envelope (AD-20).

New enum JSON values (locked by tests):
- `PageContentType` / `DocumentContentType`: `Unknown`, `TextBased`, `ImageBased`, `MixedContent`, `Empty`.
- `PageClassificationRule`: the member names listed in Architecture §4b.

## 10. API contract changes in Phase 3 (all additive)

| Location | New member | Type |
|---|---|---|
| response | `extractionMethods` | `["PdfText"]`, `["OCR"]` or `["PdfText","OCR"]` |
| response | `ocr` | `{pagesCompleted, pagesFailed, pagesSkipped, isPartial}` |
| response | `pixelCoordinateSystem` | `{origin: "TopLeft", xAxis: "Right", yAxis: "Down", unit: "Pixel", referenceBox: "CropBox", rotationApplied: true}` |
| page | `extractionMethods` | origins of the page's words |
| page | `ocr` | `{status, errorCode, raster: {pixelWidth, pixelHeight, dpi, format}, languages, recognizedWordCount, addedWordCount, duplicateWordCount, meanConfidence, durationMs}` |
| word | `extractionMethod` | `"PdfText"` or `"OCR"` |
| word | `pixelBounds` | `{x, y, width, height}` in the page's rendered image (OCR words), otherwise `null` |

Semantics of existing fields:
* `extractionMethod` (document/page) keeps its values. A page is now `"OCR"` when its words came from OCR
  (AD-39). Digital documents are unchanged.
* `confidence` is now populated for OCR words (0..1, AD-38).
* `hasExtractableText` is true when any page has words from either source.
* `x`/`y`/`width`/`height` and `normalized` of OCR words use exactly the same spaces as PDF-text words.

New enum JSON values (locked by tests): `PageOcrStatus` (`NotRequired`, `Completed`, `Failed`, `Skipped`),
`OcrErrorCode` (`RendererUnavailable`, `RenderingFailed`, `PageTooLarge`, `DocumentPixelLimitExceeded`,
`PageGeometryMismatch`, `EngineUnavailable`, `LanguageDataMissing`, `RecognitionFailed`, `InvalidImage`,
`Timeout`, `ResourceAllocationFailed`, `InvalidPageNumber`) and `RasterPixelFormat` (`Gray8`, `Bgra32`). New HTTP
status: **503** with `errorCode` `RendererUnavailable` / `EngineUnavailable` / `LanguageDataMissing`.

## 11. Phase 4: purchase-order foundation (no API change)

No public API contract changed: `POST /api/documents/extract-text` and its response are untouched, and no new
endpoint was added. The purchase-order extraction result has its own serialisable contract
(`PurchaseOrderExtractionJson`, see PurchaseOrderModel.md §8) for future endpoints and persistence. No packages,
database tables or migrations were added.

**Known limitations of the Phase 4 foundation:**
1. Word references are indexes into the word list of one extraction result. They are valid only together with
   that result; re-extracting a document can change the indexes. Persisting evidence will need the extraction
   result, or a snapshot of it, to be stored alongside.
2. `Money.TryParseInvariant` only accepts the invariant format. Locale-specific number and date formats
   (`1.234,50`, `15.03.2026`) are interpretation rules for the extraction phases.
3. Line-item `references` are free name/value pairs and are not addressable by `FieldPath`. Candidates for them
   will need a catalogue extension when line-item extraction is designed.
4. No business validation rules exist yet, so `validation` is whatever a future `IPurchaseOrderValidator` reports.
5. JSON timestamps are written by the default (HTML-safe) encoder, so `+` in offsets appears as `+`. This is
   valid JSON and decodes to `+`.

## 12. Phase 5: header extraction (no API change)

No public API contract, package, database table or migration changed. Header extraction is available through
`IPurchaseOrderExtractor` in the Application layer, registered by `AddApplication`; no endpoint calls it yet.

**Known limitations** (see PurchaseOrderModel.md §9.6):
1. English labels only. Other languages and customer-specific labels or layouts are Phase 7 profiles.
2. Supported layouts: same-line, below-label and block. Values far from their labels and labels split across lines
   are not found.
3. Ambiguous dates and amounts always require review; there is no document-locale inference.
4. Malformed values produce no candidate and no per-value diagnostic. The strategy contract returns candidates only.
5. City, postal code and region are not split out of address lines. Country detection uses .NET region names,
   alpha-3 codes and the USA/UK aliases.
6. The synthetic test PDFs are written as Latin-1, so `€` cannot be embedded in them. Euro-sign parsing is
   therefore tested on directly built word models.
