// Macscapes preview: runs the Windows port's simulation and renderer without Windows.
// It builds a pretend desktop (wallpaper, a few windows, some icons, a taskbar), runs each effect
// for a while, and writes PNGs, so the port can be checked on any machine, including a Mac.
//
//   dotnet run --project Macscapes.Preview -- <output folder>

using System.Diagnostics;
using Macscapes;
using SkiaSharp;

sealed class FakeHost : IHost
{
    public List<WinInfo> Wins = new();
    public IReadOnlyList<WinInfo> Windows => Wins;
    public int Generation { get; set; }
    public float PollDT => 1f / 20;
    public void RefreshIfNeeded() { }
    public float MouseX { get; set; } = -5000;
    public float MouseY { get; set; } = -5000;
    public bool LeftButton { get; set; }
    public bool Alt { get; set; }
    public bool OtherModifiers { get; set; }
    public bool LowPower { get; set; }
}

sealed class Scene
{
    public readonly int W, H;
    public readonly float Scale;
    public readonly FakeHost Host = new();
    public readonly Simulation Sim;
    public readonly Gfx Gfx = new();
    public const float Dt = 1f / 60;
    public int TaskbarPx => (int)(48 * Scale);
    int frame;

    public Scene(int w = 1920, int h = 1080, float scale = 1, bool windows = true)
    {
        W = w; H = h; Scale = scale;
        if (windows)
        {
            // front to back, device pixels, y down
            Host.Wins.Add(Win(2, 980, 140, 1700, 600));
            Host.Wins.Add(Win(1, 260, 260, 1120, 820));
            Host.Wins.Add(Win(3, 1380, 680, 1800, 940));
            for (int i = 0; i < 5; i++)
                Host.Wins.Add(new WinInfo
                {
                    Id = (1L << 40) | (uint)i,
                    L = 34 * scale, T = (40 + i * 112) * scale, R = 104 * scale, B = (132 + i * 112) * scale, Radius = 6,
                });
        }
        Host.Generation = 1;
        Sim = new Simulation(Host, 0, 0, w, h, 0, 0, w, h - TaskbarPx, scale);
    }

    WinInfo Win(long id, float l, float t, float r, float b)
        => new() { Id = id, L = l * Scale, T = t * Scale, R = r * Scale, B = b * Scale, Radius = 8 };

    public void MoveWindow(long id, float dxPx, float dyPx)
    {
        for (int i = 0; i < Host.Wins.Count; i++)
        {
            var w = Host.Wins[i];
            if (w.Id != id) continue;
            w.L += dxPx; w.R += dxPx; w.T += dyPx; w.B += dyPx;
            Host.Wins[i] = w;
        }
        Host.Generation++;
    }

    /// Mouse position in points, y up (the simulation's own space); converted to device pixels.
    public void Mouse(float x, float y) { Host.MouseX = x * Scale; Host.MouseY = H - y * Scale; }

    public void Run(float seconds, Action<Scene, float>? each = null)
    {
        int n = (int)MathF.Round(seconds / Dt);
        for (int i = 0; i < n; i++)
        {
            each?.Invoke(this, i * Dt);
            if (++frame % 3 == 0) Host.Generation++;     // the real tracker polls 20 times a second
            Sim.Step(Dt);
        }
    }

    public void RenderOverlay(SKCanvas canvas)
    {
        canvas.Save();
        canvas.Translate(0, H);
        canvas.Scale(Scale, -Scale);
        Gfx.Begin(canvas);
        Sim.Draw(Gfx);
        canvas.Restore();
    }

    public void Save(string path)
    {
        using var surface = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;

        // wallpaper
        using (var p = new SKPaint())
        {
            p.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(W * 0.3f, H),
                new[] { new SKColor(22, 34, 62), new SKColor(40, 62, 98), new SKColor(74, 92, 120) },
                new[] { 0, 0.6f, 1 }, SKShaderTileMode.Clamp);
            c.DrawPaint(p);
        }
        // desktop icons (the overlay sits in front of them on Windows)
        using (var p = new SKPaint { IsAntialias = true })
        {
            foreach (var w in Host.Wins)
            {
                if (w.Id < (1L << 40)) continue;
                p.Color = new SKColor(240, 200, 90);
                float cx = (w.L + w.R) / 2, size = (w.R - w.L) * 0.62f;
                c.DrawRoundRect(new SKRect(cx - size / 2, w.T + 6 * Scale, cx + size / 2, w.T + 6 * Scale + size), 6 * Scale, 6 * Scale, p);
                p.Color = new SKColor(255, 255, 255, 190);
                c.DrawRect(new SKRect(w.L + 6 * Scale, w.B - 20 * Scale, w.R - 6 * Scale, w.B - 12 * Scale), p);
            }
        }

