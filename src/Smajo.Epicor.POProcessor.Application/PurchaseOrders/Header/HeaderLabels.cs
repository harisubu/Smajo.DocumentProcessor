namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>Kinds of header labels recognised on a page.</summary>
internal enum HeaderLabel
{
    PurchaseOrderNumber,
    RevisionNumber,
    OrderDate,
    RequestedDeliveryDate,
    ExpectedDeliveryDate,

    /// <summary>Track F: the date of a change or revision ("Revised:", "Revision Date").</summary>
    RevisionDate,

    /// <summary>Track F: the shipping method or carrier ("Ship Via", "Shipping Method").</summary>
    ShippingMethod,
    PaymentTerms,
    DeliveryTerms,
    Currency,
    Subtotal,
    DiscountAmount,
    TaxAmount,
    FreightAmount,
    OtherCharges,
    GrandTotal,
    Supplier,

    /// <summary>A buying-organisation label ("Customer", "Purchaser", "Ordered By").</summary>
    Buyer,

    /// <summary>
    /// "Buyer": the buying organisation or, on ERP forms, the purchasing agent. Decided per occurrence by
    /// <see cref="BuyerClassification"/> (layout and legal form).
    /// </summary>
    BuyerOrContact,

    /// <summary>An explicit purchasing-agent label ("Purchasing Agent", "Buyer Contact", "Contact Person").</summary>
    BuyerContact,

    BillTo,
    ShipTo,
    DeliverTo,
    Email,
    Phone,
    TaxRegistration,
    SupplierNumber,
    BuyerNumber,

    /// <summary>A known phrase that must not be mistaken for a field label (for example "Invoice Number").</summary>
    Ignored,
}

/// <summary>A label found on a line: words [Start, End) of <see cref="LayoutLine.Words"/>.</summary>
/// <param name="Label">The label kind.</param>
/// <param name="Start">Index of the first label word on the line.</param>
/// <param name="End">Index after the last label word.</param>
/// <param name="AttachedValue">Text after ':' when the value is glued to the label word ("Date:15.03.2026").</param>
/// <param name="HasColon">Whether the label ended with ':' (a strong label signal).</param>
internal sealed record LabelMatch(HeaderLabel Label, int Start, int End, string? AttachedValue, bool HasColon);

