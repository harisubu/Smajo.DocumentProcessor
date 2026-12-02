# Smajo.Epicor.POProcessor – Canonical Purchase-Order Model, Evidence and Header Extraction (Phases 4–5)

Phase 4 establishes the **foundation** for turning the unified extracted document (Phases 1–3) into structured
purchase-order data: a customer-independent domain model, field-level evidence and provenance, candidates and their
resolution, separated confidence concepts, an extraction lifecycle, validation contracts and a JSON contract.

**Phase 5 adds deterministic header extraction** (section 9). Line items, customer profiles, business rules,
confidence scoring and persistence do not exist yet. Everything below marked *future* is a design only.

| Area | Status |
|---|---|
| Canonical model (header, parties, addresses, line items, money) | Implemented (Domain) |
| Field paths and field catalogue | Implemented (Domain) |
| Evidence, candidates, resolutions, assembly of the PO from selected candidates | Implemented (Domain) |
| Extraction confidence type, lifecycle and result | Implemented (Domain) |
| Structural value-object validation | Implemented (constructors, `TryCreate` / `TryParseInvariant`) |
| Validation report contract (structural vs business) | Implemented (Domain) |
| Extraction context and contracts (`IPurchaseOrderExtractor`, `IFieldExtractionStrategy`, `IFieldResolver`, `IPurchaseOrderValidator`) | Contracts (Phase 4); header implementations: strategies, `HeaderFieldResolver`, `PurchaseOrderHeaderExtractor` (Phase 5, section 9). No `IPurchaseOrderValidator` implementation |
| JSON contract and mapping | Implemented (Application); not exposed by an endpoint |
| Header extraction (rules-based, generic English labels) | **Implemented (Phase 5, section 9)** |
| Line-item extraction, customer profiles, business rules, confidence scoring, review UI, persistence, endpoint | *Future phases* |

## 1. Layering

```
Domain/PurchaseOrders        value objects, canonical model, field catalogue, evidence, candidates, resolutions,
                             validation report, lifecycle/result               (no dependencies; System.* only)
Application/PurchaseOrders   PurchaseOrderExtractionContext, extraction contracts,
                             Serialization/ (DTOs + PurchaseOrderExtractionJson)
```

The model consumes the existing `ExtractedDocument`, `ExtractedPage` and `ExtractedWord` (with their origin, OCR
confidence and normalised boxes) and the Phase 2 `DocumentClassification`. None of the PDF/OCR functionality is
duplicated, and the existing `POST /api/documents/extract-text` endpoint and contract are unchanged.

## 2. Canonical purchase-order structure

```
PurchaseOrder
├── Header : PurchaseOrderHeader
│     purchaseOrderNumber (text) · orderDate (date) · revisionNumber (text) · documentType (enum)
│     currency (CurrencyCode) · supplier, buyer, buyerContact (Party) · billTo/shipTo/deliveryAddress (PostalAddress)
│     paymentTerms, deliveryTerms (text) · requested/expectedDeliveryDate (date)
│     subtotal, discountAmount, taxAmount, freightAmount, otherCharges, grandTotal (Money) · remarks (text)
└── LineItems : PurchaseOrderLineItem[]
      lineNumber, itemCode, supplierItemCode, description, unitOfMeasure (text) · quantity (decimal)
      unitPrice, discountAmount, taxAmount, lineAmount (Money) · discountPercent, taxRatePercent (decimal)
      deliveryDate (date) · references (name/value pairs)
```

Design rules:
* **Business meaning, not layout.** No labels, coordinates, customer names or templates appear in the model.
  Customer-specific interpretation belongs to *future* extraction profiles.
* **Everything is optional.** A missing value is `null`, never `""` or `0`. Blank text is rejected; text is trimmed.
* **Typed values.** `DateOnly` for dates, `decimal` for quantities and percentages, `Money` for amounts,
  `CurrencyCode` for currencies. Identifiers such as PO numbers, line numbers and item codes stay text, because
  leading zeros and letters matter.
* **No calculations.** Nothing is derived, rounded, converted or reconciled.
* Immutable `record`s with init-only properties. Validation runs in the init accessors, so `with` expressions
  cannot bypass it.

### Value objects

| Type | Rules |
|---|---|
| `CurrencyCode` | ISO 4217 **format**: three ASCII letters, stored upper case. The list of active codes is deliberately not embedded (it changes; old documents use withdrawn codes). |
| `Money(Amount, Currency?)` | `decimal`, so the **scale is preserved** (`12.5`, `12.50`, `12.500` keep their text form). Negative amounts are allowed. Currency is optional (often stated once for the document). `TryParseInvariant` accepts only the invariant format (`-1234.50`); locale formats such as `1.234,50` belong to future parsing rules. |
| `PostalAddress` | `OriginalText` (as extracted) plus optional `Lines`, `City`, `Region`, `PostalCode`, `Country` (as written) and `CountryCode` (ISO 3166-1 alpha-2 format). There is no assumption of a national address format. At least one component or the original text is required. |
| `Party` | Optional `Name`, `Address`, `TaxRegistrationId`, `Email`, `Phone`, `ExternalId`. E-mail format is not validated in Phase 4. |
| IDs | `DocumentId`, `PurchaseOrderExtractionId`, `CandidateId` (non-empty GUIDs); `ExtractionStrategyId` (letters, digits, `.`, `-`, `_`). |

### Field paths

Every canonical field has a path: `header.<field>`, `supplier.<field>`, `buyer.<field>`, `buyerContact.<field>` or
`lineItems[<index>].<field>`, where the index is zero-based. Examples: `header.purchaseOrderNumber`,
`supplier.taxRegistrationId`, `buyerContact.name`, `lineItems[3].unitPrice`.

`buyer` is the buying **organisation**. `buyerContact` (Phase 5b) is its contact person / purchasing agent, for example
"Buyer: Jane Doe" on an ERP form. It reuses `Party`, but extraction fills only its name, e-mail and phone.

`FieldPath` can only be created for paths in `PurchaseOrderFieldCatalog`: 19 header fields, 6 fields per party
(supplier, buyer, buyerContact) and 13 line-item fields. The catalogue also knows each field's `FieldValueKind`, and it is the single mapping between
paths and the model (`GetValue`, `SetValue`). Unknown or customer-specific paths are rejected.

`FieldValue` is a small tagged union of the value kinds: `Text`, `Date`, `Decimal`, `Money`, `Currency`, `Address`
and `DocumentType`.

## 3. Evidence and provenance

```
FieldCandidate ── value (FieldValue), rawText, strategyId, extractionConfidence?
   └── evidence[] : FieldEvidence (one per page/region)
          pageNumber · sourceText · words[] (WordReference: page + word index)
          extractionMethods (PdfText / OCR) · boundingBox (normalised) · ocrConfidence?
          strategyId? · documentId? · createdAt?
```

* **References, not copies.** `WordReference(page, index)` points into `ExtractedPage.Words` (reading order) of
  the document the evidence was created from. Only the short text of those words is kept; page text and images
  are never copied. `WordReference.Resolve` and `FieldEvidence.ResolveWords` return the original
  `ExtractedWord`s, with their original coordinates, normalised box, origin and OCR confidence.
