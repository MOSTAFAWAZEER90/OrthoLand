using System.Globalization;
using System.Text;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Web.Localization;

namespace OrthoFlowAI.Web.Services;

/// <summary>Searching the invoice list and saving it as a file Excel opens.</summary>
public static class InvoiceCsv
{
    public static bool Matches(InvoiceResponse invoice, string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        var term = search.Trim();
        return new[] { invoice.InvoiceNumber, invoice.PatientName, invoice.DoctorName }
            .Any(text => text?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true);
    }

    public static byte[] Build(IEnumerable<InvoiceResponse> invoices, Lang l)
    {
        var csv = new StringBuilder();
        Row(csv, l["Invoice #"], l["Patient"], l["Doctor"], l["Amount"], l["Paid"], l["Remaining"], l["Status"], l["Due Date"]);
        foreach (var i in invoices)
            Row(csv, i.InvoiceNumber, i.PatientName, i.DoctorName, Money(i.TotalAmount), Money(i.PaidAmount),
                Money(i.RemainingAmount), l.Of(i.Status), i.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        // The mark at the start tells Excel the text is UTF-8, otherwise Arabic is unreadable.
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
    }

    private static string Money(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static void Row(StringBuilder csv, params string?[] cells) =>
        csv.Append(string.Join(',', cells.Select(Cell))).Append("\r\n");

    /// <summary>Quoted; text that Excel would run as a formula is kept as text.</summary>
    private static string Cell(string? value)
    {
        value ??= "";
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0]) && !decimal.TryParse(value, CultureInfo.InvariantCulture, out _))
            value = "'" + value;
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
