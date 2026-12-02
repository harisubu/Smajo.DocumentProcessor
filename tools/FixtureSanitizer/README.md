# FixtureSanitizer

Creates **sanitized layout replicas** of real, text-based purchase-order PDFs for use as test fixtures. It is a
standalone developer tool: it is not part of the solution, the service or the test run.

```
dotnet run --project tools/FixtureSanitizer -c Release -- <profile.json> <original.pdf> <replica.pdf>
```

The output is deterministic: the same profile and original always give the same replica, byte for byte.

## Profiles are local-only

A profile names the printed values it replaces, so it contains **original values**. Profiles of real documents are
kept next to the originals, outside the repository (for the committed fixtures: `C:\POSamples\FixtureProfiles\`), and
are never committed. The source code of this tool contains no document data. As a guard, `.gitignore` excludes any
`FixtureProfiles/` or `POSamples/` folder and `tools/FixtureSanitizer/profiles/` should they be copied into the
repository.

```json
{
  "comment": "Local-only profile. Contains original values: never commit.",
  "keep":    ["Phone:", "Fax:", "Vendor:", "Ship", "To:", "Poland", "Sp.", "z", "o.o."],
  "regions": [ { "page": 1, "minX": 0, "maxX": 600, "minY": 700, "maxY": 800, "mode": "All" } ],
  "values":  [ { "page": 1, "minY": 399, "maxY": 402, "from": "<printed value>", "to": "<synthetic value>" } ]
}
```

* `keep`: words that are never replaced (form labels, countries, legal forms).
* `regions`: party data. Every word whose first letter starts in the region (visible-page points, Y up) is replaced
  **irreversibly**: each letter by one representative of its Helvetica width class (case kept), each digit by `0`
  (`mode: "Digits"` replaces digits only). Letters whose width is unique in their case (m, w, r, M, W, L, J, I) keep
  their glyph, because a narrower glyph would open a gap and split the word.
* `values`: commercial values (PO numbers, item identifiers, quantities, prices, amounts, dates). A word whose visual
  (left-to-right) text equals `from` on that page and baseline range is replaced letter by letter by `to`, which must
  have the same length and should use letters of equal width. Every value rule must match **exactly once**, otherwise
  the tool fails (this catches typos and layout drift).

Synthetic values keep the printed format (decimal comma or point, scale, `/1` pricing quantity, glued units such as
`3,00EA`, date order) and stay consistent: quantity × unit price = line amount, line amounts sum to the subtotal and
total, and release quantities sum to the line quantity.

## What a replica preserves

* Every letter at its original baseline position, size and rendering mode, in the original **drawing order**.
* One text object and one `TJ` show operator per original text run, with per-letter adjustments, so PdfPig reports
  the same runs (text sequences), the same words and the same letter-chaining behaviour (for example the touching
  "EA" / quantity runs of the Epicor Order Qty cell, see AD-65).
* Verified for the committed fixtures: identical word counts per page, identical run counts, identical multi-run
  words, and word boxes within 1 pt of the original.

Not preserved: the embedded font (replicas use standard Helvetica, whose metrics match the original
Microsoft Sans Serif closely), vector graphics (table rules and boxes) and images.

## Fixture policy

* Committed fixtures must not contain real party names, addresses, contact details, identifiers or commercial values.
* Unredacted originals (and their profiles) are **local-only**. Tests that need the originals read them from the
  directory in the environment variable `POPROCESSOR_LOCAL_FIXTURES` and are skipped with a reason when it is not set,
  for example:

```
$env:POPROCESSOR_LOCAL_FIXTURES = 'C:\POSamples'
```

## Approving a replica

A new or regenerated replica is only usable after approval (Phase 7a, see `tests/README.md`, "Fixture approval"):

1. Keep the original and its profile outside the repository working tree (`C:\POSamples\`,
   `C:\POSamples\FixtureProfiles\`). Profiles must quote the original's file name in `comment`
   (`"... for 'Name.pdf'. ..."`), so the local original-value scan can find the party words it replaces.
2. Write the replica into `tests/Smajo.Epicor.POProcessor.IntegrationTests/Fixtures/` and review its text.
3. Add its SHA-256 to `tests/FixtureAllowlist.json` (`kind: "Sanitized"`).
4. Run `FixtureProtectionTests` with `POPROCESSOR_FIXTURE_PROFILES` and `POPROCESSOR_LOCAL_FIXTURES` set: the test
   fails if any distinctive original value (a name, place, identifier, price or date from the profile) appears in a
   fixture or anywhere else in the repository. Failures name the file and profile, never the value.
