using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Screen;

public sealed record WindowRef(nint Handle, string Title, int ProcessId);
public readonly record struct WindowBounds(int Left, int Top, int Width, int Height);

/// <param name="Bgra">Üstten alta, satır başına Width*4 bayt.</param>
public sealed record CapturedWindow(WindowRef Window, WindowBounds Bounds, byte[] Bgra);

/// <summary>İşletim sistemi sınırı. Testlerde sahte pencereyle değişir.</summary>
public interface IScreenHost
{
    IReadOnlyList<WindowRef> Windows();
    CapturedWindow Capture(WindowRef window);
    WindowBounds? Bounds(nint window);
    bool Activate(nint window);
    nint Foreground();
    nint WindowAt(int x, int y);
    void Click(int x, int y);
}

public sealed record ScreenActionResult(bool Done, string Message);

/// <summary>Onaylı tek tıklama. Pencere, konum veya odak değiştiyse hiçbir şey yapmaz.</summary>
public sealed class ScreenActions(IScreenHost host)
{
    public TimeSpan SettleDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <param name="x">Kare içindeki piksel.</param>
    /// <param name="approved">Kullanıcı bu hedefi önizlemede görüp onayladı.</param>
    public async Task<ScreenActionResult> ClickAsync(CapturedWindow frame, int x, int y, bool approved, Func<bool> stopped, CancellationToken ct)
    {
        if (!approved) return new(false, L.T("screen.needsApproval"));
        if (x < 0 || y < 0 || x >= frame.Bounds.Width || y >= frame.Bounds.Height) return new(false, L.T("screen.outside"));
        if (stopped()) return new(false, L.T("exec.stopped"));
        if (host.Bounds(frame.Window.Handle) != frame.Bounds) return new(false, L.T("screen.moved"));
        if (!host.Activate(frame.Window.Handle)) return new(false, L.T("screen.focus"));
        await Task.Delay(SettleDelay, ct).ConfigureAwait(false);
        var (sx, sy) = (frame.Bounds.Left + x, frame.Bounds.Top + y);
        if (stopped()) return new(false, L.T("exec.stopped"));
        if (host.Bounds(frame.Window.Handle) != frame.Bounds) return new(false, L.T("screen.moved"));
        if (host.Foreground() != frame.Window.Handle || host.WindowAt(sx, sy) != frame.Window.Handle) return new(false, L.T("screen.focus"));
        host.Click(sx, sy);
        return new(true, L.T("screen.clicked"));
    }
}

public static class ImageFit
{
    /// <summary>Claude'un küçültmeden işlediği en büyük boyut; böylece dönen pikseller gönderilen görüntüyle aynıdır.</summary>
    public static (int Width, int Height) Fit(int width, int height, int maxEdge = 1568, int maxTokens = 1568)
    {
        bool Fits(int w, int h) => (w + 27) / 28 * 28 <= maxEdge && (h + 27) / 28 * 28 <= maxEdge && (w + 27) / 28 * ((h + 27) / 28) <= maxTokens;
        if (Fits(width, height)) return (width, height);
        if (height > width) { var (h, w) = Fit(height, width, maxEdge, maxTokens); return (w, h); }
        var aspect = (double)width / height;
        int lo = 1, hi = width;
        while (lo + 1 < hi)
        {
            var mid = (lo + hi) / 2;
            if (Fits(mid, Math.Max((int)Math.Round(mid / aspect), 1))) lo = mid; else hi = mid;
        }
        return (lo, Math.Max((int)Math.Round(lo / aspect), 1));
    }
}

public sealed class Win32ScreenHost : IScreenHost
{
    public IReadOnlyList<WindowRef> Windows()
    {
        var list = new List<WindowRef>();
        var self = Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            if (DwmGetWindowAttribute(h, 14, out var cloaked, 4) == 0 && cloaked != 0) return true;
            var b = new StringBuilder(256);
            GetWindowText(h, b, b.Capacity);
            GetWindowThreadProcessId(h, out var pid);
            if (b.Length > 0 && pid != self && Bounds(h) is { Width: > 40, Height: > 40 }) list.Add(new(h, b.ToString(), pid));
            return true;
        }, 0);
        return list;
    }

    public WindowBounds? Bounds(nint h) => IsWindow(h) && GetWindowRect(h, out var r) ? new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;

    public CapturedWindow Capture(WindowRef window)
    {
        var b = Bounds(window.Handle) is { Width: > 0, Height: > 0 } x ? x : throw new InvalidOperationException(L.T("screen.gone"));
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var info = new BitmapInfo { Size = 40, Width = b.Width, Height = -b.Height, Planes = 1, BitCount = 32 };
        var bitmap = CreateDIBSection(dc, ref info, 0, out var bits, 0, 0);
        try
        {
            if (bitmap == 0) throw new Win32Exception();
            var old = SelectObject(dc, bitmap);
            // Yalnız seçilen pencere çizilir; üstündeki başka pencereler kareye girmez.
            var ok = PrintWindow(window.Handle, dc, 2);
            SelectObject(dc, old);
            if (!ok) throw new InvalidOperationException(L.T("screen.captureFailed"));
            var data = new byte[b.Width * b.Height * 4];
            Marshal.Copy(bits, data, 0, data.Length);
            for (var i = 3; i < data.Length; i += 4) data[i] = 255;
            return new(window, b, data);
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }

    public bool Activate(nint h) => SetForegroundWindow(h) || GetForegroundWindow() == h;
    public nint Foreground() => GetForegroundWindow();
    public nint WindowAt(int x, int y) => GetAncestor(WindowFromPoint(new Point { X = x, Y = y }), 2);

    public void Click(int x, int y)
    {
        SetCursorPos(x, y);
        var i = new Input[2];
        i[0].Mouse.Flags = 2;
        i[1].Mouse.Flags = 4;
        if (SendInput(2, i, Marshal.SizeOf<Input>()) != 2) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private delegate bool EnumProc(nint h, nint p);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPels, YPels, Used, Important, Colors; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y, Data, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public int Type; public MouseInput Mouse; }

    [DllImport("user32")] private static extern bool EnumWindows(EnumProc f, nint p);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] private static extern bool IsIconic(nint h);
    [DllImport("user32")] private static extern bool IsWindow(nint h);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint h, StringBuilder s, int n);
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32")] private static extern bool GetWindowRect(nint h, out Rect r);
    [DllImport("user32")] private static extern bool PrintWindow(nint h, nint dc, int flags);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint WindowFromPoint(Point p);
    [DllImport("user32")] private static extern nint GetAncestor(nint h, int flags);
    [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32", SetLastError = true)] private static extern int SendInput(int n, Input[] i, int size);
    [DllImport("user32")] private static extern nint GetDC(nint h);
    [DllImport("user32")] private static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32", SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo i, int usage, out nint bits, nint section, int offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint o);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint h, int attribute, out int value, int size);
}