        // the weather, drawn onto its own transparent layer exactly as the overlay window gets it
        using (var layer = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            layer.Canvas.Clear(SKColors.Transparent);
            RenderOverlay(layer.Canvas);
            using var img = layer.Snapshot();
            c.DrawImage(img, 0, 0);
        }

        // app windows cover the overlay, back to front
        using (var p = new SKPaint { IsAntialias = true })
        {
            for (int i = Host.Wins.Count - 1; i >= 0; i--)
            {
                var w = Host.Wins[i];
                if (w.Id >= (1L << 40)) continue;
                var r = new SKRect(w.L, w.T, w.R, w.B);
                float rad = w.Radius * Scale;
                p.Color = new SKColor(245, 246, 248);
                c.DrawRoundRect(r, rad, rad, p);
                p.Color = new SKColor(225, 228, 234);
                c.Save();
                c.ClipRoundRect(new SKRoundRect(r, rad), antialias: true);
                c.DrawRect(new SKRect(w.L, w.T, w.R, w.T + 32 * Scale), p);
                c.Restore();
                p.Color = new SKColor(120, 126, 138);
                p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 1;
                c.DrawRoundRect(r, rad, rad, p);
                p.Style = SKPaintStyle.Fill;
            }
            // taskbar (always on top of the overlay)
            p.Color = new SKColor(28, 30, 36);
            c.DrawRect(new SKRect(0, H - TaskbarPx, W, H), p);
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }
}

static class Program
{
    static string outDir = "preview-out";

    static void Reset(Effect e, double intensity = 1, double wind = 1, double angle = 0, bool flood = false)
    {
        Settings.Effect = e; Settings.Intensity = intensity; Settings.WindStrength = wind;
        Settings.WindAngle = angle; Settings.Flood = flood; Settings.Paused = false; Settings.SolidIcons = true;
    }

    static void Shot(Scene s, string name)
    {
        string path = Path.Combine(outDir, name + ".png");
        s.Save(path);
        Console.WriteLine($"{name,-22} particles={s.Sim.ParticleCount,5} balls={s.Sim.BallCount} snowmen={s.Sim.SnowmanCount} " +
                          $"water={s.Sim.Water,6:0.0} fish={s.Sim.FishCount} bolts={s.Sim.BoltCount} tornado={s.Sim.TornadoStrength:0.00}");
    }

    static int Main(string[] args)
    {
        if (args.Length > 0) outDir = args[0];
        Directory.CreateDirectory(outDir);
        var only = args.Length > 1 ? args[1] : "";
        bool Want(string n) => only == "" || only == n;

        if (Want("snow")) Snow();
        if (Want("rain")) { Reset(Effect.Rain); var s = new Scene(); s.Run(20); Shot(s, "rain"); }
        if (Want("storm")) Storm();
        if (Want("flood")) Flood();
        if (Want("tornado")) TornadoScene();
        if (Want("dust")) { Reset(Effect.Dust); var s = new Scene(); s.Run(150); Shot(s, "dust"); }
        if (Want("sakura")) { Reset(Effect.Sakura, 2); var s = new Scene(); s.Run(240); Shot(s, "sakura"); }
        if (Want("leaves")) { Reset(Effect.Leaves, 2); var s = new Scene(); s.Run(240); Shot(s, "leaves"); }
        if (Want("fireflies"))
        {
            Reset(Effect.Fireflies, 2); var s = new Scene(); s.Mouse(700, 880); s.Run(25); Shot(s, "fireflies");
        }
        if (Want("starfall")) { Reset(Effect.Starfall, 3.5); var s = new Scene(); s.Run(21.3f); Shot(s, "starfall"); }
        if (Want("hidpi"))
        {
            Reset(Effect.Snow, 2); var s = new Scene(3840, 2160, 2); s.Run(200); Shot(s, "snow-200pct-scale");
        }
        if (Want("timing")) Timing();
        return 0;
    }

