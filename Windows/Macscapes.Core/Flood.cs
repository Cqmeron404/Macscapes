// Macscapes for Windows: flood mode (port of Sources/Flood.swift). Rain collects at the bottom of
// the screen and slowly rises. The water is drawn behind every window like everything else, so it
// never covers your work.

using SkiaSharp;

namespace Macscapes;

/// A fish or jellyfish that lives in the flood water.
public struct Fish
{
    public float x, y, vx, vy;
    public float size;
    public int hue;            // body colour
    public float phase;
    public int kind;           // 0 = fish, 1 = jellyfish
    public bool entered;       // false while still swimming in from a side / up from the bottom
    public readonly float Dir => vx >= 0 ? 1 : -1;
}

/// A sailboat that drifts across the flood water; a click breaks it and it sinks.
public struct Boat
{
    public float x;
    public float vx;
    public int hue;
    public float phase;
    public float size;
    public float sinking;      // < 0 sailing; >= 0 seconds since it was hit
}

public sealed partial class Simulation
{
    /// Water surface height at x (local coords), with rolling waves and ripples.
    float WaterY(float x)
    {
        float calm = Clamp(1 - water / Max(1, Bounds.Height) * 0.3f, 0.6f, 1);
        float swell = 1 + Min(2, WindK * StormBoost * 0.4f);
        return water
            + 3.2f * swell * calm * Sin(x * 0.011 + time * 1.5)
            + 1.8f * swell * Sin(x * 0.029 - time * 2.2 + 1.3)
            + 0.9f * Sin(x * 0.071 + time * 3.4);
    }

    void StepWater(float dt)
    {
        if (Settings.Flood && Rainy)
        {
            // Fill from the rain volume: slower overall, and it eases off as the pool deepens
            // (a given downpour raises a near-full screen far less than an empty one).
            float fill = 0.55f * (float)Settings.Intensity * (Effect == Effect.Rain ? 1 : 1.5f);
            float ease = Clamp(1 - water / (Bounds.Height * 0.9f), 0.12f, 1);
            water = Min(Bounds.MaxY - 6, Max(water, 0) + fill * ease * dt);
        }
        else if (water > -12)
        {
            water -= dt * 30;          // drains away when the rain stops or flood mode is off
        }
        ripples.RemoveAll(r => time - r.t > 1.3);
        StepFish(dt);
    }

    public void DrainWater() { water = -12; ripples.Clear(); fish.Clear(); boat = null; }

    void AddRipple(float x)
    {
        if (ripples.Count < 90) ripples.Add((x, time));
    }

    // MARK: fish & sea creatures

    void StepFish(float dt)
    {
        float depth = water - GroundY;
        if (!(water > 0 && depth > 36)) { if (fish.Count > 0) fish.Clear(); return; }
        int target = Math.Min(14, Math.Max(1, (int)(depth * Bounds.Width / 90000)));

        // Let them swim in one at a time rather than popping into existence.
        if (fish.Count < target)
        {
            fishAcc += dt;
            if (fishAcc > 0.7f)
            {
                fishAcc = 0;
                if (RndInt(0, 4) == 0)                          // a jellyfish rises up from the bottom
                {
                    float s = Rnd(9, 16);
                    fish.Add(new Fish
                    {
                        x = Rnd(s, Bounds.Width - s), y = GroundY + s * 0.6f,
                        vx = 0, vy = Rnd(45, 95), size = s,
                        hue = RndInt(0, 3), phase = Rnd(0, Pi * 2), kind = 1,
                    });
                }
                else                                            // a fish swims in from a side
                {
                    float s = Rnd(6, 15);
                    bool fromLeft = Coin();
                    fish.Add(new Fish
                    {
                        x = fromLeft ? -s - 6 : Bounds.Width + s + 6,
                        y = Rnd(GroundY + 14, Max(GroundY + 16, water - 18)),
                        vx = (fromLeft ? 1 : -1) * Rnd(22, 48), size = s,
                        hue = RndInt(0, 3), phase = Rnd(0, Pi * 2), kind = 0,
                    });
                }
            }
        }
        while (fish.Count > target + 2) fish.RemoveAt(0);

        for (int i = 0; i < fish.Count; i++)
        {
            var f = fish[i];
            if (f.kind == 0)                                    // fish swim side to side
            {
                f.x += f.vx * dt;
                f.y += Sin(time * 2 + f.phase) * 8 * dt;
                if (f.entered)
                {
                    if (f.x < f.size) { f.x = f.size; f.vx = Abs(f.vx); }
                    if (f.x > Bounds.Width - f.size) { f.x = Bounds.Width - f.size; f.vx = -Abs(f.vx); }
                    if (Rnd(0, 1) < dt * 0.18f) f.vx = -f.vx;   // occasional turn
                }
                else if (f.x > f.size && f.x < Bounds.Width - f.size)
                {
                    f.entered = true;                           // fully on-screen now; start patrolling
                }
            }
            else                                                // jellyfish rise, then bob and drift
            {
                if (!f.entered)
                {
                    f.y += f.vy * dt;
                    f.vy *= 1 - 0.7f * dt;
                    f.x += Sin(time * 0.5 + f.phase) * 8 * dt;
                    if (f.vy < 14) f.entered = true;
                }
                else
                {
                    f.y += Sin(time * 1.1 + f.phase) * 16 * dt;
                    f.x += Sin(time * 0.5 + f.phase * 1.3) * 12 * dt;
                }
                f.x = Clamp(f.x, f.size, Bounds.Width - f.size);
            }
            float top = WaterY(f.x) - f.size * 0.9f, bot = GroundY + f.size * 0.6f;
            if (f.y > top) f.y = top;
            if (f.y < bot) f.y = bot;
            fish[i] = f;
        }
        StepBoat(dt);
    }

