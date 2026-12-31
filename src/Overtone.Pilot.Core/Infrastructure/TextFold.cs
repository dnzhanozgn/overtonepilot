using System.Globalization;
using System.Text;

namespace Overtone.Pilot.Core.Infrastructure;

public static class TextFold
{
    /// <summary>Küçük harfe çevirir, aksanları ve ı/i ayrımını kaldırır; arama ve komut eşleme içindir.</summary>
    public static string Fold(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            b.Append(c is 'ı' ? 'i' : char.ToLowerInvariant(c));
        }
        return b.ToString().Normalize(NormalizationForm.FormC);
    }
}