/// <summary>
/// The generic, customer-independent label vocabulary (English). Customer-specific labels and other languages are
/// supplied by extraction profiles in a later phase; they are deliberately not hard-coded here.
/// </summary>
/// <remarks>
/// Labels are matched on normalised tokens (lower case, ':' and '.' removed), left to right, longest phrase first,
/// so "Delivery Date" is never read as "Date", "VAT No" never as "VAT", and "Grand Total" never as "Total".
/// </remarks>
internal static class HeaderLabels
{
    private static readonly (HeaderLabel Label, string Phrase)[] Phrases =
    [
        (HeaderLabel.PurchaseOrderNumber, "Purchase Order Number"), (HeaderLabel.PurchaseOrderNumber, "Purchase Order No"),
        (HeaderLabel.PurchaseOrderNumber, "Purchase Order Nr"), (HeaderLabel.PurchaseOrderNumber, "Purchase Order #"),
        (HeaderLabel.PurchaseOrderNumber, "Purchase Order"), (HeaderLabel.PurchaseOrderNumber, "PO Number"),
        (HeaderLabel.PurchaseOrderNumber, "PO No"), (HeaderLabel.PurchaseOrderNumber, "PO Nr"), (HeaderLabel.PurchaseOrderNumber, "PO #"),
        (HeaderLabel.PurchaseOrderNumber, "PO#"), (HeaderLabel.PurchaseOrderNumber, "PO"), (HeaderLabel.PurchaseOrderNumber, "Order Number"),
        (HeaderLabel.PurchaseOrderNumber, "Order No"), (HeaderLabel.PurchaseOrderNumber, "Order #"), (HeaderLabel.PurchaseOrderNumber, "Order Reference"),
        (HeaderLabel.PurchaseOrderNumber, "Order Ref"),

        // Generic abbreviations of "purchase order reference" (for example UK forms print "POR 12345").
        (HeaderLabel.PurchaseOrderNumber, "Purchase Order Reference"), (HeaderLabel.PurchaseOrderNumber, "Purchase Order Ref"),
        (HeaderLabel.PurchaseOrderNumber, "PO Reference"), (HeaderLabel.PurchaseOrderNumber, "PO Ref"), (HeaderLabel.PurchaseOrderNumber, "POR"),

        (HeaderLabel.RevisionNumber, "Revision Number"), (HeaderLabel.RevisionNumber, "Revision No"), (HeaderLabel.RevisionNumber, "Revision"),
        (HeaderLabel.RevisionNumber, "Rev"), (HeaderLabel.RevisionNumber, "Change Order No"), (HeaderLabel.RevisionNumber, "Amendment No"),

        (HeaderLabel.OrderDate, "Purchase Order Date"), (HeaderLabel.OrderDate, "PO Date"), (HeaderLabel.OrderDate, "Order Date"),
        (HeaderLabel.OrderDate, "Date of Order"), (HeaderLabel.OrderDate, "Issue Date"), (HeaderLabel.OrderDate, "Date"),

        (HeaderLabel.RequestedDeliveryDate, "Requested Delivery Date"), (HeaderLabel.RequestedDeliveryDate, "Required Delivery Date"),
        (HeaderLabel.RequestedDeliveryDate, "Delivery Date"), (HeaderLabel.RequestedDeliveryDate, "Required Date"),
        (HeaderLabel.RequestedDeliveryDate, "Required By"), (HeaderLabel.RequestedDeliveryDate, "Need By Date"), (HeaderLabel.RequestedDeliveryDate, "Requested Date"),

        (HeaderLabel.ExpectedDeliveryDate, "Expected Delivery Date"), (HeaderLabel.ExpectedDeliveryDate, "Estimated Delivery Date"),
        (HeaderLabel.ExpectedDeliveryDate, "Promised Delivery Date"), (HeaderLabel.ExpectedDeliveryDate, "Expected Delivery"),

        // Track F: "Revision Date" outranks "Revision" (revision number) by length.
        (HeaderLabel.RevisionDate, "Revised"), (HeaderLabel.RevisionDate, "Revised Date"), (HeaderLabel.RevisionDate, "Date Revised"),
        (HeaderLabel.RevisionDate, "Revision Date"), (HeaderLabel.RevisionDate, "Change Date"), (HeaderLabel.RevisionDate, "Amendment Date"),
        (HeaderLabel.ShippingMethod, "Ship Via"), (HeaderLabel.ShippingMethod, "Shipped Via"), (HeaderLabel.ShippingMethod, "Shipping Method"),
        (HeaderLabel.ShippingMethod, "Ship Method"), (HeaderLabel.ShippingMethod, "Delivery Method"), (HeaderLabel.ShippingMethod, "Carrier"),

        (HeaderLabel.PaymentTerms, "Payment Terms"), (HeaderLabel.PaymentTerms, "Terms of Payment"), (HeaderLabel.PaymentTerms, "Payment Conditions"),
        (HeaderLabel.DeliveryTerms, "Delivery Terms"), (HeaderLabel.DeliveryTerms, "Terms of Delivery"), (HeaderLabel.DeliveryTerms, "Shipping Terms"),
        (HeaderLabel.DeliveryTerms, "Incoterms"), (HeaderLabel.DeliveryTerms, "Incoterm"),

        (HeaderLabel.Currency, "Currency Code"), (HeaderLabel.Currency, "Currency"),

        // Specific "… Subtotal" labels first in meaning: longest-phrase matching makes "Tax Subtotal" a tax label and
        // "Misc. Charge Subtotal" an other-charges label, so neither is also read as the generic "Subtotal".
        (HeaderLabel.Subtotal, "Line(s) Subtotal"), (HeaderLabel.Subtotal, "Lines Subtotal"), (HeaderLabel.Subtotal, "Line Subtotal"),
        (HeaderLabel.TaxAmount, "Tax Subtotal"), (HeaderLabel.TaxAmount, "Tax Sub Total"), (HeaderLabel.TaxAmount, "VAT Subtotal"),
        (HeaderLabel.OtherCharges, "Misc Charge Subtotal"), (HeaderLabel.OtherCharges, "Misc Charges Subtotal"),
        (HeaderLabel.OtherCharges, "Miscellaneous Charge Subtotal"), (HeaderLabel.OtherCharges, "Miscellaneous Charges Subtotal"),
        (HeaderLabel.OtherCharges, "Misc Charges"), (HeaderLabel.OtherCharges, "Misc Charge"), (HeaderLabel.OtherCharges, "Miscellaneous Charges"),
        (HeaderLabel.Subtotal, "Subtotal"), (HeaderLabel.Subtotal, "Sub Total"), (HeaderLabel.Subtotal, "Sub-Total"), (HeaderLabel.Subtotal, "Net Total"),
        (HeaderLabel.Subtotal, "Total Net"), (HeaderLabel.Subtotal, "Net Amount"), (HeaderLabel.Subtotal, "Total excl VAT"), (HeaderLabel.Subtotal, "Total excl Tax"),
        (HeaderLabel.DiscountAmount, "Total Discount"), (HeaderLabel.DiscountAmount, "Discount Amount"), (HeaderLabel.DiscountAmount, "Discount"),
        (HeaderLabel.TaxAmount, "Total Tax"), (HeaderLabel.TaxAmount, "Tax Amount"), (HeaderLabel.TaxAmount, "VAT Amount"), (HeaderLabel.TaxAmount, "Sales Tax"),
        (HeaderLabel.TaxAmount, "VAT"), (HeaderLabel.TaxAmount, "GST"), (HeaderLabel.TaxAmount, "Tax"),
        (HeaderLabel.FreightAmount, "Shipping & Handling"), (HeaderLabel.FreightAmount, "Shipping and Handling"), (HeaderLabel.FreightAmount, "Freight Charges"),
        (HeaderLabel.FreightAmount, "Freight"), (HeaderLabel.FreightAmount, "Shipping Cost"), (HeaderLabel.FreightAmount, "Shipping"),
        (HeaderLabel.FreightAmount, "Delivery Charge"), (HeaderLabel.FreightAmount, "Carriage"),
        (HeaderLabel.OtherCharges, "Other Charges"), (HeaderLabel.OtherCharges, "Additional Charges"), (HeaderLabel.OtherCharges, "Surcharge"),
        (HeaderLabel.GrandTotal, "Grand Total"), (HeaderLabel.GrandTotal, "Total Amount"), (HeaderLabel.GrandTotal, "Order Total"),
        (HeaderLabel.GrandTotal, "Total Due"), (HeaderLabel.GrandTotal, "Amount Due"), (HeaderLabel.GrandTotal, "Total incl VAT"),
        (HeaderLabel.GrandTotal, "Total incl Tax"), (HeaderLabel.GrandTotal, "Gross Total"), (HeaderLabel.GrandTotal, "Total Gross"), (HeaderLabel.GrandTotal, "Total"),

        (HeaderLabel.Supplier, "Supplier"), (HeaderLabel.Supplier, "Vendor"), (HeaderLabel.Supplier, "Seller"), (HeaderLabel.Supplier, "Sold By"),
        (HeaderLabel.Supplier, "Supplier Address"), (HeaderLabel.Supplier, "Vendor Address"),
        (HeaderLabel.BuyerOrContact, "Buyer"), (HeaderLabel.Buyer, "Customer"), (HeaderLabel.Buyer, "Purchaser"), (HeaderLabel.Buyer, "Ordered By"),
        (HeaderLabel.BuyerContact, "Purchasing Agent"), (HeaderLabel.BuyerContact, "Buyer Contact"), (HeaderLabel.BuyerContact, "Contact Person"),
        (HeaderLabel.BuyerContact, "Requested By"), (HeaderLabel.BuyerContact, "Requester"), (HeaderLabel.BuyerContact, "Requisitioner"),
        (HeaderLabel.BillTo, "Bill To"), (HeaderLabel.BillTo, "Billing Address"), (HeaderLabel.BillTo, "Invoice To"), (HeaderLabel.BillTo, "Invoice Address"),
        (HeaderLabel.ShipTo, "Ship To"), (HeaderLabel.ShipTo, "Shipping Address"),
        (HeaderLabel.DeliverTo, "Deliver To"), (HeaderLabel.DeliverTo, "Delivery Address"), (HeaderLabel.DeliverTo, "Delivery Location"),

        (HeaderLabel.Email, "E-mail"), (HeaderLabel.Email, "Email"), (HeaderLabel.Email, "Mail"),
        (HeaderLabel.Phone, "Telephone"), (HeaderLabel.Phone, "Phone"), (HeaderLabel.Phone, "Tel"), (HeaderLabel.Phone, "Mobile"),
        (HeaderLabel.TaxRegistration, "VAT Registration No"), (HeaderLabel.TaxRegistration, "VAT Reg No"), (HeaderLabel.TaxRegistration, "VAT No"),
        (HeaderLabel.TaxRegistration, "VAT Number"), (HeaderLabel.TaxRegistration, "VAT ID"), (HeaderLabel.TaxRegistration, "Tax ID"),
        (HeaderLabel.TaxRegistration, "Tax Number"), (HeaderLabel.TaxRegistration, "TIN"), (HeaderLabel.TaxRegistration, "GST No"), (HeaderLabel.TaxRegistration, "EIN"),
        (HeaderLabel.SupplierNumber, "Supplier Number"), (HeaderLabel.SupplierNumber, "Supplier No"), (HeaderLabel.SupplierNumber, "Supplier ID"),
        (HeaderLabel.SupplierNumber, "Vendor Number"), (HeaderLabel.SupplierNumber, "Vendor No"), (HeaderLabel.SupplierNumber, "Vendor ID"),
        (HeaderLabel.BuyerNumber, "Customer Number"), (HeaderLabel.BuyerNumber, "Customer No"), (HeaderLabel.BuyerNumber, "Customer ID"),
        (HeaderLabel.BuyerNumber, "Account Number"), (HeaderLabel.BuyerNumber, "Account No"),

        // Phrases that contain label words but are not header labels.
        (HeaderLabel.Ignored, "Invoice Number"), (HeaderLabel.Ignored, "Invoice No"), (HeaderLabel.Ignored, "Invoice Date"),
        (HeaderLabel.Ignored, "Terms and Conditions"), (HeaderLabel.Ignored, "PO Box"), (HeaderLabel.Ignored, "Total Quantity"),
        (HeaderLabel.Ignored, "Total Qty"), (HeaderLabel.Ignored, "Total Weight"), (HeaderLabel.Ignored, "Total Pages"),
        (HeaderLabel.Ignored, "Due Date"), (HeaderLabel.Ignored, "Payment Due Date"), (HeaderLabel.Ignored, "Ship Date"),
        (HeaderLabel.Ignored, "Shipping Date"), (HeaderLabel.Ignored, "Print Date"), (HeaderLabel.Ignored, "Birth Date"),
        (HeaderLabel.Ignored, "Supplier Item"), (HeaderLabel.Ignored, "Supplier Part"), (HeaderLabel.Ignored, "Vendor Item"),
        (HeaderLabel.Ignored, "Vendor Part"), (HeaderLabel.Ignored, "Customer Item"), (HeaderLabel.Ignored, "Customer Part"),
    ];

