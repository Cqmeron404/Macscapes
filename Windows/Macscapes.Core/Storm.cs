// Macscapes for Windows: thunderstorm lightning, tornado funnel, and flying storm debris
// (port of Sources/Storm.swift).

using SkiaSharp;

namespace Macscapes;

public sealed class Bolt
{
    public List<SKPoint> Main = new();
    public List<List<SKPoint>> Branches = new();
    public float Life;
}

public sealed class Tornado
{
    public float X;
    public readonly float Dir;
    public readonly float Speed;
    public float GroundY;
    public readonly float TopY;
    public float Life;
    public float Strength;

    public Tornado(float x, float dir, float speed, float groundY, float topY)
    {
        X = x; Dir = dir; Speed = speed; GroundY = groundY; TopY = topY;
    }

    float Frac(float y) => Clamp((y - GroundY) / (TopY - GroundY), 0, 1);

    /// The funnel's centre line: snakes, and leans back from the direction it travels.
    public float AxisX(float y, double t)
    {
        float f = Frac(y);
        return X + Sin(t * 1.1 + y * 0.008) * 28 * f + Sin(t * 0.47) * 18 * f * f - Dir * f * 70;
    }

    public float Radius(float y)
    {
        float f = Frac(y);
        return 14 + f * 34 + f * f * f * 170;
    }

    /// Sucks particles in, swirls them, and lifts them up the funnel.
    public void Pull(ref P p, float dt, double t)
    {
        if (!(Strength > 0.01f && p.y > GroundY - 20 && p.y < TopY + 60)) return;
        float ax = AxisX(p.y, t), R = Radius(p.y) * 2.4f + 40;
        float dx = p.x - ax;
        if (!(Abs(dx) < R)) return;
        float f = (1 - Abs(dx) / R) * Strength;
        float r = Radius(p.y);
        p.vx += (-dx * 3.2f + Cos(t * 7 + p.phase * 3) * r * 7 + Dir * Speed * 1.5f) * f * dt;
        p.vy += (p.hue >= 20 ? 1500 : 1100) * f * dt;
        if (p.vy > 720) p.vy = 720;
        p.rot += 14 * f * dt;
    }

    static readonly Grad CloudGrad = new(
        new[] { new Col(0.20f, 0.22f, 0.26f, 0.55f), new Col(0.20f, 0.22f, 0.26f, 0) }, new[] { 0f, 1 });
    static readonly Grad BodyGrad = new(
        new[] { new Col(0.42f, 0.36f, 0.29f, 0.75f), new Col(0.36f, 0.37f, 0.40f, 0.55f), new Col(0.30f, 0.32f, 0.36f, 0.35f) },
        new[] { 0, 0.35f, 1 });
    static readonly Grad DustGrad = new(
        new[] { new Col(0.50f, 0.40f, 0.28f, 0.6f), new Col(0.50f, 0.40f, 0.28f, 0) }, new[] { 0f, 1 });

    readonly SKPath body = new(), front = new(), back = new();

