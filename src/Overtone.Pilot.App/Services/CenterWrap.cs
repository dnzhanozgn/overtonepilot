using System.Windows;
using System.Windows.Controls;

namespace Overtone.Pilot.App.Services;

/// <summary>Sığmayanı alt satıra alır ve her satırı ortalar. WrapPanel satırları sola dayar.</summary>
public sealed class CenterWrap : Panel
{
    protected override Size MeasureOverride(Size room)
    {
        foreach (UIElement c in InternalChildren) c.Measure(room);
        var rows = Rows(room.Width);
        return new(rows.Count == 0 ? 0 : rows.Max(r => r.Width), rows.Sum(r => r.Height));
    }

    protected override Size ArrangeOverride(Size size)
    {
        double y = 0;
        foreach (var (items, width, height) in Rows(size.Width))
        {
            var x = Math.Max(0, (size.Width - width) / 2);
            foreach (var c in items) { c.Arrange(new(x, y, c.DesiredSize.Width, height)); x += c.DesiredSize.Width; }
            y += height;
        }
        return size;
    }

    private List<(List<UIElement> Items, double Width, double Height)> Rows(double room)
    {
        var rows = new List<(List<UIElement> Items, double Width, double Height)>();
        foreach (UIElement c in InternalChildren)
        {
            var d = c.DesiredSize;
            if (rows.Count == 0 || rows[^1].Width + d.Width > room + 0.5) rows.Add(([c], d.Width, d.Height));
            else { var r = rows[^1]; r.Items.Add(c); rows[^1] = (r.Items, r.Width + d.Width, Math.Max(r.Height, d.Height)); }
        }
        return rows;
    }
}
