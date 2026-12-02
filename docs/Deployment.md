# Smajo.Epicor.POProcessor – Windows On-Premises Deployment (Rendering and OCR)

This guide covers the local PDFium and Tesseract dependencies introduced in Phase 3. After deployment the service
needs **no internet access**: nothing is downloaded at runtime (no packages, native libraries or language data).

## 1. Prerequisites on the server

| Component | Version | Source | Notes |
|---|---|---|---|
| Windows Server / Windows | **x64** (verified). x86 binaries are included but untested | | arm64 is **not supported**: there is no Tesseract build |
| ASP.NET Core Runtime | 10.0.x (x64) | Internal software repository | The API is a framework-dependent publish; the Worker also needs the .NET 10 runtime |
| Microsoft Visual C++ 2015–2022 Redistributable | latest 14.x, **same architecture as the process** | Internal software repository (`vc_redist.x64.exe`) | Required by `tesseract55.dll` and `leptonica-1.85.0.dll`. PDFium does not need it |
| Tesseract language data | `eng.traineddata` (plus any additional languages) | §4 | Not stored in the source repository |

No desktop PDF viewer, Tesseract installer or other OCR application is required. PDFium and Tesseract are deployed
as private DLLs next to the application.

## 2. Build and publish (on the build machine)

```powershell
dotnet publish src/Smajo.Epicor.POProcessor.API    -c Release -r win-x64 --self-contained false -o out\API
dotnet publish src/Smajo.Epicor.POProcessor.Worker -c Release -r win-x64 --self-contained false -o out\Worker
```

The published folder contains the native libraries (verified on 2026-11-24):

```
out\API\
  Smajo.Epicor.POProcessor.API.exe, *.dll, appsettings.json
  pdfium.dll                       ← PDFium 159.0.8152 (non-V8, non-XFA build)
  x64\tesseract55.dll              ← Tesseract 5.5
  x64\leptonica-1.85.0.dll         ← Leptonica 1.85
  x86\...                          (32-bit copies; unused by an x64 process)
```

Without `-r`, `pdfium.dll` is placed in `runtimes\win-x64\native\` instead. Both layouts are found automatically.

## 3. Recommended directory layout

```
D:\Smajo\POProcessor\
  API\                         published API (read + execute for the service account)
  Worker\                      published Worker (read + execute)
  tessdata\                    language data, shared by API and Worker (read only)
    eng.traineddata
  third-party-notices\         licence texts shipped with the native binaries (§5)
E:\SmajoTemp\POProcessor\      temporary upload files (modify; service account only)
```

Configuration (environment variables of the service, or `appsettings.Production.json` next to the binaries):

```powershell
Tesseract__DataPath        = D:\Smajo\POProcessor\tessdata
Tesseract__Languages       = eng
TemporaryStorage__RootPath = E:\SmajoTemp\POProcessor
# Only if the native DLLs are deployed outside the application folder:
Pdfium__NativeLibraryPath    = D:\Smajo\POProcessor\native\pdfium
Tesseract__NativeLibraryPath = D:\Smajo\POProcessor\native\tesseract
```

All other settings and their defaults are listed in TechnicalDecisions.md §6.2. No path is hardcoded; relative
`Tesseract:DataPath` values are resolved against the application directory.

**Use ASCII characters in `Tesseract:DataPath`.** The bundled Tesseract build opens language files through ANSI
file APIs. Paths with characters outside the Windows ANSI code page work only through their 8.3 short name, and
are otherwise rejected at startup with a message saying so. PDFium and the temporary directory have no such
restriction.

### Permissions (service account)

| Path | Permission |
|---|---|
| `API\`, `Worker\` (including `x64\`, `pdfium.dll`) | Read & execute. No write access: DLLs are loaded only from these explicit paths |
| `tessdata\` | Read |
| Temporary directory | Modify, restricted to the service account (it holds uploaded PDFs briefly) |
| Network | No outbound internet access is required. PostgreSQL access is only needed when the database is used |

Rendered page images are held in process memory only and are never written to disk.

No administrator rights are needed at runtime. On 2026-11-24 the published API and Worker were started from their
publish folders by a standard, non-administrator Windows user and processed digital, scanned and mixed PDFs.
Running under a real Windows service account was not tested, because creating a service needs administrator
rights; the permissions above are what such an account needs. Installing the service and the VC++ runtime are
the only steps that require an administrator.

## 4. Installing OCR language data

Language data is obtained once, on a machine with internet access, and copied to the server. The application
never downloads it.

1. Download from the official Tesseract repositories (Apache-2.0):
   * `tessdata_fast`: smaller and faster; used for the Phase 3 tests.
     `https://github.com/tesseract-ocr/tessdata_fast/raw/main/eng.traineddata`
   * `tessdata_best`: more accurate and slower (recommended to evaluate on real scans).
     `https://github.com/tesseract-ocr/tessdata_best/raw/main/eng.traineddata`
