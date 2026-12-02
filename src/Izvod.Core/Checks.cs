using System.Security.Cryptography;
using System.Text;

namespace Izvod.Core;

public static class PdfCheck
{
    public const long MaxBytes = 25 * 1024 * 1024;

    /// <summary>Брза провера формата пре приказа. Враћа null ако је у реду, иначе разлог.</summary>
    public static string? Check(byte[]? data)
    {
        if (data is null || data.Length == 0) return "Прилог је празан.";
        if (data.Length > MaxBytes) return "Прилог је већи од 25 MB.";
        var head = Encoding.ASCII.GetString(data, 0, Math.Min(1024, data.Length));
        if (!head.Contains("%PDF-", StringComparison.Ordinal)) return "Прилог није PDF документ.";
        var tailLen = Math.Min(4096, data.Length);
        var tail = Encoding.ASCII.GetString(data, data.Length - tailLen, tailLen);
        if (!tail.Contains("%%EOF", StringComparison.Ordinal)) return "PDF документ је непотпун (нема %%EOF).";
        return null;
    }

    public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

public static class PrinterGuard
{
    /// <summary>
    /// Утврђује да ли сме да се штампа. Враћа null ако сме, иначе разлог.
    /// Правило: штампа се ИСКЉУЧИВО на штампач са тачно подешеним називом (поређење тачно, укључујући велика/мала слова);
    /// празан назив се никада не прихвата (празан назив у Windows-у значи „подразумевани штампач“).
    /// </summary>
    public static string? Check(string? configuredName, string? configuredDriver, IReadOnlyList<string> installed, PrinterState? state)
    {
        if (string.IsNullOrWhiteSpace(configuredName))
            return "Наменски штампач није подешен (Подешавања).";
        if (!installed.Contains(configuredName, StringComparer.Ordinal))
            return $"Штампач „{configuredName}“ није пронађен у Windows-у.";
        if (state is null || !state.Exists)
            return $"Штампач „{configuredName}“ није доступан.";
        if (!string.IsNullOrEmpty(configuredDriver) &&
            !string.Equals(configuredDriver, state.DriverName, StringComparison.OrdinalIgnoreCase))
            return $"Драјвер штампача „{configuredName}“ је промењен (био: {configuredDriver}, сада: {state.DriverName}). " +
                   "Потврдите штампач у Подешавањима.";
        if (!state.Ready)
            return state.Problem ?? "Штампач није спреман.";
        return null;
    }
}