    public void Draw(Gfx g, double t)
    {
        if (!(Strength > 0.01f)) return;
        const int steps = 56;
        float h = TopY - GroundY;
        g.Save();
        g.Alpha(Strength);

        // cloud it hangs from
        float topX = AxisX(TopY, t), topYc = TopY - 10;
        g.RadialGradient(CloudGrad, topX, topYc, topX, topYc, 360);

        // funnel body
        body.Reset();
        for (int i = 0; i <= steps; i++)
        {
            float y = GroundY + h * i / steps;
            float px = AxisX(y, t) - Radius(y);
            if (i == 0) body.MoveTo(px, y); else body.LineTo(px, y);
        }
        for (int i = steps; i >= 0; i--)
        {
            float y = GroundY + h * i / steps;
            body.LineTo(AxisX(y, t) + Radius(y), y);
        }
        body.Close();
        g.Save();
        g.ClipP(body);
        g.LinearGradient(BodyGrad, 0, GroundY, 0, TopY);
        // spinning bands (front half brighter, back half darker)
        g.LineWidth(1.4f);
        front.Reset(); back.Reset();
        for (int k = 0; k < 16; k++)
        {
            bool? lastFront = null;
            for (int i = 0; i <= steps; i++)
            {
                float y = GroundY + h * i / steps;
                double ph = t * 6.5 + k * 0.39 + y * 0.03;
                float px = AxisX(y, t) + Sin(ph) * Radius(y) * 0.96f;
                bool isFront = Math.Cos(ph) > 0;
                var target = isFront ? front : back;
                if (lastFront != isFront) target.MoveTo(px, y); else target.LineTo(px, y);
                lastFront = isFront;
            }
        }
        g.StrokeColor(new Col(0.78f, 0.76f, 0.72f, 0.28f));
        g.StrokeP(front);
        g.StrokeColor(new Col(0.12f, 0.12f, 0.14f, 0.25f));
        g.StrokeP(back);
        g.Restore();

        // debris cloud at the base
        float baseX = AxisX(GroundY, t), baseY = GroundY + 14;
        g.Save();
        g.Translate(baseX, baseY); g.Scale(1.6f, 0.7f);
        g.RadialGradient(DustGrad, 0, 0, 0, 0, 70 + 14 * Sin(t * 3));
        g.Restore();
        g.Restore();
    }
}

public sealed partial class Simulation
{
    // Hues: 20 to 23 green leaves, 30 twig, 31 paper scrap, 32 plastic bag, 33 crushed can, 34 newspaper.
    static readonly int[] DebrisHues = { 20, 21, 22, 30, 31, 31, 32, 32, 33, 34, 34, 31, 32, 23 };
    int RandomDebrisHue() => DebrisHues[RndInt(0, DebrisHues.Length - 1)];

    // MARK: lightning

    void StrikeBolt()
    {
        float x0 = Rnd(0.1f, 0.9f) * Bounds.Width;
        float tx = Clamp(x0 + Rnd(-220, 220), 20, Bounds.MaxX - 20);
        // strike the highest surface under the target (window, icon, or the taskbar/ground)
        float ty = GroundY;
        foreach (var pile in order)
        {
            if (pile.IsGround || !(tx >= pile.Rect.MinX && tx <= pile.Rect.MaxX)) continue;
            float top = pile.Base(tx) + pile.HeightAt(tx);
            if (top > ty && top < Bounds.MaxY - 40) ty = top;
        }
        if (water > 0) ty = Max(ty, WaterY(tx));      // flooded: the bolt hits the water
        var bolt = new Bolt();
        var pts = bolt.Main;
        var cur = new SKPoint(x0, Bounds.MaxY + 10);
        pts.Add(cur);
        while (cur.Y > ty + 1)
        {
            float remaining = cur.Y - ty;
            float step = Min(remaining, Rnd(14, 38));
            float pull = (tx - cur.X) * step / remaining;
            cur = new SKPoint(cur.X + pull + Rnd(-20, 20), cur.Y - step);
            pts.Add(cur);
        }
        pts[pts.Count - 1] = new SKPoint(tx, ty);
        if (pts.Count > 4)
        {
            for (int n = RndInt(2, 5); n > 0; n--)
            {
                int i = RndInt(1, pts.Count - 3);
                var q = pts[i];
                var b = new List<SKPoint> { q };
                float side = Coin() ? 1 : -1;
                for (int k = RndInt(3, 8); k > 0; k--)
                {
                    q = new SKPoint(q.X + side * Rnd(6, 26), q.Y - Rnd(10, 28));
                    b.Add(q);
                }
                bolt.Branches.Add(b);
            }
        }
        bolts.Add(bolt);
        // impact
        for (int k = 0; k < 30; k++)
        {
            float a = Rnd(0.1f, Pi - 0.1f), s = Rnd(80, 320);
            particles.Add(new P(tx, ty + 1, Cos(a) * s, Sin(a) * s, Rnd(0.9f, 2))
                          { maxLife = Rnd(0.3f, 0.8f), hue = RndInt(0, 2), kind = Kind.Spark });
        }
    }

