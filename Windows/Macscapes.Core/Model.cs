// Macscapes for Windows: shared model types. A line-for-line port of the Swift model in
// Sources/main.swift. Everything here is platform neutral: simulation space is "points"
// (device pixels divided by the monitor's DPI scale), local to one screen, with y pointing UP.

global using static Macscapes.U;
using SkiaSharp;

namespace Macscapes;

public static class U
{
    static readonly Random Rng = new();

    public const float Pi = MathF.PI;

    public static float Rnd(float a, float b) => a + (float)Rng.NextDouble() * (b - a);
    public static bool Coin() => Rng.Next(2) == 0;
    /// Inclusive on both ends, like Swift's Int.random(in: a...b).
    public static int RndInt(int a, int b) => Rng.Next(a, b + 1);

    public static float Clamp(float v, float lo, float hi) => MathF.Min(MathF.Max(v, lo), hi);
    public static int Clamp(int v, int lo, int hi) => Math.Min(Math.Max(v, lo), hi);

    // Time is kept as a double (the app runs for days); trig helpers take doubles and hand back floats.
    public static float Sin(double x) => (float)Math.Sin(x);
    public static float Cos(double x) => (float)Math.Cos(x);
    public static float Hypot(float x, float y) => MathF.Sqrt(x * x + y * y);
    public static float Abs(float x) => MathF.Abs(x);
    public static float Min(float a, float b) => MathF.Min(a, b);
    public static float Max(float a, float b) => MathF.Max(a, b);
}

public enum Effect { Snow, Rain, Storm, Tornado, Dust, Sakura, Leaves, Fireflies, Starfall }

public static class EffectInfo
{
    public static readonly Effect[] All =
    {
        Effect.Snow, Effect.Rain, Effect.Storm, Effect.Tornado, Effect.Dust,
        Effect.Sakura, Effect.Leaves, Effect.Fireflies, Effect.Starfall,
    };

    public static string Title(this Effect e) => e switch
    {
        Effect.Snow => "Snow",
        Effect.Rain => "Rain",
        Effect.Storm => "Thunderstorm",
        Effect.Tornado => "Tornado",
        Effect.Sakura => "Sakura",
        Effect.Leaves => "Autumn Leaves",
        Effect.Fireflies => "Fireflies",
        Effect.Starfall => "Starfall",
        Effect.Dust => "Dust Storm",
        _ => e.ToString(),
    };
}

/// Live settings. The Windows shell loads these at start and saves them when the menu changes one.
public static class Settings
{
    public static Effect Effect = Effect.Snow;
    public static double Intensity = 1;
    public static bool SolidIcons = true;
    /// 0 = calm … 3 = gale. Scales gusts for every effect.
    public static double WindStrength = 1;
    /// Degrees from vertical, -60 (blowing left) to 60 (blowing right). Tilts everything that falls.
    public static double WindAngle = 0;
    /// Rain effects slowly fill the screen with water.
    public static bool Flood = false;
    public static bool Paused = false;
}

/// A solid shape on screen (an app window or a desktop icon), in GLOBAL device pixels with y DOWN,
/// exactly as Windows reports it. Each Simulation converts into its own screen's local points.
public struct WinInfo
{
    /// Ids at or above this are desktop icons; below it they are window handles.
    public const long IconIdBase = 1L << 40;
    public long Id;
    public float L, T, R, B;
    public float Radius;          // visible corner radius, in points
}

/// What the simulation needs from the operating system.
public interface IHost
{
    /// Front-to-back.
    IReadOnlyList<WinInfo> Windows { get; }
    int Generation { get; }
    float PollDT { get; }
    void RefreshIfNeeded();

    float MouseX { get; }         // global device pixels, y down
    float MouseY { get; }
    bool LeftButton { get; }
    bool Alt { get; }             // Alt is held (the Windows stand-in for the Mac's Option key)
    bool OtherModifiers { get; }  // Ctrl, Shift or the Windows key is held
    bool LowPower { get; }
}

/// CGRect stand-in: origin at the bottom-left, y up.
public readonly struct Rect
{
    public readonly float X, Y, W, H;
    public Rect(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }

    public float MinX => X;
    public float MaxX => X + W;
    public float MinY => Y;
    public float MaxY => Y + H;
    public float Width => W;
    public float Height => H;

    public bool Contains(float px, float py) => px >= X && px < X + W && py >= Y && py < Y + H;
    public bool Contains(SKPoint p) => Contains(p.X, p.Y);
    public bool Contains(Rect r) => r.X >= X && r.MaxX <= MaxX && r.Y >= Y && r.MaxY <= MaxY;
    public bool Intersects(Rect r) => r.X < MaxX && r.MaxX > X && r.Y < MaxY && r.MaxY > Y;
    public Rect Inset(float dx, float dy) => new(X + dx, Y + dy, W - 2 * dx, H - 2 * dy);
}

public enum Kind { Main, Splash, Spark, Debris, Runoff }   // debris hue: 0 carrot, 1 hat, 2 stick, 3 coal

public struct P
{
    public float x, y, vx, vy;
    public float size;
    public float rot, vrot;
    public float phase;
    public float life;
    public float maxLife;
    public int hue;
    public Kind kind;
    public long ignoreID;
    public float ignoreT;

