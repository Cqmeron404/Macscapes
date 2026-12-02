// Macscapes for Windows: icicles (port of Sources/Icicles.swift). They slowly grow down from the
// bottom edge of windows while it is snowing, melt back in warmer weather, and break off and fall
// when the cursor drags across them or the window is moved.

using SkiaSharp;

namespace Macscapes;

public struct Icicle
{
    public float dx;         // x offset from the pile's left edge
    public float len;
    public float maxLen;
    public float w;
    public float rate;       // growth speed (pt/sec)
    public float phase;
}

/// An icicle that has broken loose and is falling.
public struct IceShard
{
    public float x, y;       // centre
    public float vx, vy;
    public float len, w;
    public float rot, vrot;
}

public sealed partial class Simulation
{
    void SeedIcicles(Pile pile)
    {
        float w = pile.Rect.Width;
        float x = Rnd(6, 22);
        while (x < w - 6)
        {
            pile.Icicles.Add(new Icicle
            {
                dx = x, maxLen = Rnd(6, 30), w = Rnd(2.4f, 4.2f),
                rate = Rnd(0.4f, 1.1f), phase = Rnd(0, Pi * 2),
            });
            x += Rnd(11, 32);
        }
    }

    /// Knock every icicle off a pile (used when the window moves).
    void BreakIcicles(Pile pile, float vx = 0, float vy = 0)
    {
        if (pile.Icicles.Count == 0) return;
        float fx = Clamp(vx, -1400, 1400), fy = Clamp(vy, -1400, 1400);
        foreach (var ic in pile.Icicles)
        {
            if (!(ic.len > 1.2f)) continue;
            iceFalls.Add(new IceShard
            {
                x = pile.Rect.MinX + ic.dx, y = pile.Rect.MinY - ic.len / 2,
                vx = fx * 0.3f + Rnd(-30, 30), vy = Min(0, fy * 0.25f) - Rnd(0, 40),
                len = ic.len, w = ic.w, rot = 0, vrot = Rnd(-5, 5),
            });
        }
        pile.Icicles.Clear();
    }

    void StepIcicles(float dt)
    {
        bool cold = Effect == Effect.Snow;
        float speed = (float)Settings.Intensity;
        float mSpeed = Hypot(mouseVel.X, mouseVel.Y);
        foreach (var pile in order)
        {
            if (pile.IsGround) continue;
            var ics = pile.Icicles;
            // Too small to carry icicles, or a desktop icon (they would hang over its name).
            if (pile.Rect.Width < 60 || pile.Rect.Height < 40 || pile.Id >= IconIdBase)
            {
                if (ics.Count > 0) ics.Clear();
                continue;
            }
            if (cold)
            {
                if (ics.Count == 0) SeedIcicles(pile);
                for (int i = 0; i < ics.Count; i++)
                {
                    var ic = ics[i];
                    ic.len = Min(ic.maxLen, ic.len + ic.rate * speed * dt);
                    ics[i] = ic;
                }
            }
            else if (ics.Count > 0)
            {
                for (int i = 0; i < ics.Count; i++)
                {
                    var ic = ics[i];
                    ic.len = Max(0, ic.len - 5 * dt);
                    ics[i] = ic;
                }
                ics.RemoveAll(ic => ic.len <= 0.2f);
            }
            // drag the cursor across them and they snap off
            if (ics.Count > 0 && mSpeed > 12)
            {
                float topY = pile.Rect.MinY;
                float left = pile.Rect.MinX;
                ics.RemoveAll(ic =>
                {
                    if (!(ic.len > 3)) return false;
                    float x = left + ic.dx;
                    if (!(mouse.X > x - ic.w - 3 && mouse.X < x + ic.w + 3
                          && mouse.Y < topY + 4 && mouse.Y > topY - ic.len - 4)) return false;
                    iceFalls.Add(new IceShard
                    {
                        x = x, y = topY - ic.len / 2,
                        vx = mouseVel.X * 0.18f + Rnd(-20, 20),
                        vy = -Rnd(10, 50), len = ic.len, w = ic.w, rot = 0, vrot = Rnd(-6, 6),
                    });
                    return true;
                });
            }
        }
        StepIceFalls(dt);
    }

    readonly List<IceShard> iceKept = new();

    void StepIceFalls(float dt)
    {
        if (iceFalls.Count == 0) return;
        iceKept.Clear();
        foreach (var shard in iceFalls)
        {
            var s = shard;
            s.vy -= 1500 * dt;
            s.vx *= 1 - 0.25f * dt;
            s.x += s.vx * dt; s.y += s.vy * dt;
            s.rot += s.vrot * dt;
            float surface = water > 0 ? WaterY(s.x) : GroundY;
            if (s.y - s.len / 2 <= surface)               // tip reached the ground / water
            {
                ShatterIce(s.x, surface + 2, s.len);
                if (water > 0) AddRipple(s.x);
                continue;
            }
            if (s.y < -80 || s.x < -80 || s.x > Bounds.MaxX + 80) continue;
            iceKept.Add(s);
        }
        iceFalls.Clear();
        iceFalls.AddRange(iceKept);
    }