    // MARK: sailboat

    void StepBoat(float dt)
    {
        if (!(water > 0 && water - GroundY > 70)) { boat = null; return; }
        if (boat is { } b)
        {
            if (b.sinking >= 0)                                 // broken: sink, bubble, then vanish
            {
                b.sinking += dt;
                if (b.sinking > 0.2f && ripples.Count < 90 && Rnd(0, 1) < dt * 10)
                    ripples.Add((b.x + Rnd(-b.size, b.size), time));
                if (b.sinking > 4) { boat = null; nextBoat = Rnd(12, 30); return; }
                boat = b;
            }
            else                                                // sailing across
            {
                b.x += b.vx * dt;
                if ((b.vx > 0 && b.x > Bounds.Width + b.size * 2) || (b.vx < 0 && b.x < -b.size * 2))
                {
                    boat = null; nextBoat = Rnd(10, 22); return;
                }
                boat = b;
            }
        }
        else
        {
            nextBoat -= dt;
            if (nextBoat <= 0)
            {
                float s = Rnd(26, 40);
                bool fromLeft = Coin();
                boat = new Boat
                {
                    x = fromLeft ? -s : Bounds.Width + s,
                    vx = (fromLeft ? 1 : -1) * Rnd(14, 26),
                    hue = RndInt(0, 3), phase = Rnd(0, Pi * 2), size = s, sinking = -1,
                };
            }
        }
    }

    /// A left-click that lands on the boat breaks it.
    void ClickAt(SKPoint p)
    {
        if (boat is not { } b || !(b.sinking < 0) || !(water > 0)) return;
        float surface = WaterY(b.x);
        var box = new Rect(b.x - b.size, surface - b.size * 0.5f, b.size * 2, b.size * 2.3f);
        if (box.Contains(p)) { b.sinking = 0; boat = b; }
    }

    static readonly Col[] SailCols =
    {
        new(0.96f, 0.96f, 0.98f), new(0.86f, 0.30f, 0.28f), new(0.30f, 0.55f, 0.85f), new(0.95f, 0.82f, 0.35f),
    };

