using System.Globalization;
using System.Text.RegularExpressions;

namespace Overtone.Pilot.Core.Execution;

/// <summary>"2.5 kHz" gibi cihaz metinlerini karşılaştırılabilir sayıya çevirir.</summary>
public static partial class DisplayValue
{
    [GeneratedRegex(@"^\s*([+-]?(?:\d+(?:[.,]\d+)?|inf|∞))\s*([a-zA-Z%°µ:][^\d]*)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    // Compressor oranı: Live "3.00 : 1" yazar, kullanıcı ve model "3:1".
    [GeneratedRegex(@"^\s*(\d+(?:[.,]\d+)?|inf|∞)\s*:\s*(\d+(?:[.,]\d+)?|inf|∞)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Ratio();

    public static (double Value, string Unit)? Parse(string? text)
    {
        if (text is not null && Ratio().Match(text) is { Success: true } r)
        {
            static double N(string s) => char.IsAsciiDigit(s[0]) ? double.Parse(s.Replace(',', '.'), CultureInfo.InvariantCulture) : double.PositiveInfinity;
            var (x, y) = (N(r.Groups[1].Value), N(r.Groups[2].Value));
            return y == 1 ? (x, ":1") : x == 1 ? (y, "1:") : null;
        }
        if (text is null || Pattern().Match(text.Replace('\u2212', '-')) is not { Success: true } m) return null;
        var token = m.Groups[1].Value.Replace(',', '.');
        var infinite = token.Contains("inf", StringComparison.OrdinalIgnoreCase) || token.Contains('∞');
        var v = infinite ? (token.StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity) : double.Parse(token, CultureInfo.InvariantCulture);
        return m.Groups[2].Value.Trim().ToLowerInvariant() switch
        {
            "khz" => (v * 1000, "hz"),
            "s" => (v * 1000, "ms"),
            "us" or "µs" => (v / 1000, "ms"),
            var u => (v, u),
        };
    }

    /// <summary>Live gösterimi yuvarlar; %2 pay bu yuvarlamayı karşılar.</summary>
    public static bool Close(string? a, string? b)
    {
        if (string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase)) return a is not null;
        return Parse(a) is { } x && Parse(b) is { } y && x.Unit == y.Unit && (x.Value.Equals(y.Value) || Math.Abs(x.Value - y.Value) <= Math.Max(0.06, Math.Abs(x.Value) * 0.02) && double.IsFinite(x.Value) && double.IsFinite(y.Value));
    }
}
