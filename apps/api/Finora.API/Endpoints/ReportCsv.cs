using System.Globalization;
using System.Text;

namespace Finora.API.Endpoints;

/// <summary>
/// Pembantu ekspor CSV laporan Phase 4: escaping standar, format angka invariant (titik desimal),
/// penulisan UTF-8 ber-BOM untuk kompatibilitas spreadsheet, dan sanitasi nama file.
/// </summary>
internal static class ReportCsv
{
    /// <summary>Satu baris CSV: setiap field di-escape sesuai RFC 4180.</summary>
    public static string Row(params string?[] fields) => string.Join(",", fields.Select(Escape));

    public static string Escape(string? value)
    {
        value ??= string.Empty;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    /// <summary>
    /// Format nominal invariant (titik desimal). Format '#' membuang nol ekor desimal dari
    /// skala database tanpa membulatkan nilai apa pun (maksimum28 digit desimal decimal).
    /// </summary>
    public static string Amount(decimal value) =>
        value.ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>Response CSV sebagai lampiran dengan BOM UTF-8 di awal berkas.</summary>
    public static IResult File(string csv, string fileName)
    {
        var bytes = Encoding.UTF8.GetBytes("\uFEFF" + csv);
        return Results.Bytes(bytes, "text/csv; charset=utf-8", fileName);
    }

    /// <summary>Potongan nama file yang aman (huruf, angka, dash, underscore).</summary>
    public static string SafeFileNamePart(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-');
        return builder.ToString();
    }
}
