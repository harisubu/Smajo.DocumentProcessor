# Third-party notices – Smajo.Epicor.POProcessor

This folder is copied next to the application binaries on build and publish (`third-party-notices\`). It contains
the licence texts and notices for the third-party components that are **redistributed** with the application.

Inventory verified on 2026-11-24 against the NuGet packages, the native binaries themselves (PE import tables and
embedded version strings) and the upstream repositories at the matching version tags. Every licence below permits
redistribution in binary form, subject to keeping the copyright and licence notices. That is the purpose of this
folder.

## Native components

| Component | Exact version | Distributed file(s) | Licence | Source | Notice file(s) |
|---|---|---|---|---|---|
| PDFium | chromium/8152 (bblanchon.PDFium.Win32 159.0.8152) | `pdfium.dll` (non-V8, non-XFA) | BSD-3-Clause, plus Apache-2.0 for parts of the code (both in PDFium's LICENSE) | https://pdfium.googlesource.com/pdfium, binary build https://github.com/bblanchon/pdfium-binaries | `pdfium/pdfium.txt` |
| PDFium binary packaging | 159.0.8152 | (build scripts, not code in the DLL) | MIT | https://github.com/bblanchon/pdfium-binaries | `pdfium/LICENSE-pdfium-binaries.txt` |
| Libraries compiled into `pdfium.dll` | as shipped in release chromium/8152 | `pdfium.dll` | FreeType (FTL), ICU, libjpeg-turbo, libpng, zlib, OpenJPEG (BSD-2), Little CMS (MIT), Abseil, Highway (Apache-2.0), HarfBuzz, AGG 2.3, fast_float, dragonbox, simdutf, llvm-libc | `licenses/` folder of the release archive `pdfium-win-x64.tgz` | `pdfium/*.txt`, `pdfium/libjpeg_turbo.*` |
| Tesseract OCR engine | 5.5.0 (`TessVersion()` of the shipped DLL) | `x64\tesseract55.dll`, `x86\tesseract55.dll` | Apache-2.0 (no NOTICE file upstream) | https://github.com/tesseract-ocr/tesseract (tag 5.5.0) | `tesseract/tesseract-5.5.0-LICENSE.txt` |
| TesseractOCR (binary build and packaging) | 5.5.2 | provides the two Tesseract/Leptonica DLL pairs | Apache-2.0 (declared in the nuspec and README; the repository has no LICENSE file) | https://github.com/Sicos1977/TesseractOCR | `tesseract/TesseractOCR-5.5.2-NOTICE.txt` |
| Leptonica | 1.85.0 | `x64\leptonica-1.85.0.dll`, `x86\leptonica-1.85.0.dll` | Leptonica licence (BSD-2-Clause style) | https://github.com/DanBloomberg/leptonica (tag 1.85.0) | `leptonica/leptonica-1.85.0-license.txt` |
| libpng (statically linked into Leptonica) | 1.6.37 | `leptonica-1.85.0.dll` | libpng licence | https://github.com/pnggroup/libpng (tag v1.6.37) | `leptonica/libpng-1.6.37-LICENSE.txt` |
| zlib (statically linked into Leptonica) | 1.2.11 | `leptonica-1.85.0.dll` | zlib licence | https://github.com/madler/zlib (tag v1.2.11, licence from `zlib.h`) | `leptonica/zlib-1.2.11-license.txt` |
| libjpeg-turbo (statically linked into Leptonica) | 2.0.6 | `leptonica-1.85.0.dll` | IJG licence + BSD-3-Clause + zlib licence | https://github.com/libjpeg-turbo/libjpeg-turbo (tag 2.0.6) | `leptonica/libjpeg-turbo-2.0.6-LICENSE.md`, `leptonica/libjpeg-turbo-2.0.6-README.ijg` |
| libtiff (statically linked into Leptonica) | 4.3.0 | `leptonica-1.85.0.dll` | libtiff licence (BSD-style) | https://gitlab.com/libtiff/libtiff (tag v4.3.0) | `leptonica/libtiff-4.3.0-COPYRIGHT.txt` |

**Advertising clause (libjpeg-turbo / IJG):** "This software is based in part on the work of the Independent JPEG
Group." The IJG licence requires this statement in the documentation of binary distributions that include its code.
It applies to both `pdfium.dll` and `leptonica-1.85.0.dll`.

**Not verified (reported, not guessed):**
* libtiff in `leptonica-1.85.0.dll` contains the LZMA codec, which indicates a statically linked **liblzma**
  (XZ Utils). Its version could not be determined from the binary. liblzma is in the public domain up to version
  5.2 and under 0BSD from 5.4; neither requires attribution, so no notice file is included. Confirm with the
  TesseractOCR maintainer if a full bill of materials is required.
* WebP and OpenJPEG code were **not** found in `leptonica-1.85.0.dll`, only Leptonica's stub functions.
* The Tesseract and Leptonica DLLs are third-party builds by the TesseractOCR maintainer and are not reproducibly
  built. Their contents were checked only by inspecting imports and embedded strings. For a fully controlled supply
  chain, build Tesseract 5.5.0 and Leptonica 1.85.0 from source internally.

## Language data (deployed separately, not part of the build output)

| Component | Version | Licence | Source | Notice file |
|---|---|---|---|---|
| `eng.traineddata` (tessdata_fast) | commit of 2024-08-01, SHA-256 `7D4322BD…170B2` | Apache-2.0 (no NOTICE file upstream) | https://github.com/tesseract-ocr/tessdata_fast | `tessdata/tessdata_fast-LICENSE.txt` |

## Managed NuGet packages

| Package | Version | Licence | Source | Notice file |
|---|---|---|---|---|
| Microsoft.AspNetCore.Authentication.JwtBearer (Phase 1C), Microsoft.AspNetCore.OpenApi, Microsoft.EntityFrameworkCore (+ .Abstractions, .Relational), Microsoft.Extensions.* (Configuration, DependencyInjection, Hosting, Logging, Options, Caching, FileProviders, Primitives, …), System.Diagnostics.EventLog | 10.0.15 | MIT (.NET Foundation and Contributors) | https://github.com/dotnet/dotnet | `managed/dotnet-MIT-LICENSE.txt` (the packages also carry `THIRD-PARTY-NOTICES.TXT` inside the .nupkg) |
| Microsoft.OpenApi | 2.13.0 | MIT | https://github.com/microsoft/OpenAPI.NET | `managed/OpenAPI.NET-2.13.0-LICENSE.txt` |
| Microsoft.IdentityModel.* (Abstractions, JsonWebTokens, Logging, Protocols, Protocols.OpenIdConnect, Tokens; dependencies of JwtBearer) | 8.19.2 | MIT (licence expression and copyright from the .nuspec files) | https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet | `managed/IdentityModel-8.19.2-LICENSE.txt` |
| Npgsql | 10.0.4 | PostgreSQL License | https://github.com/npgsql/npgsql | `managed/npgsql-10.0.4-LICENSE.txt` |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL License | https://github.com/npgsql/efcore.pg | `managed/efcore.pg-10.0.4-LICENSE.txt` |
| PdfPig | 0.1.16 | Apache-2.0 (no NOTICE file upstream) | https://github.com/UglyToad/PdfPig | `managed/PdfPig-0.1.16-LICENSE.txt` |
| Swashbuckle.AspNetCore.SwaggerUI | 10.3.1 | MIT | https://github.com/domaindrivendev/Swashbuckle.AspNetCore | `managed/Swashbuckle-10.3.1-LICENSE.txt` |
| swagger-ui (JavaScript assets embedded in Swashbuckle.AspNetCore.SwaggerUI) | the version embedded by Swashbuckle 10.3.1 (not individually verified) | Apache-2.0 | https://github.com/swagger-api/swagger-ui | `managed/swagger-ui-LICENSE.txt` |

Build-time only (not redistributed): xunit.v3, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk,
Microsoft.AspNetCore.Mvc.Testing, Microsoft.EntityFrameworkCore.Design (`PrivateAssets`) and dotnet-ef.

The .NET 10 runtime and the Microsoft Visual C++ 2015–2022 Redistributable are installed separately on the
server under their own Microsoft licence terms; they are not part of this distribution.
