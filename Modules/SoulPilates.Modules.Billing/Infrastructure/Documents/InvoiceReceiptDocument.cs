using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Infrastructure.Documents;

/// <summary>
/// QuestPDF Fluent document template for the Soul Pilates studio receipt.
/// Mirrors the layout of the legacy Google-Sheet "Receipt" tab so receptionists
/// recognise the format on day one.
/// </summary>
internal sealed class InvoiceReceiptDocument : IRenderableDocument<InvoiceReceiptModel>
{
    private static readonly CultureInfo Vn = CultureInfo.GetCultureInfo("vi-VN");

    private const string AccentColor = "#C97B4B";          // Soul Pilates terracotta
    private const string MutedColor = "#6B7280";
    private const string SoftBorderColor = "#E5E7EB";
    private const string SurfaceColor = "#FAF7F2";

    public byte[] Render(InvoiceReceiptModel model)
    {
        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A5);
                page.Margin(28);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(t => t.FontSize(10).FontColor(Colors.Black));

                page.Header().Element(c => ComposeHeader(c, model));
                page.Content().PaddingTop(12).Element(c => ComposeBody(c, model));
                page.Footer().Element(ComposeFooter);
            });
        });

        return document.GeneratePdf();
    }

    // ── Header ──────────────────────────────────────────────────────────────────
    private static void ComposeHeader(IContainer container, InvoiceReceiptModel m)
    {
        container.Column(col =>
        {
            col.Item().Row(row =>
            {
                row.RelativeItem().Column(left =>
                {
                    left.Item().Text(m.StudioName)
                        .FontSize(16).Bold().FontColor(AccentColor);

                    if (!string.IsNullOrWhiteSpace(m.StudioAddress))
                        left.Item().Text(m.StudioAddress!).FontSize(9).FontColor(MutedColor);

                    if (!string.IsNullOrWhiteSpace(m.StudioContact))
                        left.Item().Text(m.StudioContact!).FontSize(9).FontColor(MutedColor);
                });

                row.ConstantItem(140).AlignRight().Column(right =>
                {
                    right.Item().AlignRight().Text("RECEIPT")
                        .FontSize(11).Bold().LetterSpacing(0.15f).FontColor(MutedColor);
                    right.Item().AlignRight().Text(m.InvoiceNumber)
                        .FontSize(13).Bold();
                    right.Item().AlignRight().Text(m.IssueDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture))
                        .FontSize(9).FontColor(MutedColor);
                });
            });

            col.Item().PaddingVertical(8).LineHorizontal(0.6f).LineColor(SoftBorderColor);
        });
    }

    // ── Body ────────────────────────────────────────────────────────────────────
    private static void ComposeBody(IContainer container, InvoiceReceiptModel m)
    {
        container.Column(col =>
        {
            // Bill-to block
            col.Item().Background(SurfaceColor).Padding(10).Column(billTo =>
            {
                billTo.Item().Text("BILL TO").FontSize(8).Bold().FontColor(MutedColor).LetterSpacing(0.5f);
                billTo.Item().PaddingTop(2).Text(m.ClientName).FontSize(11).Bold();

                if (!string.IsNullOrWhiteSpace(m.ClientPhone) || !string.IsNullOrWhiteSpace(m.ClientEmail))
                {
                    billTo.Item().Text(text =>
                    {
                        text.DefaultTextStyle(t => t.FontSize(9).FontColor(MutedColor));
                        if (!string.IsNullOrWhiteSpace(m.ClientPhone))
                        {
                            text.Span(m.ClientPhone!);
                            if (!string.IsNullOrWhiteSpace(m.ClientEmail)) text.Span("   ·   ");
                        }
                        if (!string.IsNullOrWhiteSpace(m.ClientEmail))
                            text.Span(m.ClientEmail!);
                    });
                }
            });

            // Line items table
            col.Item().PaddingTop(14).Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.RelativeColumn(5);
                    c.RelativeColumn(1);
                    c.RelativeColumn(2);
                    c.RelativeColumn(2);
                });

                table.Header(header =>
                {
                    var h = (string label) => header.Cell().BorderBottom(0.6f).BorderColor(SoftBorderColor)
                        .PaddingVertical(6).Text(label).FontSize(8).Bold().FontColor(MutedColor).LetterSpacing(0.5f);
                    h("DESCRIPTION");
                    header.Cell().BorderBottom(0.6f).BorderColor(SoftBorderColor)
                        .PaddingVertical(6).AlignCenter().Text("QTY").FontSize(8).Bold().FontColor(MutedColor).LetterSpacing(0.5f);
                    header.Cell().BorderBottom(0.6f).BorderColor(SoftBorderColor)
                        .PaddingVertical(6).AlignRight().Text("UNIT").FontSize(8).Bold().FontColor(MutedColor).LetterSpacing(0.5f);
                    header.Cell().BorderBottom(0.6f).BorderColor(SoftBorderColor)
                        .PaddingVertical(6).AlignRight().Text("LINE").FontSize(8).Bold().FontColor(MutedColor).LetterSpacing(0.5f);
                });

                if (m.Lines.Count == 0)
                {
                    table.Cell().ColumnSpan(4).PaddingVertical(8).AlignCenter()
                        .Text("(No line items recorded)").FontSize(9).FontColor(MutedColor).Italic();
                }
                else
                {
                    foreach (var line in m.Lines)
                    {
                        table.Cell().PaddingVertical(5).Text(line.Description).FontSize(10);
                        table.Cell().PaddingVertical(5).AlignCenter().Text(line.Quantity.ToString(Vn));
                        table.Cell().PaddingVertical(5).AlignRight().Text(FormatVnd(line.UnitPrice, m.CurrencySymbol));
                        table.Cell().PaddingVertical(5).AlignRight().Text(FormatVnd(line.LineTotal, m.CurrencySymbol)).Bold();
                    }
                }
            });

            // Totals block
            col.Item().PaddingTop(10).AlignRight().Column(totals =>
            {
                totals.Item().Width(220).Column(t =>
                {
                    AddTotalRow(t, "Subtotal", m.TotalGross, m.CurrencySymbol);

                    if (m.TotalDiscount > 0)
                        AddTotalRow(t, "Discount", -m.TotalDiscount, m.CurrencySymbol);

                    if (m.TotalTax > 0)
                        AddTotalRow(t, "Tax", m.TotalTax, m.CurrencySymbol);

                    if (m.OnlineFeeAmount > 0)
                        AddTotalRow(t, "VAT (online only)", m.OnlineFeeAmount, m.CurrencySymbol);

                    t.Item().PaddingTop(4).LineHorizontal(0.6f).LineColor(SoftBorderColor);
                    t.Item().PaddingTop(4).Row(row =>
                    {
                        row.RelativeItem().Text("TOTAL").FontSize(10).Bold().FontColor(MutedColor).LetterSpacing(0.5f);
                        row.ConstantItem(110).AlignRight().Text(FormatVnd(m.TotalNet, m.CurrencySymbol)).FontSize(13).Bold();
                    });

                    if (m.AmountReceived > 0)
                    {
                        t.Item().PaddingTop(8).Row(row =>
                        {
                            row.RelativeItem().Text("Received").FontSize(9).FontColor(MutedColor);
                            row.ConstantItem(110).AlignRight().Text(FormatVnd(m.AmountReceived, m.CurrencySymbol)).FontColor(AccentColor).Bold();
                        });
                    }

                    if (m.AmountOwed > 0)
                    {
                        t.Item().PaddingTop(2).Row(row =>
                        {
                            row.RelativeItem().Text("Balance Owed").FontSize(9).FontColor(MutedColor);
                            row.ConstantItem(110).AlignRight().Text(FormatVnd(m.AmountOwed, m.CurrencySymbol)).Bold();
                        });
                    }
                });
            });

            // Payments
            if (m.Payments.Count > 0)
            {
                col.Item().PaddingTop(14).Text("PAYMENTS RECEIVED")
                    .FontSize(8).Bold().FontColor(MutedColor).LetterSpacing(0.5f);

                col.Item().PaddingTop(4).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn(2);
                        c.RelativeColumn(3);
                        c.RelativeColumn(3);
                    });

                    foreach (var p in m.Payments)
                    {
                        var isStripe = p.PaymentMethod?.Contains("STRIPE", StringComparison.OrdinalIgnoreCase) == true;
                        table.Cell().PaddingVertical(3).Text(p.PaymentDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)).FontSize(9);
                        table.Cell().PaddingVertical(3).Text(HumaniseMethod(p.PaymentMethod)).FontSize(9);

                        if (isStripe && m.OnlineFeeAmount > 0)
                        {
                            // Show amount with fee annotation: "157,500 ₫ (incl. 7,500 ₫ fee)"
                            table.Cell().PaddingVertical(3).AlignRight().Text(text =>
                            {
                                text.Span(FormatVnd(p.AmountPaid, m.CurrencySymbol)).FontSize(9).Bold();
                                text.Span($" (incl. {FormatVnd(m.OnlineFeeAmount, m.CurrencySymbol)} VAT)").FontSize(7).FontColor(MutedColor);
                            });
                        }
                        else
                        {
                            table.Cell().PaddingVertical(3).AlignRight().Text(FormatVnd(p.AmountPaid, m.CurrencySymbol)).FontSize(9).Bold();
                        }
                    }
                });
            }

            // Notes
            if (!string.IsNullOrWhiteSpace(m.Notes))
            {
                col.Item().PaddingTop(14).Background(SurfaceColor).Padding(8).Column(n =>
                {
                    n.Item().Text("NOTES").FontSize(8).Bold().FontColor(MutedColor).LetterSpacing(0.5f);
                    n.Item().PaddingTop(2).Text(m.Notes!).FontSize(9).Italic();
                });
            }
        });
    }

    private static void AddTotalRow(ColumnDescriptor t, string label, decimal amount, string symbol)
    {
        t.Item().Row(row =>
        {
            row.RelativeItem().Text(label).FontSize(10).FontColor(MutedColor);
            row.ConstantItem(110).AlignRight().Text(FormatVnd(amount, symbol)).FontSize(10);
        });
    }

    private static void ComposeFooter(IContainer container)
    {
        container.AlignCenter().Text(text =>
        {
            text.DefaultTextStyle(t => t.FontSize(9).FontColor(MutedColor));
            text.Span("Thank you for practising with us.    ");
            text.Span("Soul Pilates Da Nang").Italic().FontColor(AccentColor);
        });
    }

    private static string FormatVnd(decimal amount, string symbol)
    {
        // VND has no decimals in everyday usage; round to whole numbers for display.
        var rounded = Math.Round(amount, 0, MidpointRounding.AwayFromZero);
        return string.Format(Vn, "{0:N0} {1}", rounded, symbol);
    }

    private static string HumaniseMethod(string? raw) => raw?.ToUpperInvariant() switch
    {
        "CASH" => "Cash",
        "CARD" => "Card",
        "BANK_TRANSFER" => "Bank Transfer",
        "STRIPE" => "Stripe",
        "MOMO" => "MoMo",
        "ZALO_PAY" => "ZaloPay",
        _ => raw ?? "—"
    };
}