    void DrawBoat(Gfx g)
    {
        if (boat is not { } b || !(water > 0)) return;
        float s = b.size;
        float brk = b.sinking >= 0 ? Min(1, b.sinking * 1.0f) : 0;
        float sink = b.sinking >= 0 ? MathF.Pow(b.sinking / 4, 1.4f) * (s * 1.6f + 70) : 0;
        float bob = Sin(time * 1.3 + b.phase) * 2;
        float cx = b.x, cy = WaterY(b.x) - sink + bob;
        float alpha = b.sinking >= 0 ? Max(0, 1 - b.sinking / 4) : 1;
        var hull = new Col(0.45f, 0.28f, 0.16f);
        var hullDark = new Col(0.32f, 0.2f, 0.11f);
        g.Save(); g.Translate(cx, cy); g.Alpha(alpha);

        void HullHalf(float sign)
        {
            g.Save();
            g.Rotate(sign * brk * 0.7f);              // halves swing apart when broken
            g.Translate(0, -brk * s * 0.15f);
            g.FillColor(hull);
            g.Move(0, 0);
            g.Line(sign * s, 0);
            g.Line(sign * s * 0.7f, -s * 0.42f);
            g.Line(0, -s * 0.42f);
            g.Close(); g.FillPath();
            g.FillColor(hullDark);
            g.FillRect(Min(0, sign * s), -3, s, 3);
            g.Restore();
        }
        HullHalf(1); HullHalf(-1);

        // mast + sails fall over as it breaks
        g.Save();
        g.Rotate(brk * 1.1f * (b.vx >= 0 ? 1 : -1));
        g.StrokeColor(hullDark); g.LineWidth(2); g.RoundCap();
        g.Move(0, 0); g.Line(0, s * 1.7f); g.StrokePath();
        var sail = SailCols[b.hue % 4];
        g.FillColor(sail);
        g.Move(s * 0.12f, s * 1.62f);
        g.Line(s * 0.12f, s * 0.12f);
        g.Quad(s * 0.95f, s * 0.22f, s * 0.55f, s * 0.1f);
        g.Close(); g.FillPath();
        g.FillColor(sail.WithAlpha(0.8f));
        g.Move(-s * 0.08f, s * 1.45f);
        g.Line(-s * 0.08f, s * 0.12f);
        g.Line(-s * 0.72f, s * 0.18f);
        g.Close(); g.FillPath();
        g.Restore();

        g.Restore();
    }

    static readonly Col[] FishCols =
    {
        new(0.98f, 0.55f, 0.20f, 0.9f),    // clownfish orange
        new(0.80f, 0.84f, 0.90f, 0.85f),   // silver
        new(0.30f, 0.68f, 0.95f, 0.85f),   // blue
        new(0.96f, 0.84f, 0.32f, 0.9f),    // yellow
    };

    void DrawCreatures(Gfx g)
    {
        foreach (var f in fish)
        {
            if (f.kind == 0) DrawFish(g, f); else DrawJelly(g, f);
        }
    }

    void DrawFish(Gfx g, in Fish f)
    {
        float s = f.size;
        var col = FishCols[f.hue % 4];
        g.Save();
        g.Translate(f.x, f.y); g.Scale(f.Dir, 1);
        // tail
        g.FillColor(col.WithAlpha(0.6f));
        g.Move(-s * 0.7f, 0);
        g.Line(-s * 1.25f, s * 0.5f);
        g.Line(-s * 1.25f, -s * 0.5f);
        g.Close(); g.FillPath();
        // body
        g.FillColor(col);
        g.FillEllipse(-s * 0.8f, -s * 0.45f, s * 1.7f, s * 0.9f);
        // top fin
        g.FillColor(col.WithAlpha(0.55f));
        g.Move(-s * 0.2f, s * 0.35f);
        g.Quad(s * 0.4f, s * 0.3f, s * 0.1f, s * 0.85f);
        g.FillPath();
        // eye
        g.FillColor(new Col(0.08f, 0.1f, 0.14f, 0.95f));
        g.FillEllipse(s * 0.48f, -s * 0.08f, s * 0.2f, s * 0.2f);
        g.Restore();
    }

    void DrawJelly(Gfx g, in Fish f)
    {
        float s = f.size;
        float pulse = 1 + 0.12f * Sin(time * 3 + f.phase);
        g.Save();
        g.Translate(f.x, f.y);
        g.FillColor(new Col(0.74f, 0.55f, 0.95f, 0.42f));
        // bell (upper half-ellipse)
        g.Move(-s * pulse, 0);
        g.Curve(s * pulse, 0, -s * pulse, s * 1.3f, s * pulse, s * 1.3f);
        g.Close(); g.FillPath();
        // tentacles
        g.StrokeColor(new Col(0.8f, 0.6f, 1, 0.35f)); g.LineWidth(1.2f); g.RoundCap();
        for (int k = 0; k < 5; k++)
        {
            float tx = (-s * 0.7f) + k * s * 0.35f;
            g.Move(tx, 0);
            for (int seg = 1; seg <= 4; seg++)
            {
                float yy = -seg * s * 0.4f;
                float xx = tx + Sin(time * 4 + f.phase + seg * 0.9f + k) * s * 0.18f;
                g.Line(xx, yy);
            }
        }
        g.StrokePath();
        g.Restore();
    }

