using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Overtone.Pilot.App.Services;

/// <summary>true, dolu metin veya dolu liste görünür; Invert tersini yapar.</summary>
public sealed class Vis : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        var on = value switch { null => false, bool b => b, string s => s.Length > 0, int i => i > 0, ICollection l => l.Count > 0, IEnumerable e => e.GetEnumerator().MoveNext(), _ => true };
        return on != Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}