    void ShatterIce(float px, float py, float len)
    {
        int n = Math.Min(16, (int)(len / 3) + 3);
        for (int k = 0; k < n; k++)
        {
            float a = Rnd(0.2f, Pi - 0.2f), s = Rnd(40, 170);
            particles.Add(new P(px, py, Cos(a) * s, Sin(a) * s * 0.7f, Rnd(1.2f, 2.6f))
                          { maxLife = Effect == Effect.Snow ? float.PositiveInfinity : 0.6f });
        }
    }

    // MARK: drawing

    static void IcicleBody(SKPath path, float cx, float topY, float len, float w, float wob)
    {
        float ht = w * 0.5f;
        path.MoveTo(cx - ht, topY);
        path.Quad(cx + wob, topY - len, cx - ht * 0.7f + wob * 0.4f, topY - len * 0.55f);
        path.Quad(cx + ht, topY, cx + ht * 0.7f + wob * 0.4f, topY - len * 0.55f);
        path.Close();
    }

    readonly SKPath iceBodies = new(), iceHighlights = new(), iceTops = new(), iceTips = new();

    void DrawIcicles(Gfx g)
    {
        SKPath bodies = iceBodies, highlights = iceHighlights, tops = iceTops, tips = iceTips;
        // One batch per window: a soft shadow is blurred over the batch's bounding box, so a single
        // batch spanning every window on screen would blur most of the screen each frame.
        foreach (var pile in order)
        {
            if (pile.IsGround || pile.Icicles.Count == 0) continue;
            bodies.Reset(); highlights.Reset(); tops.Reset(); tips.Reset();
            bool any = false;
            var r = pile.Rect;
            foreach (var ic in pile.Icicles)
            {
                if (!(ic.len > 0.6f)) continue;
                any = true;
                float x = r.MinX + Min(Max(ic.dx, 2), r.Width - 2);
                float topY = r.MinY;
                float w = ic.w * Clamp(ic.len / 6, 0.45f, 1);     // thin when young, fattening as it grows
                float wob = Sin(ic.phase) * Min(2.5f, ic.len * 0.05f);
                IcicleBody(bodies, x, topY, ic.len, w, wob);
                if (ic.len > 3)
                {
                    // glassy streak down the front
                    highlights.MoveTo(x - w * 0.16f, topY - 1);
                    highlights.Quad(x - w * 0.04f + wob, topY - ic.len * 0.82f, x - w * 0.2f, topY - ic.len * 0.42f);
                    highlights.Quad(x + w * 0.04f, topY - 1, x - w * 0.02f, topY - ic.len * 0.42f);
                    highlights.Close();
                    tips.Ellipse(x + wob - 0.9f, topY - ic.len - 0.9f, 1.8f, 1.8f);
                }
                tops.Ellipse(x - w * 0.75f, topY - 1.4f, w * 1.5f, 3.2f);
            }
            if (any) DrawIceShapes(g, bodies, highlights, tops, tips);
        }

        // falling shards
        foreach (var s in iceFalls)
        {
            g.Save();
            g.Translate(s.x, s.y); g.Rotate(s.rot);
            bodies.Reset(); highlights.Reset(); tops.Reset(); tips.Reset();
            IcicleBody(bodies, 0, s.len / 2, s.len, s.w, 0);
            DrawIceShapes(g, bodies, highlights, tops, tips);
            g.Restore();
        }
    }

    void DrawIceShapes(Gfx g, SKPath bodies, SKPath highlights, SKPath tops, SKPath tips)
    {
        g.Save();
        g.Shadow(0, -1.5f, 2.5f, new Col(0.45f, 0.6f, 0.82f, 0.35f));
        g.FillColor(new Col(0.74f, 0.86f, 0.97f, 0.5f));
        g.FillP(bodies);
        g.Restore();
        // crisp icy rim
        g.StrokeColor(new Col(0.88f, 0.95f, 1, 0.6f));
        g.LineWidth(0.7f); g.RoundJoin(); g.StrokeP(bodies);
        // frosted base, glassy streak, tip glints
        g.FillColor(new Col(1, 1, 1, 0.5f));
        g.FillP(tops);
        g.FillColor(new Col(1, 1, 1, 0.4f));
        g.FillP(highlights);
        g.FillColor(new Col(1, 1, 1, 0.85f));
        g.FillP(tips);
    }
}
