// Macscapes for Windows: green-corded Christmas lights the user hangs wherever they want
// (port of Sources/Lights.swift).
//
//   • Alt-drag across empty space to string lights between two points.
//   • The cord hangs as one natural droop; it swings, sways in the wind and settles (verlet rope).
//   • Alt-drag an attach point (a nail) to move it. Alt-click the cord to pin a new attach point there.
//   • Alt-click a nail to remove it (removing an end nail removes the whole string); or Clear from the menu.
//
// Drawn with everything else at desktop level, so the strings never cover window content.

using SkiaSharp;

namespace Macscapes;

/// A string of lights: user-placed attach points, plus a simulated cord (verlet nodes) between them.
public sealed class LightString
{
    public List<SKPoint> Anchors;             // pinned attach points, in order (≥2)
    public List<SKPoint> Nodes = new();       // simulated cord points
    List<SKPoint> prev = new();               // previous positions (verlet integration)
    List<int> anchorOf = new();               // node → anchor index it's pinned to, or -1 if free
    public float Seed;
    public int HueOffset;
    public float LightSnow;
    public const float Seg = 9;               // cord node spacing (rest length)

    public LightString(List<SKPoint> anchors, float seed, int hueOffset)
    {
        Anchors = anchors; Seed = seed; HueOffset = hueOffset;
        Rebuild();
    }

    /// Lay out the cord along the anchors with enough slack to droop, starting pre-sagged.
    public void Rebuild()
    {
        Nodes = new List<SKPoint>(); anchorOf = new List<int>();
        const float sag = 1.3f;
        for (int i = 0; i < Anchors.Count - 1; i++)
        {
            SKPoint a = Anchors[i], b = Anchors[i + 1];
            float d = Max(1, Hypot(b.X - a.X, b.Y - a.Y));
            int count = Math.Max(2, (int)((d * sag) / Seg));
            for (int k = 0; k < count; k++)
            {
                if (i > 0 && k == 0) continue;          // shared anchor node already present
                float t = (float)k / (count - 1);
                float x = a.X + (b.X - a.X) * t;
                float y = a.Y + (b.Y - a.Y) * t - MathF.Sin(t * Pi) * d * 0.22f;
                Nodes.Add(new SKPoint(x, y));
                anchorOf.Add(k == 0 ? i : (k == count - 1 ? i + 1 : -1));
            }
        }
        prev = new List<SKPoint>(Nodes);
    }

    public void Step(float dt, float gravity, float windX)
    {
        if (Nodes.Count <= 1) return;
        for (int n = 0; n < Nodes.Count; n++)
        {
            if (anchorOf[n] >= 0) { Nodes[n] = Anchors[anchorOf[n]]; prev[n] = Nodes[n]; continue; }
            float vx = (Nodes[n].X - prev[n].X) * 0.985f;
            float vy = (Nodes[n].Y - prev[n].Y) * 0.985f;
            prev[n] = Nodes[n];
            Nodes[n] = new SKPoint(Nodes[n].X + vx + windX * dt * dt, Nodes[n].Y + vy - gravity * dt * dt);
        }
        for (int iter = 0; iter < 5; iter++)
        {
            for (int s = 0; s < Nodes.Count - 1; s++)
            {
                bool pinA = anchorOf[s] >= 0, pinB = anchorOf[s + 1] >= 0;
                float dx = Nodes[s + 1].X - Nodes[s].X, dy = Nodes[s + 1].Y - Nodes[s].Y;
                float d = Max(0.001f, Hypot(dx, dy));
                float diff = (d - Seg) / d;
                float mA = pinA ? 0 : (pinB ? 1 : 0.5f);
                float mB = pinB ? 0 : (pinA ? 1 : 0.5f);
                Nodes[s] = new SKPoint(Nodes[s].X + dx * diff * mA, Nodes[s].Y + dy * diff * mA);
                Nodes[s + 1] = new SKPoint(Nodes[s + 1].X - dx * diff * mB, Nodes[s + 1].Y - dy * diff * mB);
            }
            for (int n = 0; n < Nodes.Count; n++)
                if (anchorOf[n] >= 0) Nodes[n] = Anchors[anchorOf[n]];
        }
    }

    /// Insert a new attach point at p, on the span nearest to it; returns the new anchor's index.
    public int Pin(SKPoint p)
    {
        int bestSpan = 0; float bestDist = float.MaxValue;
        for (int i = 0; i < Anchors.Count - 1; i++)
        {
            float d = Simulation.SegDist(p, Anchors[i], Anchors[i + 1]);
            if (d < bestDist) { bestSpan = i; bestDist = d; }
        }
        int idx = bestSpan + 1;
        Anchors.Insert(idx, p);
        Rebuild();
        return idx;
    }
}