    /// Handles a particle at/below the water line. Returns true when the particle was consumed or placed.
    bool HandleWater(ref P p, float py, List<P> outp)
    {
        if (!(water > 0)) return false;
        float wy = WaterY(p.x);
        if (!(p.y < wy)) return false;
        if (Rainy && p.hue >= 20 && p.kind == Kind.Main)      // leaves, twigs and paper float
        {
            p.y = wy; p.vy = 0; p.vx *= 0.96f;
            p.rot += Sin(time * 2 + p.phase) * 0.01f;
            if (!float.IsFinite(p.maxLife)) p.maxLife = p.life + 30;
            outp.Add(p);
            return true;
        }
        if (p.kind == Kind.Runoff)                            // trickle reaches the water: absorbed
        {
            AddRipple(p.x);
            water = Min(Bounds.MaxY - 6, water + 0.02f);
            return true;
        }
        if (p.kind == Kind.Main && py >= wy - 1)
        {
            AddRipple(p.x);
            if (Rnd(0, 1) < 0.25f)
            {
                outp.Add(new P(p.x, wy + 1, Rnd(-40, 40), Rnd(50, 110), Rnd(0.7f, 1.2f))
                         { maxLife = 0.35f, kind = Kind.Splash });
            }
        }
        return true;                                           // everything else disappears into the water
    }

    static readonly Grad WaterRainGrad = new(
        new[] { new Col(0.36f, 0.62f, 0.86f, 0.50f), new Col(0.14f, 0.30f, 0.50f, 0.62f), new Col(0.05f, 0.14f, 0.28f, 0.78f) },
        new[] { 0, 0.35f, 1 });
    static readonly Grad WaterStormGrad = new(
        new[] { new Col(0.30f, 0.46f, 0.58f, 0.50f), new Col(0.14f, 0.30f, 0.50f, 0.62f), new Col(0.05f, 0.14f, 0.28f, 0.78f) },
        new[] { 0, 0.35f, 1 });

    readonly SKPath waterPath = new(), waterLine = new();

    void DrawWater(Gfx g)
    {
        if (!(water > 0)) return;
        float w = Bounds.Width;
        var path = waterPath; path.Reset();
        var line = waterLine; line.Reset();
        path.MoveTo(0, 0);
        bool first = true;
        for (float x = 0; x <= w + 6; x += 6)
        {
            float y = WaterY(x);
            path.LineTo(x, y);
            if (first) { line.MoveTo(x, y); first = false; } else line.LineTo(x, y);
        }
        path.LineTo(w, 0); path.Close();

        g.Save();
        g.ClipP(path);
        g.LinearGradient(Effect != Effect.Rain ? WaterStormGrad : WaterRainGrad, 0, water + 6, 0, Max(0, water - 500));
        // fish and sea creatures (clipped to the water body)
        DrawCreatures(g);

        // bubbles
        g.StrokeColor(new Col(0.85f, 0.95f, 1, 0.35f)); g.LineWidth(1);
        int n = (int)(w / 55);
        for (int k = 0; k < n; k++)
        {
            float fk = k;
            float speed = 0.04f + (fk * 0.37f) % 1 * 0.06f;
            double fyd = (time * speed + fk * 0.13) % 1.0;
            if (fyd < 0) fyd += 1;
            float y = (float)fyd * water;
            float bx = (fk * 0.618f) % 1 * w + Sin(time * 1.3 + fk) * 6;
            if (y < WaterY(bx) - 6)
            {
                float r = 1.5f + (fk * 0.71f) % 1 * 2.5f;
                g.StrokeEllipse(bx - r, y - r, r * 2, r * 2);
            }
        }
        g.Restore();

        // surface highlight
        g.StrokeColor(new Col(0.85f, 0.95f, 1, 0.55f)); g.LineWidth(1.6f);
        g.StrokeP(line);
        // ripples where drops land
        g.LineWidth(1);
        foreach (var r in ripples)
        {
            float a = (float)(time - r.t);
            float rad = 3 + a * 34;
            float alpha = Max(0, 1 - a / 1.3f) * 0.5f;
            g.StrokeColor(new Col(0.9f, 0.97f, 1, alpha));
            float y = WaterY(r.x);
            g.StrokeEllipse(r.x - rad, y - rad * 0.16f, rad * 2, rad * 0.32f);
        }
    }
}