    static void Snow()
    {
        Reset(Effect.Snow, 2);
        var s = new Scene();
        s.Run(300);
        s.Sim.AddDefaultLightString();
        s.Run(6);
        Shot(s, "snow");

        // slanted wind
        Reset(Effect.Snow, 2, 2, 40);
        s.Run(30);
        Shot(s, "snow-wind");
        Reset(Effect.Snow, 2);
        s.Run(20);

        // drag a window quickly: its snow and icicles should fly off
        for (int i = 0; i < 6; i++) { s.MoveWindow(1, -30, -12); s.Run(0.05f); }
        s.Run(0.15f);
        Shot(s, "snow-window-dragged");
        s.Run(60);

        // pack three snowballs from the ground drift and stack them into a snowman
        float groundTop = s.Sim.GroundY + 14;
        float stackX = 1400;
        float[] packSeconds = { 3.2f, 2.0f, 1.2f };
        float dropY = groundTop + 60;
        for (int b = 0; b < 3; b++)
        {
            float startX = 300 + b * 260;
            s.Mouse(startX, groundTop); s.Run(0.2f);
            s.Host.Alt = true;
            float dur = packSeconds[b];
            s.Run(dur, (sc, t) => sc.Mouse(startX + 90 * MathF.Sin(t * 3), groundTop + 4));
            // carry it over to the stack, hold still, let go
            float fromX = startX;
            s.Run(1.2f, (sc, t) => sc.Mouse(fromX + (stackX - fromX) * (t / 1.2f), groundTop + 4 + (dropY - groundTop) * (t / 1.2f)));
            s.Run(0.6f, (sc, t) => sc.Mouse(stackX, dropY));
            if (b == 1) Shot(s, "snow-holding-ball");
            s.Host.Alt = false;
            s.Run(1.5f);
            dropY += 55 - b * 8;
        }
        s.Mouse(-100, -100);
        s.Run(1);
        Shot(s, "snow-snowman");

        // throw a snowball at it
        s.Mouse(500, groundTop); s.Run(0.2f);
        s.Host.Alt = true;
        s.Run(2.5f, (sc, t) => sc.Mouse(500 + 90 * MathF.Sin(t * 3), groundTop + 4));
        s.Run(0.25f, (sc, t) => sc.Mouse(500 + t * 2400, groundTop + 30 + t * 520));
        s.Host.Alt = false;
        s.Run(0.45f);
        Shot(s, "snow-thrown");
        s.Run(1.2f);
        Shot(s, "snow-after-throw");
    }

    static void Storm()
    {
        Reset(Effect.Storm, 2, 2, 15);
        var s = new Scene();
        s.Run(10);
        // run until a bolt is on screen
        for (int i = 0; i < 60 * 40 && s.Sim.BoltCount == 0; i++) s.Run(Scene.Dt);
        s.Run(0.03f);
        Shot(s, "storm-lightning");
    }

    static void Flood()
    {
        Reset(Effect.Rain, 3.5, 1, 0, flood: true);
        var s = new Scene();
        s.Run(260);
        for (int i = 0; i < 60 * 60 && !s.Sim.BoatAfloat; i++) s.Run(Scene.Dt);
        s.Run(22);
        Shot(s, "flood");
    }

    static void TornadoScene()
    {
        Reset(Effect.Tornado, 2, 1, 10);
        var s = new Scene();
        for (int i = 0; i < 60 * 90; i++)
        {
            s.Run(Scene.Dt);
            if (s.Sim.TornadoStrength > 0.95f && s.Sim.TornadoX > 700) break;
        }
        Shot(s, "tornado");
    }

    static void Timing()
    {
        Console.WriteLine();
        Console.WriteLine("Frame cost on this machine (simulate + draw one full frame):");
        foreach (var (label, w, h, scale) in new[] { ("1920x1080 at 100%", 1920, 1080, 1f), ("2560x1440 at 150%", 2560, 1440, 1.5f), ("3840x2160 at 200%", 3840, 2160, 2f) })
        {
            foreach (var (e, intensity) in new[] { (Effect.Snow, 2.0), (Effect.Storm, 2.0), (Effect.Dust, 1.0), (Effect.Fireflies, 1.0) })
            {
                Reset(e, intensity);
                var s = new Scene(w, h, scale);
                s.Run(e == Effect.Snow ? 240 : 30);
                using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
                var sw = new Stopwatch();
                double step = 0, draw = 0;
                const int n = 120;
                for (int i = 0; i < n; i++)
                {
                    sw.Restart(); s.Run(Scene.Dt); step += sw.Elapsed.TotalMilliseconds;
                    sw.Restart();
                    surface.Canvas.Clear(SKColors.Transparent);
                    s.RenderOverlay(surface.Canvas);
                    draw += sw.Elapsed.TotalMilliseconds;
                }
                Console.WriteLine($"  {label}  {e,-9} particles={s.Sim.ParticleCount,5}  simulate {step / n:0.00} ms  draw {draw / n:0.00} ms");
                if (e != Effect.Snow) continue;
                // where the snow frame's time goes
                foreach (var (what, skip) in new[] { ("no piles", 1), ("no icicles", 2), ("no flakes", 4), ("nothing", 7) })
                {
                    Simulation.DebugSkip = skip;
                    double part = 0;
                    for (int i = 0; i < 40; i++)
                    {
                        sw.Restart();
                        surface.Canvas.Clear(SKColors.Transparent);
                        s.RenderOverlay(surface.Canvas);
                        part += sw.Elapsed.TotalMilliseconds;
                    }
                    Simulation.DebugSkip = 0;
                    Console.WriteLine($"      draw with {what,-10} {part / 40:0.00} ms");
                }
            }
        }
    }
}