public sealed partial class Simulation
{
    static readonly Col[] BulbCols =
    {
        new(0.95f, 0.22f, 0.22f),   // red
        new(0.30f, 0.80f, 0.35f),   // green
        new(0.30f, 0.55f, 0.98f),   // blue
        new(0.98f, 0.78f, 0.28f),   // amber
        new(0.92f, 0.45f, 0.85f),   // pink
    };
    static readonly Col Cord = new(0.16f, 0.42f, 0.20f);
    static readonly Col CordLit = new(0.22f, 0.52f, 0.26f);
    static readonly Col Nail = new(0.26f, 0.26f, 0.28f);

    public static float SegDist(SKPoint p, SKPoint a, SKPoint b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
        if (len2 < 1) return Hypot(p.X - a.X, p.Y - a.Y);
        float t = Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        return Hypot(p.X - (a.X + t * dx), p.Y - (a.Y + t * dy));
    }

    // MARK: placement & dragging

    public void AddDefaultLightString()
    {
        float y = Bounds.MaxY * 0.62f;
        lightStrings.Add(new LightString(
            new List<SKPoint> { new(Bounds.Width * 0.32f, y), new(Bounds.Width * 0.68f, y) },
            Rnd(0, 100), RndInt(0, 4)));
    }

    public void ClearLights() { lightStrings.Clear(); drawingLight = null; dragAnchor = null; }

    static float CordDist(SKPoint p, LightString s)
    {
        float best = float.MaxValue;
        for (int i = 0; i < s.Nodes.Count - 1; i++) best = Min(best, SegDist(p, s.Nodes[i], s.Nodes[i + 1]));
        return best;
    }

    /// phase: 0 = left button down, 1 = dragging, 2 = button up. `p` is in local points.
    void LightMouse(SKPoint p, int phase, bool option)
    {
        switch (phase)
        {
            case 0:   // mouse down
                if (!option || !Bounds.Inset(40, 40).Contains(p)) return;
                dragMoved = false;
                // grab an existing attach point?
                for (int si = 0; si < lightStrings.Count; si++)
                {
                    var anchors = lightStrings[si].Anchors;
                    for (int ai = 0; ai < anchors.Count; ai++)
                    {
                        if (Hypot(anchors[ai].X - p.X, anchors[ai].Y - p.Y) < 16) { dragAnchor = (si, ai); return; }
                    }
                }
                // click on a cord: pin a new attach point there, and start dragging it
                for (int si = 0; si < lightStrings.Count; si++)
                {
                    var s = lightStrings[si];
                    if (s.Nodes.Count > 1 && CordDist(p, s) < 12)
                    {
                        int ai = s.Pin(p);
                        dragAnchor = (si, ai); return;
                    }
                }
                // over fallen snow, leave the gesture to the snowball tool
                if (Effect == Effect.Snow)
                {
                    foreach (var pile in order)
                    {
                        if (pile.IsGround || !(p.X > pile.Rect.MinX && p.X < pile.Rect.MaxX)) continue;
                        if (pile.HeightAt(p.X) > 1 && p.Y < pile.Base(p.X) + pile.HeightAt(p.X) + 20) return;
                    }
                }
                drawingLight = (p, p);
                break;
            case 1:   // dragging
                if (dragAnchor is { } d && d.s < lightStrings.Count && d.a < lightStrings[d.s].Anchors.Count)
                {
                    lightStrings[d.s].Anchors[d.a] = p;
                    dragMoved = true;
                }
                else if (drawingLight is { } dl)
                {
                    drawingLight = (dl.a, p);
                }
                break;
            default:  // mouse up
                if (dragAnchor is { } da)
                {
                    if (da.s < lightStrings.Count)
                    {
                        var s = lightStrings[da.s];
                        if (dragMoved)
                        {
                            s.Rebuild();                              // normalise slack after moving
                        }
                        else if (da.a == 0 || da.a == s.Anchors.Count - 1)
                        {
                            lightStrings.RemoveAt(da.s);              // clicked an end nail: remove string
                        }
                        else
                        {
                            s.Anchors.RemoveAt(da.a);                 // clicked a middle nail: unpin it
                            s.Rebuild();
                        }
                    }
                    dragAnchor = null;
                }
                else if (drawingLight is { } nl)
                {
                    if (Hypot(nl.b.X - nl.a.X, nl.b.Y - nl.a.Y) > 24)
                    {
                        lightStrings.Add(new LightString(new List<SKPoint> { nl.a, nl.b }, Rnd(0, 100), RndInt(0, 4)));
                    }
                    drawingLight = null;
                }
                break;
        }
    }