2. Verify the file hash and record it in the internal software inventory. The `tessdata_fast` `eng.traineddata`
   used in testing has SHA-256 `7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2`.
3. Copy the file to `tessdata\` on the server.

**Additional languages:** copy `<code>.traineddata` (for example `deu.traineddata`) into the same folder and set
`Tesseract__Languages=eng+deu`, then restart the service. Every listed language must exist; otherwise the service
refuses to start with a message naming the missing file. Each extra language increases the engine's memory use
and recognition time.

The engine runs in LSTM-only mode (OEM 1), so files from `tessdata`, `tessdata_fast` and `tessdata_best` all work.
Orientation detection (`osd.traineddata`) is not used in Phase 3.

## 5. Third-party notices (licence compliance)

The NuGet packages do not contain the licence texts of the bundled native code. The repository therefore provides
them in `third-party-notices/`, and every build and publish copies that folder next to the binaries
(`out\API\third-party-notices\`, `out\Worker\third-party-notices\`; verified on 2026-11-24, 36 files each).
Keep the folder in every internal distribution. The inventory, with exact versions, licences and sources, is in
`third-party-notices/THIRD-PARTY-NOTICES.md`. In summary:

* **PDFium**: BSD-3-Clause + Apache-2.0, plus FreeType, ICU, libjpeg-turbo, libpng, zlib, OpenJPEG, LittleCMS,
  Abseil, HarfBuzz, AGG and others. Copied verbatim from release `chromium/8152`.
* **Tesseract 5.5.0** (Apache-2.0), the **TesseractOCR 5.5.2** packaging (Apache-2.0), **Leptonica 1.85.0**
  (BSD-2-style) and its statically linked libpng 1.6.37, zlib 1.2.11, libjpeg-turbo 2.0.6 and libtiff 4.3.0.
* **Language data**: Apache-2.0. The tessdata licence text is included, but the `.traineddata` files themselves
  are deployed separately (§4).
* The libjpeg/IJG licence requires the statement "This software is based in part on the work of the
  Independent JPEG Group" in the documentation of binary distributions. Include it in the product documentation.

## 6. Startup validation and verification

When `Ocr:Enabled` is `true` (the default), the host checks the following at startup and **refuses to start**
with a descriptive `OptionsValidationException` if anything is missing:

* `Tesseract:DataPath` exists and contains `<language>.traineddata` for every configured language;
* `Tesseract:Languages` is syntactically valid (no paths);
* `tesseract55.dll` and `leptonica-1.85.0.dll` exist (in `Tesseract:NativeLibraryPath` or `<app>\x64`);
* `pdfium.dll` exists (in `Pdfium:NativeLibraryPath` or the application folder).

Libraries are loaded when the first page is rendered or recognised. If loading fails at that point (typically
because the VC++ runtime is missing), requests return **503** with `errorCode`
`EngineUnavailable` / `RendererUnavailable`. Pages that fail individually return a partial **200** response.

Verification after installation:

1. Start the service and check the log for `Now listening on`. The first OCR request logs
   `Tesseract <version> engine initialised (languages: eng)`.
2. `GET /health` → `{"status":"Healthy"}`.
3. Upload a non-confidential test scan. Its pages should report `ocr.status = "Completed"` and words with
   `extractionMethod = "OCR"`.

To run without OCR (for example on a host without language data), set `Ocr__Enabled=false`. Image pages are then
reported with `ocr.status = "Skipped"`.

## 7. Offline checklist

- [ ] .NET 10 runtime and VC++ 2015–2022 x64 redistributable installed from the internal repository
- [ ] Published API/Worker folders contain `pdfium.dll` and `x64\tesseract55.dll`, `x64\leptonica-1.85.0.dll`
- [ ] `tessdata\` contains every configured `.traineddata` file, hashes recorded
- [ ] `Tesseract__DataPath` and `TemporaryStorage__RootPath` set; ACLs as in §3
- [ ] `third-party-notices\` folder present next to the binaries (§5)
- [ ] Service starts without internet access; `/health` OK; test scan returns OCR words
- [ ] Optional (recommended once per environment): repeat the offline test on a server **without a network
      route**, or with an outbound-deny firewall rule for the service executable. The development verification
      could only monitor connections, not block them (TechnicalDecisions.md §3a, "Offline operation").

Supported platform: **Windows x64**. x86 binaries are shipped but untested; arm64 is not supported (no Tesseract build).

## 8. Language data in containers (Docker / Kubernetes, target for Phase 7h)

The production target is Docker containers on Kubernetes (possibly K3s). The language data is provisioned the same
way in every environment: **outside the source repository**, from an internal artefact store, hash-verified, read
only, and never downloaded by the application.

**Prerequisite not yet met:** the published build contains **Windows** native libraries only
(`runtimes/win-x64|win-x86|win-arm64`). A Linux container image needs Linux builds of Tesseract 5.5, Leptonica and
PDFium (or Windows containers). Selecting and verifying them is part of Phase 7h; until then this section describes
only the language-data handling.

Options, in order of preference:

1. **Bake into the image** (immutable, versioned with the image). The CI pipeline fetches `eng.traineddata` from the
   internal artefact store, verifies it, and copies it into the image:

   ```dockerfile
   # build context contains tessdata/eng.traineddata fetched by CI (not from Git)
   COPY tessdata/ /app/tessdata/
   RUN echo "7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2  /app/tessdata/eng.traineddata" | sha256sum -c -
   ENV Tesseract__DataPath=/app/tessdata \
       Tesseract__Languages=eng
   ```

2. **Read-only volume**, when language files must change without rebuilding the image: an init container copies
   the files from an internal "language data" image into an `emptyDir`, or a `ReadOnlyMany` volume is mounted.
   Mount it `readOnly: true` and set `Tesseract__DataPath` to the mount path.

A `ConfigMap` or `Secret` is **not** suitable: their 1 MiB limit is below the size of `eng.traineddata`
(about 4 MB for `tessdata_fast`, about 15 MB for `tessdata_best`), and the files are not secret.

Behaviour when the data is missing: with `Ocr__Enabled=true` the host **refuses to start** with
`OptionsValidationException: Tesseract language data 'eng.traineddata' is missing from Tesseract:DataPath. Language
files are never downloaded automatically.` (verified in Phase 7a). In Kubernetes the pod therefore fails fast
(CrashLoopBackOff) with that message in its log, instead of failing the first scanned upload. Separate liveness and
readiness probes are part of Phase 7h.

Local development and CI use the same file: README "OCR tests" (`POPROCESSOR_TEST_TESSDATA` for tests,
`Tesseract__DataPath` for running the API). A CI job that should run the real-OCR tests restores the file from the
artefact store and verifies the hash before the test step; without it, those tests are reported as skipped.