    private static readonly (HeaderLabel Label, string[] Tokens)[] Labels = Phrases
        .Select(entry => (entry.Label, Tokens: entry.Phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(HeaderLayout.Normalize).ToArray()))
        .OrderByDescending(entry => entry.Tokens.Length)
        .ThenByDescending(entry => entry.Tokens.Sum(token => token.Length))
        .ToArray();

    /// <summary>Labels that start an address/party block.</summary>
    public static bool IsBlockLabel(HeaderLabel label) =>
        label is HeaderLabel.Supplier or HeaderLabel.Buyer or HeaderLabel.BuyerOrContact or HeaderLabel.BuyerContact
            or HeaderLabel.BillTo or HeaderLabel.ShipTo or HeaderLabel.DeliverTo;

    /// <summary>Contact labels that may appear inside a party block without ending it.</summary>
    public static bool IsContactLabel(HeaderLabel label) =>
        label is HeaderLabel.Email or HeaderLabel.Phone or HeaderLabel.TaxRegistration or HeaderLabel.SupplierNumber or HeaderLabel.BuyerNumber;

    /// <summary>All labels on <paramref name="line"/>, left to right, without overlaps.</summary>
    public static IReadOnlyList<LabelMatch> Find(LayoutLine line)
    {
        var matches = new List<LabelMatch>();
        var index = 0;
        while (index < line.Words.Count)
        {
            var match = MatchAt(line, index);
            if (match is null)
            {
                index++;
                continue;
            }

            matches.Add(match);
            index = match.End;
        }

        return matches;
    }