    public P(float x, float y, float vx, float vy, float size)
    {
        this.x = x; this.y = y; this.vx = vx; this.vy = vy; this.size = size;
        rot = 0; vrot = 0;
        phase = Rnd(0, Pi * 2);
        life = 0;
        maxLife = float.PositiveInfinity;
        hue = 0;
        kind = Kind.Main;
        ignoreID = long.MinValue;
        ignoreT = 0;
    }
}

/// A petal / leaf lying on a surface, relative to the surface.
public struct Rest
{
    public float dx, dy;
    public float rot, size;
    public int hue;
    public float age;
}

public sealed class Pile
{
    public const float Col = 3;

    public readonly long Id;
    public Rect Rect;
    public float[] H;
    public List<Rest> Rests = new();
    public readonly bool IsGround;
    public float Radius;
    readonly float seed = Rnd(0, 100);
    float[] capNoise = Array.Empty<float>();    // per-column height multiplier, so snow lies unevenly
    public List<Icicle> Icicles = new();        // icicles growing from this pile's bottom edge

    public Pile(long id, Rect rect, float radius = 0, bool ground = false)
    {
        Id = id; Rect = rect; IsGround = ground; Radius = radius;
        H = new float[Math.Max(1, (int)MathF.Ceiling(rect.Width / Col))];
        BuildNoise();
    }

    /// Layered value noise in roughly [0.55, 1.3] so drifts build to varied heights, not a flat line.
    void BuildNoise()
    {
        capNoise = new float[H.Length];
        for (int i = 0; i < H.Length; i++)
        {
            float x = i;
            float v = 0.5f
                + 0.26f * MathF.Sin(x * 0.055f + seed)
                + 0.15f * MathF.Sin(x * 0.17f + seed * 1.7f)
                + 0.09f * MathF.Sin(x * 0.41f + seed * 2.9f);
            capNoise[i] = Clamp(0.5f + v * 0.62f, 0.5f, 1.3f);
        }
    }

    /// How far the rounded top corner dips below the flat top edge at x.
    public float Drop(float x)
    {
        if (Radius <= 0) return 0;
        float R = Min(Radius, Rect.Width / 2);
        float d = Min(x - Rect.MinX, Rect.MaxX - x);
        if (d >= R) return 0;
        float k = R - Max(0, d);
        return R - MathF.Sqrt(Max(0, R * R - k * k));
    }

    /// Top of the shape itself (no pile) at x.
    public float Base(float x) => Rect.MaxY - Drop(x);

    public void Reset(Rect r)
    {
        Rect = r;
        H = new float[Math.Max(1, (int)MathF.Ceiling(r.Width / Col))];
        Rests.Clear();
        BuildNoise();
    }

    public int Index(float x) => Clamp((int)((x - Rect.MinX) / Col), 0, H.Length - 1);
    public float HeightAt(float x) => H[Index(x)];

    public float Cap(int i, float maxH)
    {
        float noise = capNoise.Length == 0 ? 1 : capNoise[Math.Min(i, capNoise.Length - 1)];
        if (IsGround) return maxH * noise;
        // Thin out over the curved corners: snow can't stack on a steep slope.
        float d = Math.Min(i, H.Length - 1 - i) * Col + Col / 2;
        float R = Max(Radius, 4);
        return maxH * noise * Clamp((d - R * 0.35f) / (R * 0.9f + 4), 0, 1);
    }

    static readonly float[] SnowKernel = { 0.25f, 0.6f, 1, 0.6f, 0.25f };

    public void AddSnow(float x, float amt, float maxH)
    {
        int i = Index(x);
        for (int k = -2; k <= 2; k++)
        {
            int j = i + k;
            if (j < 0 || j >= H.Length) continue;
            H[j] = Min(Cap(j, maxH), H[j] + amt * SnowKernel[k + 2] * 0.32f);
        }
    }

    public bool AddRest(float x, float size, int hue, float maxH)
    {
        int i = Index(x);
        if (!(H[i] < Cap(i, maxH))) return false;
        Rests.Add(new Rest
        {
            dx = x - Rect.MinX, dy = H[i] + size * 0.15f - Drop(x),
            rot = Rnd(-0.6f, 0.6f) + (Coin() ? 0 : Pi), size = size, hue = hue,
        });
        for (int k = -1; k <= 1; k++)
        {
            int j = i + k;
            if (j >= 0 && j < H.Length) H[j] = Min(Cap(j, maxH), H[j] + size * (k == 0 ? 0.3f : 0.15f));
        }
        if (Rests.Count > 450) Rests.RemoveRange(0, Rests.Count - 450);
        return true;
    }

    public void Relax(float threshold = 1.6f, float strength = 0.3f)
    {
        if (H.Length <= 1) return;
        for (int i = 1; i < H.Length; i++)
        {
            float d = H[i] - H[i - 1];
            if (Abs(d) > threshold)
            {
                float m = (Abs(d) - threshold) * strength * (d > 0 ? 1 : -1);
                H[i] -= m; H[i - 1] += m;
            }
        }
    }

    public void Decay(float amount)
    {
        for (int i = 0; i < H.Length; i++)
            if (H[i] > 0) H[i] = Max(0, H[i] - amount);
    }

    public bool AnyAbove(float v)
    {
        for (int i = 0; i < H.Length; i++) if (H[i] > v) return true;
        return false;
    }
}
