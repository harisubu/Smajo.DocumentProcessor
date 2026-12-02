# Smajo.Epicor.POProcessor – Security and Data Handling

Phase 7a. This document covers how customer purchase-order data is kept out of the repository, logs and diagnostics,
and the **outstanding** Git history exposure with its remediation runbook.

## 1. Data classification

| Data | Where it may exist | Never in |
|---|---|---|
| Uploaded PDFs (customer documents) | Request memory and temp files while processing; **since Phase 1D** the permanent document store (`DocumentStorage:RootPath`, write-once, read-only files) for documents uploaded through `POST /api/documents`. The stateless `extract-*` endpoints still store nothing | Git, logs, PostgreSQL |
| Extracted text, words and purchase-order values | API response bodies; **since Phase 1D** the document store (gzip text-extraction artifacts) and PostgreSQL (`extraction_results`, current values, corrections and `audit_events`, which contain values and file names) | Git, application logs |
| User accounts (Phase 1C) | PostgreSQL: user name, e-mail, display name, salted password hashes, refresh-token **hashes** | Git, logs, audit data (no passwords, hashes or tokens) |
| Unredacted test originals and sanitizer profiles | A local folder **outside** the working tree (for example `C:\POSamples\`) | Git (also guarded by `.gitignore`) |
| Approved test fixtures | `tests/.../Fixtures/`, listed with their SHA-256 in `tests/FixtureAllowlist.json` | – |
| Tesseract language data (public, Apache-2.0) | Provisioned per environment (README, `docs/Deployment.md` §4 and §8) | Git (see §5) |

**Retained customer data (Phase 1D).** The document store and the database are now customer-data stores:
* restrict `DocumentStorage:RootPath` and the database to the service accounts of the API and the Worker; back both up
  together (a database row without its file, or the reverse, breaks the evidence chain);
* encrypt the volume and the database at rest according to the hosting policy;
* retention periods and deletion of retained documents are business decisions that are not implemented yet; files
  are never deleted by the application (only uncommitted files of a failed upload or processing run are removed).

## 2. Logging policy (unchanged, verified in Phase 7a)

* Application logs contain counts, sizes, durations, page numbers, status values, error codes and exception **type
  names** only. No log message contains document text, extracted values, the upload file name or an exception
  message. Every message is a `[LoggerMessage]` template; reviewed placeholders: `PageCount`, `WordCount`, `SizeBytes`,
  `DurationMs`, `Status`, `ErrorCode`, `ExceptionType`, `Languages`, `PixelWidth`/`PixelHeight` and similar.
* No request or response body logging is configured (`UseHttpLogging`/`UseW3CLogging` are not used).
* New log messages must follow the same rule; reviewers check placeholders in every `[LoggerMessage]`.

## 3. API responses contain document data

Response bodies are customer data. Both endpoints return extracted text by design (`extract-text`: every word;
`extract-purchase-order`: values, raw text, candidates and evidence). In addition:

* `LineItems.UnattachedContinuation` warning **messages quote extracted document text** (the continuation line that
  could not be attached to a row).
* `extract-text` echoes the upload **file name**, which can itself identify a customer or order.
* Problem responses (4xx/5xx) contain the service's own error messages only, never document text.

Therefore an ingress controller, API gateway, service mesh, reverse proxy or diagnostic middleware **must not log
request or response bodies** of `/api/documents/*`, and support captures (HAR files, `curl -o`, Swagger UI downloads)
must be treated as customer data and deleted after use. `.gitignore` excludes `response_*.json` (Swagger UI download
names) and `extraction-output/` folders as a guard; they are not a substitute for deleting such files.

## 4. Fixture protection

Only synthetic or properly sanitized documents may be committed. `FixtureProtectionTests` (unit tests, run on every
test run) enforce it. See `tests/README.md` for the approval workflow.

* **By content:** every PDF anywhere in the working tree (detected by the `%PDF-` signature, any file name) and every
  PNG/JPEG/TIFF under a `Fixtures` directory must be listed in `tests/FixtureAllowlist.json` with its **exact
  SHA-256**. A renamed, replaced or edited file fails until the allowlist change is reviewed.
* **Content rules** for approved PDFs: no document information other than Producer and dates, no XMP metadata, no
  images, annotations or attachments, no active content (JavaScript, actions, URIs, forms), no encryption, no object
  streams; e-mail addresses only on reserved domains (`example.com`, `.example`, `.invalid`, `.test`).
* **Original values (local only):** with `POPROCESSOR_FIXTURE_PROFILES` (and optionally `POPROCESSOR_LOCAL_FIXTURES`)
  set, the test also searches every repository text file and every fixture's text for the original values that the
  sanitizer profiles replace. It reports the file and the profile, **never the value**. This check found and Phase 7a
  removed five original values from tests and documentation (a unit price, two dates, a city and a product
  description).
* `.gitattributes` marks `*.pdf` as binary: the fixtures are pure ASCII, and `core.autocrlf=true` would otherwise
  rewrite them on checkout (breaking both the PDFs and their approved hashes).

Limitations: content inspection cannot prove that a sanitized replica contains no real data; the hash binds the
approval to the reviewed bytes, and the local original-value scan only knows the values listed in the profiles.

## 5. Outstanding: sensitive data in Git history

**Status: open.** Commit `e85576d` ("PO Order Header Extraction Implementation") on `origin/main` contains:

* `tests/Smajo.Epicor.POProcessor.IntegrationTests/Fixtures/PurchaseOrder_380215.pdf`: an **unredacted customer
  purchase order**;
* earlier fixture replicas and tests or documentation that still contained original commercial values (since replaced
  in the working tree);
* `src/Smajo.Epicor.POProcessor.API/tessdata/eng.traineddata` (public Apache-2.0 data, not sensitive, but a 4 MB binary
  that Phase 7a's ignore rule is meant to keep out of the repository).

Deleting these files from the working tree, and committing the deletion, removes them **only from future commits**.
Every earlier commit, every clone, fork and pull-request ref, and every backup still contains them. Removing them from
history requires the runbook below, which has **not** been executed and must only be executed with explicit approval
and the repository owner's coordination.

## 6. History-remediation runbook (do not execute without approval)

This runbook rewrites shared history. It cannot guarantee that every existing copy is removed (see step 7).

### Step 1 – Coordinate

1. Agree a time window with the repository owner and every collaborator. Inventory everyone with a clone, fork or CI
   cache (build agents, deployment scripts, IDE workspaces).
2. Ask collaborators to push or back up all unmerged work, then stop pushing until step 5 is complete.
3. Inventory open pull requests and branches; they will need to be rebased or recreated.
4. Decide whether the exposure must be reported (customer contract, data-protection officer, GDPR assessment) — the
   unredacted PDF contains business-party data. Record the decision.
5. Hosting provider: confirm admin rights to force-push, unprotect `main` temporarily, and to request removal of cached
   views and pull-request refs (GitHub: contact GitHub Support for cached views and `refs/pull/*`, which a force-push
   does not remove).

### Step 2 – Back up and plan recovery

1. Make an offline mirror before changing anything: `git clone --mirror <remote> POProcessor-pre-rewrite.git`.
2. Store that mirror **encrypted and access-restricted**: it contains the sensitive file. Record where it is, who can
   access it and when it will be destroyed (after the rewrite is verified and accepted).
3. Recovery: if the rewrite fails, push the mirror back (`git push --mirror`) from the backup, with the same
   coordination.

### Step 3 – Rewrite history (choose one)

All commands run in a **fresh mirror clone** (`git clone --mirror <remote> rewrite.git`), never in a working clone.

* **Option A – `git filter-repo` (recommended; maintained by the Git project).** Remove the paths:

  ```
  git filter-repo --invert-paths \
    --path tests/Smajo.Epicor.POProcessor.IntegrationTests/Fixtures/PurchaseOrder_380215.pdf \
    --path src/Smajo.Epicor.POProcessor.API/tessdata/eng.traineddata
  ```

  For fixture replicas or text that contained original values in earlier commits, either remove those paths too (and
  re-add the current approved versions in a new commit), or replace the values with `--replace-text <file>` using a
  local-only expressions file (never committed; it contains the original values).
* **Option B – BFG Repo-Cleaner.** `bfg --delete-files PurchaseOrder_380215.pdf rewrite.git`; then
  `git reflog expire --expire=now --all && git gc --prune=now --aggressive`. BFG protects the latest commit by
  default, so first commit the deletion on `main`.
* **Option C – new repository.** Create a fresh repository from the current, verified working tree (one initial
  commit), archive the old repository read-only with restricted access, then delete it once the retention decision
  allows. Simplest and most certain for the rewritten repository, but loses the commit history.

Rewriting changes the hash of every commit from the first affected commit onward; signed commits lose their
signatures.

### Step 4 – Replace remote branches (force-push, coordinated)

1. Temporarily allow force-pushes on the protected branches.
2. `git push --force --mirror <remote>` from the rewritten mirror (or push the rewritten branches and tags
   explicitly). Delete remote branches that only contained the removed data.
3. Restore branch protection immediately afterwards.
4. Ask the hosting provider to purge cached views and `refs/pull/*` that still reference old commits; run its
   garbage collection if available.

### Step 5 – Collaborators resynchronise

* Everyone **re-clones**. Do not `git pull` into an old clone: merging old history back reintroduces the data.
* Unmerged work is moved by exporting patches from the old clone (`git format-patch`) and applying them in the new
  clone, after checking that the patches do not contain the removed files.
* Delete old clones, CI caches and workspaces after their work is moved.

### Step 6 – Verify

In a fresh clone of the rewritten remote:

* `git log --all --oneline -- tests/Smajo.Epicor.POProcessor.IntegrationTests/Fixtures/PurchaseOrder_380215.pdf`
  prints nothing.
* `git rev-list --all --objects | grep -i "\.pdf$"` lists only approved fixtures.
* Search all historical blobs for original values with a local-only expressions file, for example
  `git grep -F -f <local-values.txt> $(git rev-list --all)` (the values file stays outside the repository).
* The current tree builds, and all tests pass (including `FixtureProtectionTests`).
* The old commit `e85576d` is no longer reachable: `git cat-file -t e85576d` fails in the fresh clone.

### Step 7 – Limitations

History rewriting **cannot guarantee removal of every existing copy**:

* existing clones, forks and mirrors keep the old history until their owners delete them;
* backups (hosting-provider backups, developer machine backups, the step 2 mirror) keep it until they expire or are
  destroyed;
* hosting caches, pull-request refs, search indexes and CI artefacts may keep it until purged by the provider;
* anyone who downloaded the file already has it.

Treat the document as exposed to everyone who had access to the repository. Remediation reduces further exposure; it
does not undo past access.