    /// <summary>The label starting exactly at word <paramref name="start"/>, if any.</summary>
    public static LabelMatch? MatchAt(LayoutLine line, int start)
    {
        foreach (var (label, tokens) in Labels)
        {
            if (start + tokens.Length > line.Words.Count)
            {
                continue;
            }

            var matched = true;
            string? attached = null;
            for (var offset = 0; offset < tokens.Length && matched; offset++)
            {
                var word = line.Words[start + offset];
                if (word.Token == tokens[offset])
                {
                    continue;
                }

                // Value glued to the last label word: "Date:15.03.2026", "PO#4711".
                if (offset == tokens.Length - 1 && SplitAttached(word.Text, tokens[offset]) is { } value)
                {
                    attached = value;
                    continue;
                }

                matched = false;
            }

            if (matched)
            {
                var last = line.Words[start + tokens.Length - 1].Text;
                return new LabelMatch(label, start, start + tokens.Length, attached, last.Contains(':', StringComparison.Ordinal));
            }
        }

        return null;
    }

    private static string? SplitAttached(string text, string labelToken)
    {
        var separator = text.IndexOfAny([':', '#']);
        if (separator <= 0 || separator == text.Length - 1)
        {
            return null;
        }

        var head = text[..(text[separator] == '#' ? separator + 1 : separator)];
        var normalizedHead = HeaderLayout.Normalize(head);
        return normalizedHead == labelToken || normalizedHead.TrimEnd('#') == labelToken ? text[(separator + 1)..].Trim() : null;
    }
}