    readonly SKPath boltMain = new(), boltBranches = new();

    void DrawBolts(Gfx g)
    {
        foreach (var b in bolts)
        {
            float t = b.Life;
            float vis = t < 0.07f ? 1 : t < 0.12f ? 0.2f : Max(0, 1 - (t - 0.12f) / 0.33f);
            if (!(vis > 0.01f)) continue;
            g.Save();
            g.RoundCap(); g.RoundJoin();
            // Quantise the glow's alpha so the shadow cache stays small.
            float glow = MathF.Round(0.95f * vis * 20) / 20;
            g.Shadow(0, 0, 18, new Col(0.65f, 0.78f, 1, glow));
            boltMain.Reset(); boltMain.Lines(b.Main);
            boltBranches.Reset();
            foreach (var line in b.Branches) boltBranches.Lines(line);
            g.StrokeColor(new Col(0.8f, 0.88f, 1, 0.55f * vis));
            g.LineWidth(1.4f); g.StrokeP(boltBranches);
            g.StrokeColor(new Col(0.82f, 0.9f, 1, 0.9f * vis));
            g.LineWidth(3.6f); g.StrokeP(boltMain);
            g.NoShadow();
            g.StrokeColor(new Col(1, 1, 1, vis));
            g.LineWidth(1.4f); g.StrokeP(boltMain);
            g.Restore();
        }
    }

    // MARK: tornado

    void StepTornado(float dt)
    {
        if (tornado is not { } tw)
        {
            nextTornado -= dt;
            if (nextTornado <= 0)
            {
                float dir = Settings.WindAngle > 2 ? 1 : Settings.WindAngle < -2 ? -1 : (Coin() ? 1 : -1);
                tornado = new Tornado(dir > 0 ? -220 : Bounds.MaxX + 220, dir, Rnd(70, 140),
                                      GroundY, Bounds.MaxY + 40);
            }
            return;
        }
        tw.Life += dt;
        tw.X += tw.Dir * tw.Speed * dt;
        tw.GroundY = Max(GroundY, water);              // over a flood, it touches down on the water
        float edge = tw.Dir > 0 ? Bounds.MaxX + 260 - tw.X : tw.X + 260;
        tw.Strength = Min(1, tw.Life / 2.5f) * Clamp(edge / 260, 0, 1);
        if (edge <= 0) { tornado = null; nextTornado = Rnd(18, 40); return; }

        // rip resting debris off the surfaces it passes
        foreach (var pile in order)
        {
            if (pile.Rests.Count == 0) continue;
            var r = pile.Rect;
            pile.Rests.RemoveAll(s =>
            {
                float x = r.MinX + s.dx, y = r.MaxY + s.dy;
                if (!(Abs(x - tw.AxisX(y, time)) < tw.Radius(y) * 1.8f + 30)) return false;
                var q = new P(x, y + 3, Rnd(-80, 80), Rnd(200, 420), s.size) { hue = s.hue };
                q.rot = s.rot; q.vrot = Rnd(-10, 10); q.ignoreID = pile.Id; q.ignoreT = 0.3f;
                particles.Add(q);
                return true;
            });
        }
        // kick debris up from the ground
        if (Rnd(0, 1) < dt * 24 * tw.Strength)
        {
            float bx = tw.AxisX(GroundY, time);
            for (int n = RndInt(1, 2); n > 0; n--)
            {
                var q = new P(bx + Rnd(-50, 50), GroundY + 6, Rnd(-120, 120), Rnd(250, 480), Rnd(5, 9))
                        { hue = RandomDebrisHue() };
                q.rot = Rnd(0, Pi * 2); q.vrot = Rnd(-12, 12);
                particles.Add(q);
            }
        }
    }

