// Macscapes for Windows: a notification-area (tray) app with no main window.
// Counterpart of AppDelegate in Sources/main.swift.

using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;

namespace Macscapes.App;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        using var single = new Mutex(true, "Macscapes.SingleInstance", out bool first);
        if (!first) return;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        SettingsStore.Load();
        using var app = new TrayApp();
        Application.Run(app);
    }
}

internal sealed class TrayApp : ApplicationContext
{
    readonly DesktopIcons icons = new();
    readonly WinHost host;
    readonly List<OverlayWindow> overlays = new();
    readonly List<IntPtr> overlayHandles = new();
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu = new();
    readonly Control invoker = new();
    readonly Icon? appIcon;

    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Thread clockThread;
    readonly Action tickAction;
    volatile bool stopping;
    volatile bool locked;
    int pending;
    double lastTick = -1, lastLevel = -1;

    public TrayApp()
    {
        host = new WinHost(icons);
        invoker.CreateControl();
        _ = invoker.Handle;                    // force the handle so BeginInvoke works from the clock thread
        tickAction = Tick;

        appIcon = LoadIcon();
        menu.Opening += (_, e) => { BuildMenu(); e.Cancel = false; };
        menu.Closed += (_, _) => SettingsStore.Save();
        tray = new NotifyIcon
        {
            Icon = appIcon ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) ShowMenu(); };
        UpdateTrayText();

