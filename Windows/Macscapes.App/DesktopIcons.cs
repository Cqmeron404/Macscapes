// Desktop icons as solid objects, read through UI Automation (the Windows counterpart of the
// accessibility tree the Mac app reads from Finder). No special permission is needed.
// The read happens on a background thread so a slow Explorer can never stall the animation.

using System.Windows.Automation;
using static Macscapes.App.Native;

namespace Macscapes.App;

internal sealed class DesktopIcons : IDisposable
{
    volatile WinInfo[] icons = Array.Empty<WinInfo>();
    public WinInfo[] Icons => icons;

    Thread? thread;
    volatile bool stop;

    public void Start()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "Macscapes desktop icons" };
        thread.Start();
    }

    void Loop()
    {
        while (!stop)
        {
            try { icons = Settings.SolidIcons && !Settings.Paused ? Read() : Array.Empty<WinInfo>(); }
            catch { icons = Array.Empty<WinInfo>(); }
            Thread.Sleep(700);
        }
    }

    static WinInfo[] Read()
    {
        DesktopLevel.FindDesktopHost(out IntPtr listView);
        if (listView == IntPtr.Zero || !IsWindowVisible(listView)) return Array.Empty<WinInfo>();

        var root = AutomationElement.FromHandle(listView);
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.NameProperty);
        AutomationElementCollection items;
        using (cache.Activate())
        {
            items = root.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        }

        var list = new List<WinInfo>(items.Count);
        foreach (AutomationElement item in items)
        {
            var r = item.Cached.BoundingRectangle;       // screen device pixels
            if (r.IsEmpty || r.Width < 8 || r.Height < 8) continue;
            string name = item.Cached.Name ?? "";
            // Trim the padding at the sides of the cell; the name label stays part of the shape.
            double inX = r.Width * 0.12;
            long id = WinInfo.IconIdBase | (uint)(name.Length > 0 ? name.GetHashCode() : HashCode.Combine(r.X, r.Y));
            list.Add(new WinInfo
            {
                Id = id,
                L = (float)(r.Left + inX), T = (float)(r.Top + 2),
                R = (float)(r.Right - inX), B = (float)r.Bottom,
                Radius = 6,
            });
        }
        return list.ToArray();
    }

    public void Dispose() => stop = true;
}

/// Finds the desktop and keeps the overlays directly in front of it, behind every other window.
internal static class DesktopLevel
{
    /// The top-level window that hosts the desktop's icon view (Progman, or a WorkerW when the
    /// shell has split the desktop), and the icon list view inside it.
    public static IntPtr FindDesktopHost(out IntPtr listView)
    {
        listView = IntPtr.Zero;
        IntPtr host = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null);
        IntPtr view = host != IntPtr.Zero ? FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null) : IntPtr.Zero;
        if (view == IntPtr.Zero)
        {
            IntPtr w = IntPtr.Zero;
            for (int guard = 0; guard < 64; guard++)
            {
                w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null);
                if (w == IntPtr.Zero) break;
                view = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (view != IntPtr.Zero) { host = w; break; }
            }
        }
        if (view != IntPtr.Zero) listView = FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
        return host;
    }

    static bool Topmost(IntPtr hwnd) => (ExStyle(hwnd) & WS_EX_TOPMOST) != 0;

    const uint Flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING;

    public static void Ensure(IReadOnlyList<IntPtr> overlays)
    {
        if (overlays.Count == 0) return;
        IntPtr host = FindDesktopHost(out _);
        if (host == IntPtr.Zero)
        {
            foreach (var o in overlays) SetWindowPos(o, HWND_BOTTOM, 0, 0, 0, 0, Flags);
            return;
        }
        bool hostTop = Topmost(host);
        if (!hostTop)
        {
            // Never stay "always on top" once the desktop itself is back at the bottom.
            foreach (var o in overlays) if (Topmost(o)) SetWindowPos(o, HWND_NOTOPMOST, 0, 0, 0, 0, Flags);
        }

        // Walk up from the desktop: are all overlays sitting directly in front of it?
        int run = 0;
        IntPtr above = GetWindow(host, GW_HWNDPREV);
        for (int guard = 0; above != IntPtr.Zero && Contains(overlays, above) && guard < 64; guard++)
        {
            run++;
            above = GetWindow(above, GW_HWNDPREV);
        }
        if (run == overlays.Count) return;

        // `above` is the first foreign window in front of the desktop. Slot in right behind it.
        // If that window is always-on-top and the desktop is not, the top of the normal band is
        // the same place, and inserting there cannot make the overlay always-on-top by accident.
        IntPtr after = above == IntPtr.Zero || (Topmost(above) && !hostTop) ? HWND_TOP : above;
        foreach (var o in overlays) SetWindowPos(o, after, 0, 0, 0, 0, Flags);
    }

    static bool Contains(IReadOnlyList<IntPtr> list, IntPtr h)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == h) return true;
        return false;
    }
}