    void StepLights(float dt)
    {
        float windX = (Sin(time * 0.9) * 120 + Sin(time * 2.3) * 50) * WindK + Slant * 220 * WindK;
        foreach (var s in lightStrings)
        {
            s.Step(dt, 1500, windX);
            if (Effect == Effect.Snow) s.LightSnow = Min(1, s.LightSnow + 0.05f * dt);
            else s.LightSnow = Max(0, s.LightSnow - 0.15f * dt);
        }
    }

    // MARK: drawing

    readonly SKPath cordPath = new();

    void DrawLights(Gfx g)
    {
        foreach (var s in lightStrings) DrawString(g, s);
        if (drawingLight is { } d)                                  // live preview while dragging a new one
        {
            g.StrokeColor(Cord); g.LineWidth(1.6f); g.RoundCap();
            g.Move(d.a);
            g.Quad(d.b.X, d.b.Y, (d.a.X + d.b.X) / 2, Min(d.a.Y, d.b.Y) - 24);
            g.StrokePath();
            g.FillColor(Nail);
            g.FillEllipse(d.a.X - 2.3f, d.a.Y - 2.3f, 4.6f, 4.6f);
            g.FillEllipse(d.b.X - 2.3f, d.b.Y - 2.3f, 4.6f, 4.6f);
        }
    }

    void DrawString(Gfx g, LightString s)
    {
        if (s.Nodes.Count <= 1) return;
        float snow = s.LightSnow;
        // cord
        cordPath.Reset(); cordPath.Lines(s.Nodes);
        g.StrokeColor(snow > 0.05f ? CordLit : Cord);
        g.LineWidth(1.6f); g.RoundCap(); g.RoundJoin();
        g.StrokeP(cordPath);
        if (snow > 0.05f)
        {
            g.StrokeColor(new Col(1, 1, 1, 0.5f * snow));
            g.LineWidth(1.0f); g.StrokeP(cordPath);
        }
        // bulbs every other node, hanging just under the cord
        int bulbIndex = s.HueOffset;
        for (int k = 1; k < s.Nodes.Count; k += 2)
        {
            var n = s.Nodes[k];
            var col = BulbCols[bulbIndex % BulbCols.Length];
            bulbIndex += 1;
            float twinkle = 0.55f + 0.45f * MathF.Pow(0.5f + 0.5f * Sin(time * 2.0 + bulbIndex * 1.3 + s.Seed), 1.5f);
            float bx = n.X, by = n.Y - 5;
            g.StrokeColor(Cord); g.LineWidth(1);
            g.Move(n.X, n.Y); g.Line(bx, by + 2); g.StrokePath();
            DrawBulb(g, bx, by, col, twinkle);
            if (snow > 0.1f)
            {
                g.FillColor(new Col(1, 1, 1, 0.9f));
                g.FillEllipse(bx - 2.6f, by + 1.4f, 5.2f, 2.2f * snow + 1.4f);
            }
        }
        // attach nails
        g.FillColor(Nail);
        foreach (var a in s.Anchors) g.FillEllipse(a.X - 2.3f, a.Y - 2.3f, 4.6f, 4.6f);
    }

    void DrawBulb(Gfx g, float px, float py, Col col, float glow)
    {
        const float r = 3.4f;
        void Circle(float rad, Col color)
        {
            g.FillColor(color);
            g.FillEllipse(px - rad, py - rad, rad * 2, rad * 2);
        }
        Circle(r * 2.6f, col.WithAlpha(0.12f * glow));
        Circle(r * 1.7f, col.WithAlpha(0.22f * glow));
        Circle(r, col.WithAlpha(0.65f + 0.35f * glow));
        Circle(r * 0.5f, new Col(1, 1, 1, 0.35f + 0.5f * glow));
        g.FillColor(new Col(1, 1, 1, 0.9f * glow));
        g.FillEllipse(px - 0.7f, py + 0.4f, 1.4f, 1.4f);
        g.FillColor(Cord);
        g.FillRect(px - 1.3f, py + r - 0.5f, 2.6f, 1.6f);
    }
}