        icons.Start();
        Rebuild();

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        clockThread = new Thread(ClockLoop) { IsBackground = true, Name = "Macscapes frame clock" };
        clockThread.Start();
    }

    static Icon? LoadIcon()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Macscapes.ico");
            return s == null ? null : new Icon(s, SystemInformation.SmallIconSize);
        }
        catch { return null; }
    }

    // System events can arrive on another thread; overlays belong to the UI thread.
    void OnUi(Action a)
    {
        if (stopping) return;
        try { if (invoker.InvokeRequired) invoker.BeginInvoke(a); else a(); } catch { }
    }

    void OnDisplayChanged(object? s, EventArgs e) => OnUi(Rebuild);
    void OnPowerChanged(object? s, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) OnUi(Rebuild); }
    void OnSessionSwitch(object? s, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
        else if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
    }

    // MARK: overlays

    void Rebuild()
    {
        foreach (var o in overlays) o.Dispose();
        overlays.Clear();
        overlayHandles.Clear();
        if (Settings.Paused) return;
        foreach (var screen in Screen.AllScreens)
        {
            try
            {
                var o = new OverlayWindow(host, screen);
                overlays.Add(o);
                overlayHandles.Add(o.Handle);
            }
            catch
            {
                // A monitor we cannot draw on is skipped; the others still get weather.
            }
        }
        DesktopLevel.Ensure(overlayHandles);
        lastTick = -1;
    }

    // MARK: frame clock

    /// Wakes once per screen refresh (DwmFlush waits for the compositor) and asks the UI thread for a frame.
    void ClockLoop()
    {
        var sw = Stopwatch.StartNew();
        while (!stopping)
        {
            if (Settings.Paused || locked) { Thread.Sleep(150); continue; }
            long before = sw.ElapsedMilliseconds;
            int hr = Native.DwmFlush();
            if (hr != 0 || sw.ElapsedMilliseconds - before < 2) Thread.Sleep(8);   // compositor not pacing us
            if (Interlocked.Exchange(ref pending, 1) == 0)
            {
                try { invoker.BeginInvoke(tickAction); }
                catch { Volatile.Write(ref pending, 0); }
            }
        }
    }

    void Tick()
    {
        try
        {
            if (stopping || overlays.Count == 0) return;
            double now = clock.Elapsed.TotalSeconds;
            // About 60 frames a second at most (30 on Battery Saver), whatever the display's refresh rate.
            double minGap = host.LowPower ? 1.0 / 35 : 1.0 / 75;
            if (lastTick >= 0 && now - lastTick < minGap) return;
            float dt = lastTick < 0 ? 1f / 60 : Math.Clamp((float)(now - lastTick), 1f / 240, 1f / 20);
            lastTick = now;

            host.SampleInput();
            foreach (var o in overlays) o.Frame(dt);

            if (now - lastLevel > 0.1)
            {
                lastLevel = now;
                DesktopLevel.Ensure(overlayHandles);
            }
        }
        catch
        {
            // A failed frame is skipped; the next one starts clean.
        }
        finally
        {
            Volatile.Write(ref pending, 0);
        }
    }

    // MARK: menu

    void ShowMenu()
    {
        // NotifyIcon only opens its menu on right-click; this is how it does that internally.
        var mi = typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
        if (mi != null) { try { mi.Invoke(tray, null); return; } catch { } }
        menu.Show(Cursor.Position);
    }

    void UpdateTrayText()
    {
        tray.Text = Settings.Paused ? "Macscapes (paused)" : "Macscapes: " + Settings.Effect.Title();
    }

    ToolStripMenuItem Item(string text, Action onClick, bool isChecked = false)
    {
        var it = new ToolStripMenuItem(text) { Checked = isChecked };
        it.Click += (_, _) => onClick();
        return it;
    }

    static ToolStripMenuItem Caption(string text) => new(text) { Enabled = false };

    void BuildMenu()
    {
        var items = menu.Items;
        foreach (ToolStripItem old in items.Cast<ToolStripItem>().ToArray()) old.Dispose();
        items.Clear();

        items.Add(Caption("Macscapes"));
        foreach (var e in EffectInfo.All)
        {
            var effect = e;
            items.Add(Item(effect.Title(), () => Pick(effect), Settings.Effect == effect));
        }
        if (Settings.Effect == Effect.Snow)
            items.Add(Caption("Hold Alt over snow to make a snowball"));
        if (Settings.Effect is Effect.Rain or Effect.Storm or Effect.Tornado)
        {
            items.Add(Item("Flood: Rain Fills the Screen", () => Settings.Flood = !Settings.Flood, Settings.Flood));
            if (overlays.Any(o => o.Sim.Water > 0))
                items.Add(Item("Drain the Water", () => overlays.ForEach(o => o.Sim.DrainWater())));
        }
        items.Add(Item("Add Christmas Lights  (Alt-drag to hang · Alt-click cord to pin)",
                       () => overlays.ForEach(o => o.Sim.AddDefaultLightString())));
        if (overlays.Any(o => o.Sim.HasLights))
            items.Add(Item("Clear Christmas Lights", () => overlays.ForEach(o => o.Sim.ClearLights())));

        items.Add(new ToolStripSeparator());
        var intensity = new ToolStripMenuItem("Intensity");
        foreach (var (title, value) in new[] { ("Light", 0.5), ("Normal", 1.0), ("Heavy", 2.0), ("Blizzard", 3.5) })
        {
            double v = value;
            intensity.DropDownItems.Add(Item(title, () => Settings.Intensity = v, Math.Abs(Settings.Intensity - v) < 0.01));
        }
        items.Add(intensity);

        items.Add(new ToolStripSeparator());
        items.Add(new SliderItem("Wind strength", 0, 30, (int)Math.Round(Settings.WindStrength * 10),
            t => { double v = t / 10.0; return v < 0.25 ? "Calm" : v < 0.8 ? "Breeze" : v < 1.5 ? "Normal" : v < 2.3 ? "Strong" : "Gale"; },
            t => Settings.WindStrength = t / 10.0));
        items.Add(new SliderItem("Wind angle", -60, 60, (int)Math.Round(Settings.WindAngle),
            t => Math.Abs(t) < 1 ? "Straight" : t < 0 ? $"{-t}° ←" : $"{t}° →",
            t => Settings.WindAngle = Math.Abs(t) < 3 ? 0 : t));

        items.Add(new ToolStripSeparator());
        items.Add(Item("Solid Desktop Icons", () => Settings.SolidIcons = !Settings.SolidIcons, Settings.SolidIcons));
        items.Add(Item("Clear Piles", () => overlays.ForEach(o => o.Sim.ClearAll())));
        items.Add(Item(Settings.Paused ? "Resume" : "Pause", TogglePause));
        items.Add(Item("Start with Windows", ToggleStartup, SettingsStore.StartWithWindows));
        items.Add(new ToolStripSeparator());
        items.Add(Item("Quit Macscapes", Quit));
    }

    void Pick(Effect e)
    {
        Settings.Effect = e;
        if (Settings.Paused) { Settings.Paused = false; Rebuild(); }
        UpdateTrayText();
    }

    void TogglePause()
    {
        Settings.Paused = !Settings.Paused;
        Rebuild();
        UpdateTrayText();
    }

    void ToggleStartup()
    {
        string? error = SettingsStore.SetStartWithWindows(!SettingsStore.StartWithWindows);
        if (error != null)
            MessageBox.Show(error, "Couldn't change Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void Quit()
    {
        SettingsStore.Save();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            stopping = true;
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.PowerModeChanged -= OnPowerChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            tray.Visible = false;
            tray.Dispose();
            foreach (var o in overlays) o.Dispose();
            overlays.Clear();
            icons.Dispose();
            menu.Dispose();
            invoker.Dispose();
            appIcon?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// A labelled slider that lives inside the tray menu, like the wind sliders in the Mac menu.
internal sealed class SliderItem : ToolStripControlHost
{
    public SliderItem(string title, int min, int max, int value, Func<int, string> format, Action<int> onChange)
        : base(Build(title, min, max, value, format, onChange))
    {
        AutoSize = false;
        Size = Control.Size;
        Margin = Padding.Empty;
        Padding = Padding.Empty;
    }

    static Control Build(string title, int min, int max, int value, Func<int, string> format, Action<int> onChange)
    {
        var panel = new Panel { Size = new Size(260, 58), BackColor = Color.Transparent };
        var name = new Label { Text = title, AutoSize = true, Location = new Point(30, 4), BackColor = Color.Transparent };
        var val = new Label
        {
            Text = format(Math.Clamp(value, min, max)), AutoSize = false, Size = new Size(90, 18),
            Location = new Point(158, 4), TextAlign = ContentAlignment.TopRight,
            ForeColor = SystemColors.GrayText, BackColor = Color.Transparent,
        };
        var bar = new TrackBar
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max),
            TickStyle = TickStyle.None, AutoSize = false,
            Location = new Point(24, 24), Size = new Size(228, 28),
            SmallChange = 1, LargeChange = Math.Max(1, (max - min) / 10),
        };
        bar.ValueChanged += (_, _) => { val.Text = format(bar.Value); onChange(bar.Value); };
        panel.Controls.Add(name);
        panel.Controls.Add(val);
        panel.Controls.Add(bar);
        return panel;
    }
}
