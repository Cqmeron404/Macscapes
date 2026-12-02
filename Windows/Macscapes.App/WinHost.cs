// What the simulation needs from Windows: the on-screen windows (positions only, front to back),
// the pointer, and the modifier keys. Counterpart of WindowTracker in Sources/main.swift.

using System.Diagnostics;
using static Macscapes.App.Native;

namespace Macscapes.App;

internal sealed class WinHost : IHost
{
    List<WinInfo> windows = new();
    List<WinInfo> spare = new();
    public IReadOnlyList<WinInfo> Windows => windows;
    public int Generation { get; private set; }
    public float PollDT { get; private set; } = 1f / 20;

    public float MouseX { get; private set; }
    public float MouseY { get; private set; }
    public bool LeftButton { get; private set; }
    public bool Alt { get; private set; }
    public bool OtherModifiers { get; private set; }
    public bool LowPower { get; private set; }

    readonly Stopwatch clock = Stopwatch.StartNew();
    double lastPoll = -1, lastPower = -10;
    readonly uint myPid = (uint)Environment.ProcessId;
    readonly bool win11 = Environment.OSVersion.Version.Build >= 22000;
    readonly EnumWindowsProc enumProc;
    readonly DesktopIcons icons;

    // Shell surfaces and transient popups that are not "windows" as far as the weather is concerned.
    static readonly HashSet<string> SkipClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "#32768", "tooltips_class32",
        "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame",
        "TaskListThumbnailWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
    };

    public WinHost(DesktopIcons icons)
    {
        this.icons = icons;
        enumProc = OnWindow;
    }

    /// Called once per frame, before the simulations step.
    public void SampleInput()
    {
        if (GetCursorPos(out var p)) { MouseX = p.X; MouseY = p.Y; }
        int primary = GetSystemMetrics(SM_SWAPBUTTON) != 0 ? VK_RBUTTON : VK_LBUTTON;
        LeftButton = Down(primary);
        Alt = Down(VK_MENU);
        OtherModifiers = Down(VK_CONTROL) || Down(VK_SHIFT) || Down(VK_LWIN) || Down(VK_RWIN);

        double now = clock.Elapsed.TotalSeconds;
        if (now - lastPower > 5)
        {
            lastPower = now;
            // SystemStatusFlag is 1 while Battery Saver is on.
            LowPower = GetSystemPowerStatus(out var s) && s.SystemStatusFlag == 1;
        }
    }

    static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public void RefreshIfNeeded()
    {
        double now = clock.Elapsed.TotalSeconds;
        if (lastPoll >= 0 && now - lastPoll < 1.0 / 20) return;
        PollDT = lastPoll < 0 ? 1f / 20 : Math.Clamp((float)(now - lastPoll), 1f / 120, 0.2f);
        lastPoll = now;

        var list = spare;
        list.Clear();
        collecting = list;
        EnumWindows(enumProc, IntPtr.Zero);       // top-level windows, front to back
        collecting = null;
        // Desktop icons sit behind every window.
        if (Settings.SolidIcons) list.AddRange(icons.Icons);
        spare = windows;
        windows = list;
        Generation++;
    }

    List<WinInfo>? collecting;

    bool OnWindow(IntPtr hwnd, IntPtr lParam)
    {
        try
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == myPid) return true;

            long ex = ExStyle(hwnd);
            // Click-through overlays (ours included) and windows that never take focus are not solid.
            if ((ex & (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) != 0) return true;
            // Tool windows without a title bar are transient popups.
            if ((ex & WS_EX_TOOLWINDOW) != 0 && (Style(hwnd) & WS_CAPTION) != WS_CAPTION) return true;
            // Windows on another virtual desktop, and suspended store apps, are "cloaked".
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            if ((ex & WS_EX_LAYERED) != 0 && GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags)
                && (flags & LWA_ALPHA) != 0 && alpha < 13) return true;
            if (SkipClasses.Contains(ClassName(hwnd))) return true;

            // The visible frame, without the invisible resize border GetWindowRect includes.
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, 16) != 0
                && !GetWindowRect(hwnd, out r)) return true;
            if (r.Right - r.Left <= 40 || r.Bottom - r.Top <= 30) return true;

            collecting!.Add(new WinInfo
            {
                Id = hwnd.ToInt64(),
                L = r.Left, T = r.Top, R = r.Right, B = r.Bottom,
                Radius = win11 && !IsZoomed(hwnd) ? 8 : 0,
            });
        }
        catch
        {
            // A window can vanish mid-enumeration; skip it.
        }
        return true;
    }
}