    // MARK: debris drawing

    void DrawStormDebris(Gfx g, float x, float y, float s, float rot, float flip, int hue, float a)
    {
        if (hue >= 20 && hue <= 24) { DrawLeaf(g, x, y, s, rot, flip, hue - 20, a, green: true); return; }
        g.Save();
        g.Translate(x, y); g.Rotate(rot); g.Scale(1, flip == 0 ? 1 : flip);
        g.Alpha(a);
        switch (hue)
        {
            case 30:            // twig
                g.StrokeColor(new Col(0.40f, 0.26f, 0.14f));
                g.LineWidth(1.5f); g.RoundCap();
                g.Move(-s * 0.9f, 0); g.Line(s * 0.9f, s * 0.1f);
                g.Move(s * 0.2f, s * 0.05f); g.Line(s * 0.55f, s * 0.45f);
                g.StrokePath();
                break;
            case 32:            // crumpled plastic bag: translucent, billowing
                g.FillColor(new Col(0.90f, 0.93f, 0.96f, 0.5f));
                g.Move(-s * 0.9f, -s * 0.2f);
                g.Quad(0, s, -s * 0.7f, s * 0.9f);
                g.Quad(s * 0.9f, -s * 0.2f, s * 0.7f, s * 0.9f);
                g.Quad(0, -s * 0.6f, s * 0.4f, -s * 0.7f);
                g.Quad(-s * 0.9f, -s * 0.2f, -s * 0.4f, -s * 0.7f);
                g.FillPath();
                g.StrokeColor(new Col(1, 1, 1, 0.4f)); g.LineWidth(0.6f);
                g.Move(-s * 0.3f, 0); g.Line(s * 0.1f, s * 0.4f); g.StrokePath();
                break;
            case 33:            // crushed drink can
                g.FillColor(new Col(0.80f, 0.30f, 0.26f));
                g.FillRect(-s * 0.4f, -s * 0.75f, s * 0.8f, s * 1.5f);
                g.FillColor(new Col(0.92f, 0.92f, 0.95f));
                g.FillRect(-s * 0.4f, -s * 0.1f, s * 0.8f, s * 0.22f);
                g.StrokeColor(new Col(0.5f, 0.5f, 0.55f, 0.7f)); g.LineWidth(0.6f);
                g.StrokeRect(-s * 0.4f, -s * 0.75f, s * 0.8f, s * 1.5f);
                break;
            case 34:            // sheet of newspaper
            {
                float rx = -s, ry = -s * 0.7f, rw = s * 2, rh = s * 1.4f;
                g.FillColor(new Col(0.86f, 0.85f, 0.80f, 0.95f));
                g.FillRect(rx, ry, rw, rh);
                g.StrokeColor(new Col(0.35f, 0.35f, 0.38f, 0.5f)); g.LineWidth(0.5f);
                for (int k = 0; k < 4; k++)
                {
                    float ly = ry + rh * (0.2f + 0.2f * k);
                    g.Move(rx + 2, ly); g.Line(rx + rw - 2, ly);
                }
                g.Move(0, ry + 2); g.Line(0, ry + rh - 2);
                g.StrokePath();
                break;
            }
            default:            // 31: scrap of paper
            {
                float rx = -s * 0.65f, ry = -s * 0.45f, rw = s * 1.3f, rh = s * 0.9f;
                g.FillColor(new Col(0.93f, 0.91f, 0.85f));
                g.FillRect(rx, ry, rw, rh);
                g.StrokeColor(new Col(0.55f, 0.6f, 0.75f, 0.6f)); g.LineWidth(0.6f);
                for (int k = 0; k < 3; k++)
                {
                    float ly = ry + rh * (0.28f + 0.24f * k);
                    g.Move(rx + 2, ly); g.Line(rx + rw - 2, ly);
                }
                g.StrokePath();
                break;
            }
        }
        g.Restore();
    }
}