* `FieldEvidence.FromWords(document, page, indexes, …)` (or `PurchaseOrderExtractionContext.CreateEvidence`) derives:
  * the text: the words joined by spaces;
  * the box: the envelope of the words' normalised boxes, in the same top-left 0..1 space for PDF text and OCR;
  * the methods: the distinct word origins, so a mixed page can list both;
  * the OCR confidence: the **lowest** confidence of the OCR words, or `null` when no OCR word is involved or any
    OCR word has no confidence.
* **Region evidence** (a box without words) is allowed for future region-based strategies.
* A value seen in several places has several evidence records, possibly on different pages. A field seen several
  times can also have several **candidates**, for example a PO number in the header and again in the footer, or an
  original and a revised number.
* **Resolution.** A `FieldResolution` records, per field:
  * the decision for each candidate: `Selected`, `Rejected` (with a reason) or `Undecided`;
  * the outcome: `Resolved`, `Ambiguous`, `NoCandidate` or `AllRejected`;
  * an explanation, and the resolver that made the decisions.

  Invariants: exactly one selection for `Resolved`, at least two undecided candidates for `Ambiguous`, and
  rejection reasons are required.
* `PurchaseOrderAssembler` builds the canonical `PurchaseOrder` from the selected candidates only, then
  normalises it: header amounts without a currency inherit the resolved document currency (see
  [9.7](#97-document-currency-of-header-amounts)). The result verifies that every resolved field's value equals its
  selected candidate's value as normalised by `PurchaseOrderAssembler.Normalized`.

So for any resolved value one can answer:
* what was identified (`value`, `rawText`);
* where it came from (`evidence.pageNumber`, `boundingBox`, `words`);
* which words support it (`ResolveWords`);
* PdfText or OCR (`extractionMethods`);
* what confidence information exists (`ocrConfidence`, `extractionConfidence`);
* why it was chosen (`resolution.explanation`, `decisions`).

## 4. Confidence: three separate concepts

| Concept | Where | Meaning | Missing |
|---|---|---|---|
| OCR confidence | `ExtractedWord.Confidence`, `FieldEvidence.OcrConfidence` (`double?`, 0..1) | Tesseract's certainty about the **characters** | `null` (PDF text, or not reported) |
| Extraction confidence | `FieldCandidate.Confidence` (`ExtractionConfidence?`, 0..1) | A strategy's certainty that the text **is this field**; strategy-specific, not comparable across strategies | `null` ("not provided", which is neither 0 nor 1) |
| Business validation | `ValidationReport` (issues, outcome) | Whether interpreted values satisfy **business rules** | No report (`validation: null`) |

They are different types and properties and are never combined. No universal formula is defined. Validation
reports issues only: it never changes values, OCR confidence or extraction confidence (covered by tests).

## 5. Extraction lifecycle

```
NotStarted ─► InProgress ─► Completed | PartiallyCompleted | RequiresReview | Failed
NotStarted ─► Failed
PartiallyCompleted ─► InProgress (re-run) | RequiresReview
RequiresReview ─► InProgress (re-run) | Completed (Approve, after review)
Completed, Failed: final
```

`PurchaseOrderExtractionResult` is immutable. `Start`, `Finish`, `Fail` and `Approve` enforce the transitions and
return a new result; `Restore` re-creates a stored or deserialised result and validates it. The following invariants
hold in every state:
* Only finished states carry data.
* Failed carries an `ExtractionFailure` and may keep the candidates and warnings collected so far for diagnosis.
* Candidate ids are unique, and each field is resolved at most once.
* Resolutions only decide candidates of their own field.
* Resolved values equal the selected candidates' values, normalised by `PurchaseOrderAssembler.Normalized`. The
  only normalisation is currency inheritance: when `header.currency` is set, a header amount whose candidate has no
  currency **must** carry exactly that currency. Any other difference, including a currency on an amount when no
  header currency is set, is rejected (also by `Restore` and JSON deserialisation).

Warnings (`ExtractionWarning`: code, message, optional field and page) are non-fatal.

## 6. Validation

* **Structural** (implemented as value-object validation): currency code format, country code format, invariant
  decimal parsing (`Money.TryParseInvariant`), field value kind matching the field (dates are `DateOnly`,
  quantities are `decimal`), non-blank text, confidence ranges and evidence consistency.
* **Business:** `IPurchaseOrderValidator` produces a `ValidationReport` of `ValidationIssue`s (code, category
  `Structural`/`Business`, severity, message, optional field). Missing optional fields are not errors in themselves.
  Outcome: `Passed`, `PassedWithWarnings` or `Failed`. Since Phase 6f one validator is registered: arithmetic
  consistency of line items and the subtotal (section 12). Required-field and process rules (required PO number,
  required supplier data) remain customer-dependent and are not implemented.

## 7. Contracts for future extraction phases

| Contract | Responsibility |
|---|---|
| `PurchaseOrderExtractionContext` | Read-only access to the `ExtractedDocument` (pages, words, normalised boxes, origin, OCR confidence, OCR page outcome) and `DocumentClassification`; `GetWord`, `EnumerateWords`, `CreateEvidence`. Built from the existing `DocumentTextExtractionResult`. |
| `IFieldExtractionStrategy` | `ProposeCandidatesAsync(context)`: proposes candidates with evidence; never selects or validates. |
| `IFieldResolver` | `Resolve(candidates, context)`: one `FieldResolution` per field. |
| `IPurchaseOrderValidator` | `Validate(purchaseOrder, context)`: a `ValidationReport`. |
| `IPurchaseOrderExtractor` | Orchestration: run the strategies, resolve, assemble (`Finish`), validate, and return the result. |

Strategies consume the unified word model and do not need to know whether a document was digital or scanned; the
origin is on every word when it matters.

**How future phases fit in:**
* **Header extraction** adds `IFieldExtractionStrategy` implementations, for example label/value proximity, that
  emit candidates for `header.*`, `supplier.*` and `buyer.*` with `CreateEvidence`.
* **Line-item extraction** reconstructs tables and emits `lineItems[i].*` candidates.
* **Customer profiles** supply labels, formats, regions and preferences to strategies and resolvers, keyed by
  customer. They adapt how values are found, never the canonical model.
* **Human review** works on `RequiresReview` results, re-decides candidates (new resolutions) and approves.
* **Persistence and API:** the JSON contract below is designed to be stored and returned unchanged.

## 8. JSON contract

`PurchaseOrderExtractionJson` (`Application/PurchaseOrders/Serialization`) maps the result to plain DTOs and back.
Reading re-creates the domain objects, so all invariants are re-validated. Conventions:
* camelCase property names, and **every property is always written** (`null` when absent);
* enums as strings (`"RequiresReview"`, `"OCR"`);
* dates as `"yyyy-MM-dd"`, and timestamps as ISO 8601 with offset (the default safe encoder writes `+` as
  `+`, which is valid JSON);
* **decimals (amounts, quantities, percentages) as invariant strings** (`"1375.00"`), so every client, including
  JavaScript, gets the exact value and scale;
* `selectedCandidateId` and `validation.outcome` are derived values, written for convenience and ignored when reading.

Excerpt generated by the serializer for a synthetic result:

```json
{
  "id": "99999999-8888-7777-6666-555555555555",
  "documentId": "11111111-2222-3333-4444-555555555555",
  "status": "PartiallyCompleted",
  "purchaseOrder": {
    "header": {
      "purchaseOrderNumber": "PO-2026-00417",
      "orderDate": null,
      "currency": null,
      "supplier": null,
      "grandTotal": { "amount": "1375.00", "currency": "EUR" },
      "...": "all other header fields, null"
    },
    "lineItems": []
  },
  "candidates": [
    {
      "id": "aaaaaaaa-0000-0000-0000-000000000002",
      "field": "header.grandTotal",
      "value": { "kind": "Money", "text": null, "date": null, "decimal": null,
                 "money": { "amount": "1375.00", "currency": "EUR" },
                 "currency": null, "address": null, "documentType": null },
      "rawText": "1,375.00 EUR",
      "evidence": [
        {
          "pageNumber": 2,
          "sourceText": "1,375.00 EUR",
          "words": [ { "pageNumber": 2, "wordIndex": 2 }, { "pageNumber": 2, "wordIndex": 3 } ],
          "extractionMethods": [ "OCR" ],
          "boundingBox": { "x": 0.35, "y": 0.8, "width": 0.27, "height": 0.02, "isClipped": false },
          "ocrConfidence": 0.88,
          "strategyId": "example.strategy",
          "documentId": "11111111-2222-3333-4444-555555555555",
          "createdAt": "2026-11-24T09:00:00+00:00"
        }
      ],
      "strategyId": "example.strategy",
      "extractionConfidence": null
    }
  ],
  "resolutions": [
    { "field": "header.grandTotal", "outcome": "Resolved",
      "selectedCandidateId": "aaaaaaaa-0000-0000-0000-000000000002",
      "decisions": [ { "candidateId": "aaaaaaaa-0000-0000-0000-000000000002", "status": "Selected", "reason": null } ],
      "explanation": "Single candidate.", "resolvedBy": "example.strategy" }
  ],
  "warnings": [ { "code": "Header.SupplierNotFound", "message": "No supplier candidate was found.", "field": "supplier.name", "pageNumber": null } ],
  "validation": { "outcome": "Passed", "issues": [] },
  "failure": null,
  "startedAt": "2026-11-24T09:00:00+00:00",
  "finishedAt": "2026-11-24T09:00:02+00:00"
}
```

No endpoint returns this contract yet; adding one is a decision for the phase that implements extraction.

## 9. Header extraction (Phase 5)

Deterministic, rules-based extraction of purchase-order **header** data. It uses only the unified extracted
document (PDF text and OCR words with their coordinates), regular expressions and .NET globalisation data: no AI,
no network and no new packages. It lives in `Application/PurchaseOrders/Header` and is registered by
`AddApplication`. It is **not** exposed by an endpoint, and `POST /api/documents/extract-text` is unchanged.

### 9.1 Pipeline

```
PurchaseOrderHeaderExtractor (IPurchaseOrderExtractor)
  NotStarted ─Start─► InProgress
  for each IFieldExtractionStrategy (7 header strategies): ProposeCandidatesAsync(context)
  HeaderFieldResolver (IFieldResolver): one FieldResolution per field
  PurchaseOrderAssembler: selected candidates → PurchaseOrder, header amounts inherit header.currency (9.7)
  Finish ─► RequiresReview  if any field is Ambiguous
            PartiallyCompleted if a key field (PO number, order date) is not resolved
            Completed otherwise
  unexpected exception ─Fail─► Failed ("Extraction.UnexpectedError" + exception type only; candidates so far kept)
  cancellation ─► OperationCanceledException (no result)
```

The purchase order is assembled by the Phase 4 result **only from selected candidates**. The warnings
`Header.FieldAmbiguous` and `Header.KeyFieldMissing` name the affected fields. Since Phase 6f the consistency
validator is registered, so `validation` is a report (section 12); it never changes the status.

### 9.2 Layout and label rules (shared)

* **Lines.** Each page's words are grouped into lines by vertical overlap (at least 50 % of the smaller height) and
  sorted left to right. Coordinates are visible-page points, which are identical for PdfPig and OCR words, so
  every rule works for digital and scanned pages alike.
* **Labels.** A generic, customer-independent English vocabulary (`HeaderLabels`) is matched on normalised tokens
  (lower case, `:` and `.` removed), left to right, **longest phrase first**. So "Delivery Date" is never read as
  "Date", "VAT No" never as "VAT", and "Grand Total" never as "Total".
* **Ignored phrases.** "Invoice Number", "Invoice Date", "Due Date", "Ship Date", "PO Box", "Total Qty", "Total
  Weight", "Terms and Conditions", "Supplier Item" and similar contain label words but are explicitly not labels.
* **Value position** (part of the rule id):
  * **right**: the words after the label on the same line, up to the next label. A value glued to the label also
    counts (`Date:15.03.2026`, `PO#4711`).
  * **below**: if nothing follows on the line, the aligned words on the next line, for boxed layouts.
  * **block**: party and address blocks. Lines under the label aligned with its left edge, or with the value
    next to it, until a vertical gap, another block or field label, or 8 lines. Only the block's own column is
    taken, so side-by-side blocks stay separate.
* All distances are multiples of the line height, so the rules work at any font size.

### 9.3 Strategies and supported fields

| Strategy (`Id`) | Fields | Value rules |
|---|---|---|
| `header.identification` | `header.purchaseOrderNumber`, `header.revisionNumber` | Labels: PO Number/No/Nr/#, Purchase Order (No/Number), Order Number/No/#, Order Reference/Ref, PO#, PO Ref/Reference, Purchase Order Ref/Reference, POR; Revision/Rev/Change Order No/Amendment No. The value must be an identifier: 1–40 characters of letters, digits and `-/._`, containing a digit, and not a date or plain decimal. A revision may also be one or two letters. |
| `header.dates` | `header.orderDate`, `header.requestedDeliveryDate`, `header.expectedDeliveryDate` | ISO (`2026-03-15`, `2026/03/15`), dotted day-first (`15.03.2026`, `15.03.26`), slash/dash numeric, and month names (`15 March 2026`, `15-Mar-2026`, `March 15, 2026`), using up to three words. **Ambiguous** numeric dates (`03/04/2026`) yield one candidate per reading. **Impossible** dates (`31.02.2026`) yield none. Two-digit years mean 2000–2099. |
| `header.terms` | `header.paymentTerms`, `header.deliveryTerms` | The text as printed, up to a wide gap (max. 150 characters). |
| `header.currency` | `header.currency` | A "Currency" label followed by an ISO 4217 code known to .NET region data, or by an unambiguous symbol (€/£/₹/zł). |
| `header.amounts` | `header.subtotal`, `discountAmount`, `taxAmount`, `freightAmount`, `otherCharges`, `grandTotal`; `header.currency` | Same-line value only. Between the label and the amount only currency codes or symbols, percentages (`19%`, `(10%)`) and separators are allowed. A line with further amounts after the first (a table row) is rejected. A header amount printed with an explicit currency also proposes `header.currency`, with the currency word as evidence. The details are listed below the table. |
| `header.parties` | `supplier.*`, `buyer.*` (name, address, email, phone, taxRegistrationId, externalId), `buyerContact.*` (name, email, phone), `header.billToAddress`, `header.shipToAddress`, `header.deliveryAddress` | Block labels (Supplier/Vendor/Seller/Sold By; Buyer; Customer/Purchaser/Ordered By; Purchasing Agent/Buyer Contact/Contact Person/Requested By/Requester/Requisitioner; Bill To/Invoice To; Ship To; Deliver To/Delivery Address) must start their line, start a column (a gap of more than two line heights before them, as in side-by-side "VENDOR … SHIP TO" headings), or end with `:`. A block may start on the label line far to the right of the label and continues in that column. The details are listed below the table. |
| `header.documentType` | `header.documentType` | A printed **title** → `PurchaseOrder`, `ChangeOrder`, `BlanketOrder`, `Cancellation` or `Unsupported` (not a purchase order), rule `header.documentType.title`, with the title words as evidence. The details are listed below the table. |

**Specific subtotal labels (Phase 5b):** labels are matched longest phrase first, so `Line(s) Subtotal`/`Lines Subtotal`
→ `subtotal`, `Tax Subtotal`/`Tax Sub Total`/`VAT Subtotal` → `taxAmount`, and `Misc. Charge Subtotal`/`Misc. Charges`/
`Miscellaneous Charges` → `otherCharges`. A specific label is never also read as the generic `Subtotal`. Two
different values under subtotal labels remain ambiguous.

**Amount parsing:**
* Grouping by `,` `.` `'` or no-break space, with `,` or `.` as the decimal separator.
* A leading or trailing minus, or accounting parentheses, makes the amount negative.
* Values are exact decimals with their scale (`1375.5000`).
* `1,375` and `1.375` are **ambiguous** (thousands or decimals) and produce two candidates.
* The currency comes only from an adjacent ISO code or an unambiguous symbol (€ → EUR, £ → GBP, ₹ → INR,
  US$ → USD, zł → PLN). Symbols match in any letter case (`zł`, `ZŁ`), standalone or attached to the amount
  (`512,40zł`), and surrounding punctuation is ignored (`zł.`, `(PLN)`). A plain `$` or `¥` leaves the currency empty.
* The document currency is never inferred from a country or address (a Polish address does not mean PLN).
  Different currencies on the label and the amounts make `header.currency` ambiguous.
* The candidate keeps exactly the printed currency (or none). In the canonical model, header amounts without one
  inherit the resolved `header.currency` (see 9.7).

**Document type (Track A – document classification):**
* A title is a standalone line segment: exactly the title words, without `:` or `#`, separated from any other words
  on the line by more than 2 line heights, or alone on its line. Both a heading ("PURCHASE ORDER") and the Epicor
  layout ("PO Number: 200417 ⟶ Purchase Order ⟶ Page: 1 of 1") qualify.
* Vocabulary (generic English, in `HeaderDocumentTypeStrategy`):
  * `PurchaseOrder`: "Purchase Order".
  * `ChangeOrder`: "Change Order", "Purchase Order Change/Amendment/Revision", "Amended/Revised/Change Purchase
    Order", "Order Change", "PO Change", "PO Amendment".
  * `BlanketOrder`: "Blanket Order", "Blanket Purchase Order", "Blanket PO", "Framework Order".
  * `Cancellation`: "Purchase Order Cancellation", "Order Cancellation", "PO Cancellation", "Cancellation of
    (Purchase) Order", "Cancelled/Canceled Purchase Order", "Cancellation Notice".
  * `Unsupported` (not a purchase order): invoices (incl. tax, commercial, pro-forma), credit/debit notes, delivery,
    dispatch and goods-received notes, packing slips/lists, bills of lading, quotations and RFQs, order
    confirmations/acknowledgements (incl. "Purchase Order Acknowledgement"), remittance advice, statement of account.
    These titles must also be the **only** segment on their line, so a column heading ("Quote", "Invoice") in a
    table header row is never a title.
* **Refinement:** a specific title (change, blanket, cancellation) replaces the generic "Purchase Order" title on the
  same document. An Epicor change order (the "Purchase Order" title line plus a "Change Order" heading) is therefore
  `ChangeOrder`.
* **Ambiguity is preserved:** different specific or unsupported titles (for example "Purchase Order" and "INVOICE",
  or "Change Order" and "Cancellation Notice") make the field `Ambiguous`: the type stays `Unknown`, warning
  `Header.FieldAmbiguous`, status `RequiresReview`.
* **Unsupported documents:** type `Unsupported`, warning `DocumentType.Unsupported`, status `RequiresReview`. All
  extracted values are kept for the reviewer.
* **No title:** type `Unknown`, resolution `NoCandidate` (possibly a purchase order in an unrecognised format); the
  status is unchanged.
* **Not evidence:** the endpoint that was called; a "PO Number" label alone (invoices and delivery notes print the
  buyer's PO number too); a title phrase used as a label (`Purchase Order No: 4711`, `Change Order No: 3`) or followed
  by a value in the same segment; any phrase in running text; single keywords such as "Cancelled", "Cancellation" or
  "Revised" (terms-and-conditions headings, line statuses).

**Party blocks:**
* In a party block the first line is the name and the following lines the address.
* Block layout: the lines of a block are at most 1.9 line heights apart and align with the label (±1.5 line heights)
  or with the block's first line. When the value does not start on the label line, its **first** line may be up to
  3.5 line heights below the label and indented up to 4 line heights to its right (boxed ERP forms such as
  "Vendor:" / "Ship To:" boxes). Only the block's column is read, so side-by-side blocks stay separate. A block ends
  at a larger gap, at another block or field label, or after 8 lines.
* "Buyer" (Phase 5b) is classified per block by `BuyerClassification`, after phone, e-mail and tax-id lines are set
  aside: two or more name/address lines → `buyer` (organisation); one line ending in a legal form from the central
  `LegalForms` list (GmbH, Ltd, Inc, Sp. z o.o., S.A., B.V., …) → `buyer`; one line otherwise → `buyerContact`
  (purchasing agent). "Purchasing Agent", "Buyer Contact", "Contact Person", "Requested By", "Requester" and "Requisitioner" are always `buyerContact`. "Customer",
  "Purchaser" and "Ordered By" keep their organisation meaning. A contact never receives an address or tax id.
* `Tel`/`Phone`, e-mail, and `VAT No`/`Tax ID`/`TIN` lines fill the contact fields.
* Form-template placeholders, such as a whole line or value `[Company Name]`, `[City, ST ZIP]` or `[Phone]` (square
  brackets around text that contains a letter), are never values. Placeholder lines are skipped in party and address
  blocks, and header candidates whose text is a placeholder are discarded. Bracketed numbers such as `[12345]` stay
  values.
* The country is detected on the last address line, either the whole line or the text after the last comma, from
  .NET region names, alpha-3 codes and the aliases USA/UK. Two-letter codes are not used, because they clash with
  state codes.
* Supplier, Vendor, Customer and Account numbers anywhere on the page fill `externalId`.
* Bill-to, ship-to and delivery blocks become complete addresses, including their first line.

**Letterhead as buyer (generic rule, `header.parties.letterhead.generic`):** a purchase order is issued by the buyer.
Without a layout profile, the unlabelled letterhead on page 1 is proposed as `buyer.name` and `buyer.address` only when
all of these hold: the page carries the title "Purchase Order"; it has a Supplier/Vendor block (so the letterhead is not
the supplier); and it has no labelled Buyer/Customer block. The letterhead is the left half of the page above the first
party block, without the title words. The first line is the name and the following lines are the address, up to the
first line that starts with a label or contains a "Word:" token ("Phone:", "Fax:", "Website:"). An unfilled template
(`[Company Name]`) proposes nothing. These candidates carry an extraction confidence of 0.6: they are an inference from
the layout, not a label, and the reviewer confirms them like every other value. A layout profile
(`BuyerLetterheadAnchor`, below) takes precedence.

**Not supported by design:**
* A supplier is never inferred from an unlabelled letterhead.
* A buyer is never inferred from a bill-to block, a ship-to block or the supplier.
* City, postal code and region are not split out of address lines, because formats vary by country. They stay in
  `lines` and `originalText`.

### 9.4 Candidate resolution (`HeaderFieldResolver`)

* **One distinct value** (possibly found several times, on several pages, or from PDF text and OCR): `Resolved`.
  The preferred occurrence is selected: right-of-label before below and block, then the earliest page, then the
  highest position. Every other occurrence is `Rejected` with the reason "Duplicate occurrence of the selected value
  (page N)".
* **Different values**, including the two readings of an ambiguous date or amount: `Ambiguous`, with every candidate
  `Undecided`. The result is `RequiresReview` and the field stays empty in the purchase order. Conflicts are never
  decided silently.
* **No candidate** for a Phase 5 field: `NoCandidate`. Fields of other phases (line items) are not listed.
* There is no combined score, and OCR confidence is **not** used for selection. Extraction confidence is left `null`
  because the rules do not produce a meaningful probability (the Phase 8 scoring system is not implemented).
* **Low OCR confidence (Track B):** after resolution, a resolved value whose OCR evidence (lowest word confidence) is
  below `PurchaseOrderExtraction:LowConfidenceThreshold` (default 0.70, 0 disables) keeps its value exactly as read,
  gets warning `Field.LowConfidence` (field, page, confidence) and raises the status to `RequiresReview`. PDF-text values
  and OCR words without a reported confidence are never low-confidence. Selection is unchanged.
* **Field states (Track B):** the JSON result carries `fieldStates`, one entry per resolution:
  `{ field, state, ocrConfidence }` with `state` = `Extracted` (resolved, reliable evidence), `LowConfidence`,
  `Ambiguous`, `Missing` (no candidate; nothing is inferred) or `Rejected` (all candidates rejected). It is derived from
  resolutions, candidates and warnings, informational, and ignored when reading (like `validation.outcome`).
* **Document date order (Track C):** a numeric slash/dash date that fits both orders (`4/6/2026`) is decided by
  another date of the same notation on the same document that fits only one order (`5/23/2026` → month first). The
  other reading is `Rejected` with the proof as its reason and the explanation names it. Proofs of both orders, or none,
  leave the field `Ambiguous`. Dotted dates are always day first.

**Layout profiles (Track C):** `PurchaseOrderExtraction:LayoutProfiles` (API `appsettings.json`) holds extraction
rules per document **layout**, never per customer or supplier. A profile applies when the document text contains all
of its `Markers`; generic extraction always runs and the profile only adds candidates, which go through the normal
resolver (a conflicting labelled value makes the field ambiguous). Shipped profile `Epicor POForm 001` (markers
`POForm:001:00`, `Vendor:`, `Ship To:`):
* `BuyerLetterheadAnchor: "PO Number"`: the unlabelled letterhead on page 1, above the first "PO Number" line, is the
  **buyer** organisation (rule `header.parties.letterhead`). Lines are grouped by exact baseline (ERP letterheads print
  wrapped overflow text partly over the next line); the left column (`LetterheadMaxX`, default 0.5) gives the name and
  address. The first line is the name; the second continues it only when together they end in a legal form
  (`Example Works Sp.` / `z o.o.`). A last country line becomes the country. `buyer.phone` is the value after a
  "Phone"/"Tel" label in the letterhead, including digits wrapped onto the next baseline.
* Not read: currency from a bare `$` (stays empty), the unlabelled number at the left margin of the vendor box.

**Number and currency conventions (Track D):**
* **Document decimal separator:** an amount or quantity that fits both readings (`1,375` → 1375 or 1.375) is decided by
  the document's other numbers that prove the decimal separator on their own: both separators (`1.234,56` → `,`), a
  repeated separator (`1,234,567` → `.`) or one not followed by exactly three digits (`12,50`, `4.5000`). The other
  reading is `Rejected` with the proof as its reason. Proofs of both separators, or none, leave the value `Ambiguous`.
  Header and line-item values use the same rule (one resolver).
* **Configured conventions:** a layout profile may set `DateOrder` (`DayFirst`/`MonthFirst`) and `DecimalSeparator`
  (`.`/`,`). They apply only where the document proves nothing; a document proof that contradicts the profile leaves
  the value ambiguous. Invalid values fail at startup. The shipped Epicor profile sets neither (the layout is used with
  both conventions); issuer-specific settings belong in deployment configuration, not in the repository.
* **Currency:** ISO 4217 codes glued to the number (`1.234,56EUR`, `USD1,234.56`; upper case only) give the amount and
  its currency. Further unambiguous symbols: `CA$`/`C$` CAD, `AU$`/`A$` AUD, `NZ$`, `HK$`, `S$` SGD, `R$` BRL, `Kč` CZK,
  `₺` TRY, `₪` ILS, `₽` RUB, `₴` UAH. `$`, `¥` and `kr` name several currencies and stay unmapped.

**Business scenarios (Track F):**
* **Release schedule:** every release row of a line becomes `lineItems[i].releases[j]` in document order (across
  release blocks and page breaks): `releaseNumber`, `dueDate`, `quantity`, `unitOfMeasure` (a hyphen-wrapped unit is
  joined, `EA-` + `sqm`) and `status` (the line printed for it, for example `Closed` = already fulfilled). Each is a
  normal candidate with evidence (rule `lineItems.table.release`), so an ambiguous due date gets one candidate per
  reading, the document date order (Track C) decides it where proven, and otherwise it is `Ambiguous` (review). Nothing
  is derived: an undated release has no due date. Field paths: `lineItems[0].releases[1].dueDate`.
* **Release quantities:** `Consistency.ReleaseQuantityMismatch` (Warning → `RequiresReview`) when the release
  quantities, closed releases included, do not add up to the line quantity; `Consistency.NotChecked` when a quantity is
  unresolved or a release uses a different unit.
* **Header:** `revisionDate` from "Revised", "Revision Date", "Change Date", "Amendment Date" (a change order's
  revision date; "Revision Date" outranks the revision-number label "Revision"); `shippingMethod` from "Ship Via",
  "Shipped Via", "Shipping Method", "Ship Method", "Delivery Method", "Carrier".
* **Terms values** (payment terms, delivery terms, shipping method): a value glued to its label (`Via:Ground Express`)
  continues with the rest of its segment up to a wide gap or the next label; a value overflowing onto a tightly spaced
  extra line (at most one line height below, entirely within the value's column, no label) is appended.
* **Not extracted:** "Prepaid Freight" (freight payment terms), "Resale No", the release "Tax" flag and the unit
  description ("Each") have no canonical field. A value word that is itself a label word (`Road freight`: "Freight")
  ends the value.

**Wrapped descriptions (Track C):** a description line ending in a word broken at a hyphen is joined without the
line-break space (`FLEX-` / `GRIP` → `FLEX-GRIP`); the raw text keeps the printed lines.

### 9.5 Evidence and provenance

Every candidate has exactly one evidence record, created by `PurchaseOrderExtractionContext.CreateEvidence`, which
calls `FieldEvidence.FromWords` with the indices of the **actual words** that produced the value. The record holds:
* the page and the words' text;
* the word indices;
* the envelope box in normalised coordinates;
* the extraction methods (PdfText and/or OCR);
* the OCR confidence: the lowest of the words, or `null` if unknown;
* the rule id (for example `header.amounts.right`), the document id and the timestamp.

A label word is referenced only when the value is glued to it (`PO#4711`). The candidate's `rawText` keeps the
interpreted text, for example `1,390.00 EUR` or `03/04/2026`. All of this is covered by tests that resolve every
evidence reference back to its words.

### 9.6 Limitations and deferred work

* **Language:** English labels only. Other languages, customer-specific labels and layouts and preferred
  positions are **extraction profiles (Phase 7)**.
* **Layout:** the rules cover same-line, below-label and block layouts. Values far from their labels, rotated text
  and labels split across lines are not found. Free-standing values without labels (a bare number in a corner) are
  never taken.
* **Ambiguity:** ambiguous dates and amounts always need review. There is no locale inference from the document.
* **Diagnostics:** a malformed value (for example an impossible date) gives no candidate. The field then reports
  `NoCandidate`, and for key fields a `Header.KeyFieldMissing` warning. The strategy contract has no per-value
  diagnostics channel.
* **Line items:** line items and table totals are out of scope (Phase 6). Totals printed as part of a table row are
  intentionally rejected.
* **Not implemented:** business validation (for example totals reconciliation), confidence scoring (Phase 8),
  persistence and an API endpoint.

### 9.7 Document currency of header amounts

Many purchase orders print the currency once (a "Currency" label or a symbol next to the total) and leave the other
amounts bare. `PurchaseOrderAssembler.InheritHeaderCurrency` normalises the canonical model:

| Situation | `header.currency` | Header amount without a printed currency | Header amount with a printed currency |
|---|---|---|---|
| Currency resolved (label and/or printed on amounts, all the same) | e.g. `PLN` | inherits `PLN` | keeps its own |
| No currency evidence | `null` | stays `null` | keeps its own |
| Conflicting currencies (`Ambiguous`, requires review) | `null` | stays `null` | keeps its own |

* **Fields:** `subtotal`, `discountAmount`, `taxAmount`, `freightAmount`, `otherCharges`, `grandTotal`
  (`PurchaseOrderAssembler.CurrencyInheritingFields`). **Line-item amounts never inherit.**
* **Evidence is unchanged.** Candidates, `rawText` and evidence keep what was printed. An inherited currency shows
  as a currency in `purchaseOrder.header.<amount>` while the selected candidate's `value.money.currency` is `null`. Its
  evidence is the `header.currency` candidate.
* No currency is invented. Inheritance needs a resolved `header.currency`, which itself needs printed evidence; it is
  never derived from a country or address.
* A printed amount currency is never overwritten. In practice, a printed currency different from the label already
  makes `header.currency` ambiguous, so nothing is inherited.
* The domain invariant accepts exactly this normalisation, so assembled, restored and deserialised results are
  validated in the same way (section 5).

On the Epicor sample (`Total: 473,55 zł` in the sanitized replica), `subtotal`, `taxAmount` and `otherCharges` therefore carry `PLN` in the
model, and `documentType` is `PurchaseOrder` from the printed title.

## 10. Line-item table structure (Phase 6b)

`Application/PurchaseOrders/LineItems/LineItemTableDetector` turns the layout lines of all pages (the same
`HeaderLayout` lines as header extraction, so PDF text and OCR are handled identically) into an internal
`LineItemTable`. The structure itself interprets **no value**; field extraction on top of it is described in
section 11 (Phase 6c).

### 10.1 Header and columns

* **Vocabulary** (`LineItemColumnLabels`, English, central): line number (Line, Pos), item (Part Number, Item,
  Material, Product Code …), supplier item (Supplier Part, Vendor Part), revision (Rev), description, quantity (Qty,
  Order Qty …), unit (UOM, Unit), unit price (Unit Price, Price …), discount (%/amount), tax (rate/amount), line amount
  (Ext Price, Amount, Line Total, Total …), delivery date (Due Date …). A separate release vocabulary covers
  "Rel | Due Date | Quantity | Tax".
* **Matching:** normalised tokens, longest phrase first, never across a wide gap (so "Item" and "Description" in
  separate columns are two headers). Words joined by "/" form one combined column: Epicor's
  "Part Number/Rev/Description" is one column with the kinds ItemCode, Revision and Description.
* **Acceptance:** no digits, at most one unknown token, at least three columns, at least one identifying column
  (line number, item, description) and one quantity or amount column. A release header alone, the header-block labels
  ("Vendor: Ship To:") and data rows are therefore never headers.
* **Short header with unlabelled amounts:** a header of exactly two columns, a quantity and an identifying column
  ("QTY | ITEM DESCRIPTION"), is accepted only when the rows below (up to the first wide vertical gap) end in two
  right-aligned numbers right of the header, *a* and *b*, with quantity × *a* = *b* to the cent in **every** such row.
  *a* becomes the unit price column and *b* the line amount column. A single contradicting row, or no such row,
  leaves the header unaccepted (`LineItems.NoTable`); nothing is guessed. Charge rows such as "Delivery" are normal
  line items.
* **Wrapped headers:** two closely stacked lines ("Order"/"Qty", "Unit"/"Price") are read as stacks and used when they
  give more columns than the first line alone.
* **Boundaries:** each column spans its header words; boundaries are the midpoints between neighbours (open at both
  ends). Each header occurrence defines its own positions; nothing is hard-coded.
* **Cells:** a line's words are split at wide gaps (2 line heights) and between two numbers under different headers.
  A segment starting with a number that lies under a header goes to the header it overlaps most (right-aligned
  amounts); every other segment goes to the column containing its left edge, so a long description stays one cell.
  A text segment that lies under no header at all goes to the nearest header instead: forms with centred headers
  print left-aligned values that start left of the midpoint ("ITEM #   DESCRIPTION" over "[code]   Product name").

### 10.2 Rows and boundaries

Lines below a header are classified in this order:

| Order | Rule | Line kind |
|---|---|---|
| 1 | A header line (same column signature as the previous header → repeated) | `Header` / `RepeatedHeader` |
| 2 | Not a row start, and a Subtotal/Tax/Freight/Charges/Total label with a colon or a following number, not inside an identifying column | `Totals`: the table ends |
| 3 | Vertical gap above 8 header line heights | table ends on this page (for example before a footer) |
| 4 | Release vocabulary inside a row | `ReleaseHeader`; following lines `ReleaseRow` (starts with a release number) or `ReleaseContinuation` (wrapped unit "sqm", status "Closed"); see release statuses below |
| 5 | Leftmost cell is one line-number token in the line-number column (without such a column: an item cell and a number in a quantity/amount column) | `RowStart` |
| 6 | Only dashes, or "- … -" | `Separator` (then lines are `Note`s until a release header or row) |
| 7 | Anything else | `Continuation` of the open row, or `Unassigned` before the first row |

* **Rows** have a document-order index, the governing header, body lines (anchor and continuations), notes and
  release blocks, and keep the page of every line. A numbered "Freight" row is a row, not a total.
* **Pages:** the table resumes on a later page only at a header (letterheads above it are outside). A row left open by
  a page end or gap continues when the first lines after that header are not a new row (a description wrapped across
  the break); the row then spans two pages. After a totals line no row continues.
* `TableSegment` records, per page, the header it started at and why it ended (`Totals`, `Gap`, `PageEnd`).
* **OCR and multi-page hardening (Phase 6e):**
  * Words made only of table-rule glyphs (`|`, `¦`, `│`, `[`, `]`), as OCR reads the grid of a scanned table, are
    ignored for header matching and cells; a line made only of them is skipped. They remain page words.
  * A release schedule cut by a page break continues after the next page's repeated header: release rows printed
    there without a new release header join the same release block.
  * A page that does **not** repeat the header continues the table (with the previous header's columns) only at a
    strong row start: a line-number token and a number under a quantity/amount header. Letterhead and address lines
    never qualify; the segment is marked `WithoutHeader`. This only happens on a new page, and never after totals.
  * OCR often drops a lone "1". A line without a line-number cell still starts a row when it prints numbers under at
    least two different quantity/amount headers; a release line without a release number is still a release when it
    prints a number under the release-quantity header. The missing number stays absent; nothing is invented.
* **Release statuses:** a release line whose words lie only in the release-number column ("Closed") is attached to
  the release row **directly** below it in the same block. Followed by another line, or by nothing, it stays an
  unattached note of the block (`ReleaseBlock.Notes`); it is never discarded. Other release continuations (a wrapped
  unit) belong to the release row above them.

### 10.3 Limitations (Phase 6b)

* English vocabulary only; customer-specific headers are Phase 7 profiles.
* "Item" (also "Item No", "Item Number") is the item code when the header has an explicit line-number column and no
  explicit item column, the line number when it has an explicit item column ("Material", "Part …") and no line-number
  column. Otherwise the values decide: a value with anything but digits and dots (letters, brackets, dashes) makes it
  the item code; two or more whole numbers in a strict 1, 2, 3 … or 10, 20, 30 … sequence make it the line number.
  Anything else (a single number, numbers out of sequence, "1.1"-style numbers) stays ambiguous: no field is taken
  from it and `LineItems.AmbiguousColumn` is reported.
* Lines are grouped by vertical overlap, so a slightly raised wrapped unit ("sqm" in 380216) joins the description
  line; it stays in the quantity column's cell.
* Without a line-number column, rows inside a release sub-table cannot start (release lines would look like rows).
* A table starts only below a recognised header. A continuation page without a header starts at its first strong row:
  lines above it (for example the end of a description wrapped across that break) are not attached.
* **Fixtures:** 380215, 380216 and POForm1 are sanitized replicas (`tools/FixtureSanitizer`); the unredacted originals
  are tested only locally with `POPROCESSOR_LOCAL_FIXTURES`. POForm1 is a change order (see the document-type
  limitation in 9.3); it is used here only for its table layout. `SyntheticEpicor_DiscountTax.pdf` and
  `SyntheticEpicor_MultiPage.pdf` are generated by `tests/Shared/SyntheticEpicorForms.cs` (invented values; a test checks
  the committed bytes, `POPROCESSOR_REGENERATE_FIXTURES=1` rewrites them). Scanned versions for the real-OCR tests are
  rendered at test time.

## 11. Line-item fields (Phase 6c–6d)

`LineItemTableExtractor` (`ILineItemExtractor`, registered by `AddApplication`) reads the rows of the Phase 6b table
and proposes candidates through the same resolver, assembler, evidence and JSON as the header. The extractor
(`PurchaseOrderHeaderExtractor`) adds its candidates to the strategies' candidates, its rows to the result and its
warnings to the warnings.

| Field | Source | Example (sanitized 380215) |
|---|---|---|
| `lineNumber` | line-number cell of the row's anchor line | `1` |
| `itemCode` | item column; in a combined "Part Number/Rev/Description" column the first word of the anchor line; in a table **without** an item-code column, a part code at the start of the description followed by a separate dash ("EX100A - Steel bracket": 4–30 capital letters, digits and `- _ . /`, at least one letter and one digit; rule `lineItems.table.descriptionCode`), which is then removed from the description | `Hubco` |
| `itemRevision` | revision column, or "PART / REV" in the combined column | (none printed) |
| `description` | description cells of the anchor (separate column) and of every continuation line, joined with spaces; `rawText` keeps the printed lines (`\n`) | two printed lines → one value |
| `quantity` | quantity cell: glued `3,00EA`, `12.00 EA` or a number alone | `3.00` (raw `3,00EA`) |
| `unitOfMeasure` | the unit glued to or after the quantity, or a separate UOM column; a unit ending in `-` continues with the letters-only word the layout places directly below it (overlapping, within 1.5 line heights): value `EA-sqm`, `rawText` `12,00EA-` + line break + `sqm`, evidence on both words | `EA`; `EA-sqm` (380216) |
| `unitPrice` | unit price cell; `price/n` gives the price | `14.25000` (raw `14,25000/1`) |
| `pricingQuantity` | the `n` of `price/n`; null when no `/n` is printed (never assumed to be 1) | `1` |
| `lineAmount` | line amount cell | `42.75` (raw `42,75`) |
| `supplierItemCode` | a Supplier/Vendor Part column, or a continuation line "Supplier Part: X" (then not part of the description) | (none printed) |
| `discountPercent` / `discountAmount` (6d) | a "Disc %"/"Discount %" column gives the percentage; a "Discount"/"Disc" column gives the amount, or the percentage when the cell prints "%" | (none printed) |
| `taxRatePercent` / `taxAmount` (6d) | a "Tax %"/"VAT %"/"Tax Rate" column gives the rate; a "Tax"/"VAT"/"Tax Amount" column gives the amount, or the rate when the cell prints "%"; a cell without a number ("Yes") gives nothing | (none printed) |
| `deliveryDate` (6d/6e) | a delivery-date column of the line; from the release schedule when **exactly one** release is dated (an ambiguous date gives one candidate per reading), or when several releases are dated and **every** date is unambiguous and identical (that date, evidence on every release date, `rawText` all printed dates). Different dates, or any ambiguous date among several, give no date and `LineItems.MultipleReleaseDates` | POForm1: `11/4/2026`, ambiguous, unresolved |

* **Evidence:** every candidate references the words of its cell (one evidence record per page; a description wrapped
  across a page break has two). Rule ids: `lineItems.table.cell`, `lineItems.table.continuation` (multi-line
  description, supplier part line) and `lineItems.table.wrap` (hyphen-wrapped unit). `rawText` is the printed text.
* **Ambiguity:** numbers and dates use the header parsers, so `1,500` or `11/4/2026` gives one candidate per reading,
  the field is `Ambiguous`, stays empty and the result `RequiresReview` (existing rule) with the warning
  `LineItems.FieldAmbiguous` (header fields keep `Header.FieldAmbiguous`).
* **Currency:** only a currency printed on the line: in the cell (ISO code or unambiguous symbol), otherwise in the
  line's own "Currency"/"Curr" column (6d). Line items never inherit the header currency (9.7 applies to header
  amounts only), and a line currency never becomes the document currency.
* **Not line items:** release rows and statuses, notes, separators and totals lines. Release quantities are never
  ordered quantities; the line `deliveryDate` uses release dates only by the rule above. Since Track F the releases
  themselves are canonical (`lineItems[i].releases[j]`, see "Business scenarios (Track F)").
* **Missing values** stay null; nothing is derived or calculated (no discount from a percentage, no tax from a rate).
* **Rows (`lineItemRows`):** one entry per detected row, separate from candidates: `index` (identity, equal to the
  line item's index), and per page the words of all the row's lines (body, notes, release sub-table) with their
  envelope. A row is listed even when none of its fields resolves; the purchase order then has an empty line item at
  that index. The result validates that rows are numbered 0, 1, 2 … and that each has its line item.
* **Warnings:** `LineItems.NoTable` when no line-item table is found (the status is not changed),
  `LineItems.AmbiguousColumn` when an "Item" column stays ambiguous, `LineItems.FieldAmbiguous` for an ambiguous line
  field, and `LineItems.MultipleReleaseDates` when a line has several dated releases (no date is chosen).
  Phase 6f adds `LineItems.LineNumberMissing` (field `lineItems[i].lineNumber`: the row was recognised from its
  quantity/amount cells but no line number was read; the row and its other fields are kept, the line number stays
  empty) and `LineItems.UnattachedContinuation` (page only: text directly above the first row of a page without a
  repeated header, quoted in the message; kept as `UnattachedContinuation` lines of the table, never attached to a
  row; attaching it is a possible future enhancement).

### 11.1 Limitations (Phase 6c–6d)

* The Epicor revision format is not known from the samples (none prints one); only "PART / REV" in the combined column
  and a separate revision column are read.
* A hyphen at the end of a description line is kept as printed ("…HEAT- RESISTANT…" in the raw layout); descriptions are
  joined with a space, not de-hyphenated.
* The unit description printed under the quantity ("Each", "Single Unit") has no canonical field and is not extracted.
* ~~The release schedule itself is not a canonical structure~~: canonical since Track F (below).
* Discount, tax and line-currency columns are covered by the synthetic Epicor-style fixture and synthetic tests; the
  sanitized real Epicor fixtures print none.
* OCR misreads are not corrected: a value read differently (for example `12.50/1` as `12.50/11`) is extracted as read,
  with its OCR confidence in the evidence. Date formats are not configurable (deferred to Phase 7).
* Consistency checks (quantity × price = amount, totals) are Phase 6f.

## 12. Consistency validation (Phase 6f)

`LineItemConsistencyValidator` (`IPurchaseOrderValidator`, registered by `AddApplication`) checks the **resolved**
purchase order after assembly. It only reports: it never changes values, candidates, raw text or evidence, never
creates candidates and never corrects an OCR misread. Issues are in the result's `validation` report (category
`Business`), separate from the extraction `warnings`.

**Status (Phase 6f closure):** any `Warning`- or `Error`-level issue (`LineAmountMismatch`, `DiscountMismatch`,
`TaxMismatch`, `SubtotalMismatch`, `CurrencyMismatch`) raises `Completed` or `PartiallyCompleted` to `RequiresReview`.
`RequiresReview` stays, `Failed` is never overwritten (a failed extraction is not validated), and `Information` notes
such as `Consistency.NotChecked` never change the status. The missing-key-field warnings of a `PartiallyCompleted`
result are kept.

| Check | Formula | Runs when |
|---|---|---|
| Line amount | gross = quantity × unit price / pricing quantity; expected = gross − discount amount (a line amount equal to the gross, printed before the discount, is also consistent) | quantity, unit price, pricing quantity (printed, > 0) and line amount resolved; no discount percentage without its amount |
| Discount | expected discount = gross × discount % / 100 | percentage and amount both printed, gross established |
| Tax | expected tax = line amount × tax rate / 100 (gross × rate also accepted when a discount is printed) | rate, tax amount and line amount resolved |
| Subtotal | Σ line amounts = header subtotal (or Σ − a printed header discount) | header subtotal and every line amount resolved |

* **Currency:** the compared amounts must be comparable:
  * all carry the **same printed** currency, or
  * **none** prints one: they are compared as one unnamed **document-local** currency (Epicor lines print no
    currency). No currency code is assigned, inferred or written to the model.

  Two different printed currencies give `Consistency.CurrencyMismatch` and no comparison. Printed and unlabelled
  amounts mixed (for example a header subtotal carrying the document currency and unlabelled line amounts) give a
  `Consistency.NotChecked` note, because their compatibility is not established. The header currency is never
  inherited by line items for validation.
* **Pricing quantity:** never assumed. Without a printed `/n` the line-amount check does not run.
* **Tolerance:** half a unit of the last printed decimal of the compared value (0.005 for `21.38`), so any rounding of
  the exact result is accepted.
* **Incomplete data:** missing or ambiguous inputs (an ambiguous field is empty in the model) give an `Information`
  note `Consistency.NotChecked` with the reason, never an arithmetic warning.

| Code | Severity | Field |
|---|---|---|
| `Consistency.LineAmountMismatch` | Warning | `lineItems[i].lineAmount` |
| `Consistency.DiscountMismatch` | Warning | `lineItems[i].discountAmount` |
| `Consistency.TaxMismatch` | Warning | `lineItems[i].taxAmount` |
| `Consistency.SubtotalMismatch` | Warning | `header.subtotal` |
| `Consistency.CurrencyMismatch` | Warning | the checked field |
| `Consistency.NotChecked` | Information | the field that could not be checked |

Messages name the line and give the expected value, the formula inputs and the extracted value, for example
`Line 1: expected line amount -1.14 (10.00 × 12.50 / 11 − 12.50), but the extracted line amount is 112.50.` for an
OCR misread of `12.50/1` as `12.50/11`; the extracted pricing quantity 11 is kept unchanged.

On the sanitized Epicor fixtures the line amounts print no currency, so every check is noted as not checked
(`validation.outcome` = `Passed`). The synthetic discount/tax form prints EUR on its lines and passes every check.

**Limitations:** no grand-total check (freight, other charges and tax are printed separately, and a missing one is not
known to be zero); document-level discounts are only considered for the subtotal; checks on lines without a printed
currency do not run.