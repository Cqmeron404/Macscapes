// Macscapes for Windows: snowballs and snowmen (port of Sources/Snowballs.swift).
//
// Hold Alt with the pointer over fallen snow to pack a snowball (it grows as you move along the
// pile). Move and release Alt to throw it. Slow landings settle; fast impacts burst into snow
// that piles up. Three balls stacked become a snowman, which can be picked up with Alt and
// thrown too.

using SkiaSharp;

namespace Macscapes;

public sealed class Ball
{
    public float x, y, r;
    public float vx, vy;
    public bool held, resting, dead;
    public long? restPile;
    public Ball? restBall;
    public float spin;
    public Ball(float x, float y, float r) { this.x = x; this.y = y; this.r = r; }
}

public sealed class Snowman
{
    public float x, y;                  // x centre, y = feet
    public float[] r;                   // bottom, middle, head
    public float vx, vy;
    public bool held, resting, dead;
    public long? restPile;
    public float grabDX, grabDY;
    public float tilt;
    public Snowman(float x, float y, float[] r) { this.x = x; this.y = y; this.r = r; }

    /// Local (untilted) centres, relative to the feet.
    public SKPoint[] LocalCentres
    {
        get
        {
            float c0 = r[0] * 0.88f;
            float c1 = c0 + (r[0] + r[1]) * 0.78f;
            float c2 = c1 + (r[1] + r[2]) * 0.80f;
            return new[] { new SKPoint(0, c0), new SKPoint(0, c1), new SKPoint(0, c2) };
        }
    }

    public SKPoint[] Centres
    {
        get
        {
            var lc = LocalCentres;
            float ct = MathF.Cos(tilt), st = MathF.Sin(tilt);
            for (int i = 0; i < lc.Length; i++)
            {
                var p = lc[i];
                lc[i] = new SKPoint(x + p.X * ct - p.Y * st, y + p.X * st + p.Y * ct);
            }
            return lc;
        }
    }
}

public sealed partial class Simulation
{
    const float BurstBall = 400;      // impact speed (pt/s) that bursts a ball
    const float BurstMan = 330;       // … or a snowman

    Pile? PileById(long? id)
    {
        if (id == null) return null;
        if (id == ground.Id) return ground;
        return piles.TryGetValue(id.Value, out var p) ? p : null;
    }

    // MARK: per-frame

    void StepBodies(float dt)
    {
        bool opt = Host.Alt && !Host.OtherModifiers;
        bool here = Bounds.Contains(mouse);

        if (opt && !optionDown && here) { optionDown = true; BeginGrab(); }
        else if (!opt && optionDown) { optionDown = false; Release(); }

        if (heldBall is { } hb)
        {
            hb.x = mouse.X; hb.y = mouse.Y;
            hb.spin += mouseVel.X * dt * 0.02f;
            if (hb.r < 34)
            {
                float got = TakeSnow(mouse, 46 * dt);
                if (got > 0) hb.r = Min(34, hb.r + got * 0.32f);
            }
        }
        if (heldMan is { } hm)
        {
            hm.x = mouse.X - hm.grabDX; hm.y = mouse.Y - hm.grabDY;
            hm.tilt += (Clamp(-mouseVel.X * 0.0004f, -0.35f, 0.35f) - hm.tilt) * Min(1, 8 * dt);
        }

        for (int i = 0; i < balls.Count; i++) { var b = balls[i]; if (!b.held && !b.dead) StepBall(b, dt); }
        for (int i = 0; i < men.Count; i++) { var m = men[i]; if (!m.held && !m.dead) StepMan(m, dt); }
        CollideBalls();
        BuildSnowmen();
        balls.RemoveAll(b => b.dead);
        men.RemoveAll(m => m.dead);
    }

    // MARK: grabbing

    void BeginGrab()
    {
        foreach (var m in men)
        {
            if (m.dead) continue;
            var cs = m.Centres;
            for (int i = 0; i < cs.Length; i++)
            {
                if (!(Hypot(cs[i].X - mouse.X, cs[i].Y - mouse.Y) < m.r[i] + 6)) continue;
                m.held = true; m.resting = false; m.restPile = null;
                m.grabDX = mouse.X - m.x; m.grabDY = mouse.Y - m.y;
                heldMan = m;
                return;
            }
        }
        foreach (var b in balls)
        {
            if (b.dead || !(Hypot(b.x - mouse.X, b.y - mouse.Y) < b.r + 6)) continue;
            b.held = true; b.resting = false; b.restPile = null; b.restBall = null;
            heldBall = b;
            return;
        }
        if (!(balls.Count < 40) || !(TakeSnow(mouse, 1.2f) > 0.05f)) return;
        var nb = new Ball(mouse.X, mouse.Y, 5) { held = true };
        balls.Add(nb);
        heldBall = nb;
    }

    void Release()
    {
        float vx = Clamp(mouseVel.X * 1.1f, -2800, 2800), vy = Clamp(mouseVel.Y * 1.1f, -2800, 2800);
        if (heldBall is { } b)
        {
            b.held = false;
            if (b.r < 6.5f) { Burst(b.x, b.y, b.r, 0, 0, null); b.dead = true; }
            else { b.vx = vx; b.vy = vy; }
            heldBall = null;
        }
        if (heldMan is { } m)
        {
            m.held = false; m.vx = vx; m.vy = vy;
            heldMan = null;
        }
    }

    /// Scoops snow from the pile under/near `p`. Returns how much was taken.
    float TakeSnow(SKPoint p, float amount)
    {
        foreach (var pile in order)
        {
            var r = pile.Rect;
            if (!(p.X >= r.MinX - 6 && p.X <= r.MaxX + 6)) continue;
            float x = Clamp(p.X, r.MinX, r.MaxX - 0.01f);
            int i = pile.Index(x);
            float bas = pile.Base(x), top = bas + pile.H[i];
            if (!(p.Y > bas - 16 && p.Y < top + 48)) continue;
            float taken = 0;
            for (int j = Math.Max(0, i - 4); j <= Math.Min(pile.H.Length - 1, i + 4); j++)
            {
                float t = Min(pile.H[j], amount / 9);
                pile.H[j] -= t; taken += t;
            }
            return taken;
        }
        return 0;
    }

    // MARK: windows moving under bodies

    void CarryBodies(long id, float dx, float dy, float vx, float vy, bool release = false)
    {
        bool fast = release || Hypot(vx, vy) > 260;
        float fvx = Clamp(vx, -2500, 2500) * 0.9f, fvy = Clamp(vy, -2500, 2500) * 0.9f;
        foreach (var b in balls)
        {
            if (!b.resting || b.restPile != id) continue;
            b.x += dx; b.y += dy;
            if (fast) { b.resting = false; b.restPile = null; b.vx = fvx; b.vy = fvy + 40; }
        }
        foreach (var m in men)
        {
            if (!m.resting || m.restPile != id) continue;
            m.x += dx; m.y += dy;
            if (fast) { m.resting = false; m.restPile = null; m.vx = fvx; m.vy = fvy + 40; }
        }
        // balls stacked on carried balls follow through their restBall link
    }

    // MARK: physics

    enum BodyHit { None, Rest, Burst }

    /// Circle vs every surface (windows, icons, ground) and the screen sides.
    BodyHit CollideBody(ref float cx, ref float cy, ref float vx, ref float vy,
                        float r, float px, float py, float burstAt, out Pile? hitPile)
    {
        hitPile = null;
        foreach (var pile in order)
        {
            var R = pile.Rect;
            if (cx + r <= R.MinX || cx - r >= R.MaxX) continue;
            // released behind a window: let it fall out from behind without colliding
            if (!pile.IsGround && R.Contains(px, py)) continue;
            float xc = Clamp(cx, R.MinX, R.MaxX - 0.01f);
            float bas = pile.Base(xc), surf = bas + pile.HeightAt(xc);

            // landing on top
            if (cx >= R.MinX - r * 0.3f && cx <= R.MaxX + r * 0.3f && cy - r < surf && py >= bas)
            {
                float speed = -vy;
                if (speed > burstAt) { hitPile = pile; return BodyHit.Burst; }
                cy = surf + r * 0.85f;
                if (speed > 110) { vy = speed * 0.22f; vx *= 0.75f; return BodyHit.None; }
                vy = 0;
                hitPile = pile;
                return BodyHit.Rest;
            }
            if (pile.IsGround) continue;
            // sides and underside
            if (!(cy + r > R.MinY && cy - r < bas)) continue;
            if (px + r <= R.MinX + 2)
            {
                if (vx > burstAt) return BodyHit.Burst;
                cx = R.MinX - r; vx = -vx * 0.3f;
            }
            else if (px - r >= R.MaxX - 2)
            {
                if (-vx > burstAt) return BodyHit.Burst;
                cx = R.MaxX + r; vx = -vx * 0.3f;
            }
            else if (py + r <= R.MinY + 2)
            {
                if (vy > burstAt) return BodyHit.Burst;
                cy = R.MinY - r; vy = -vy * 0.3f;
            }
        }
        // screen edges act as walls
        if (cx - r < 0)
        {
            if (px - r >= -1 && -vx > burstAt) return BodyHit.Burst;
            cx = r; vx = Abs(vx) * 0.35f;
        }
        else if (cx + r > Bounds.MaxX)
        {
            if (px + r <= Bounds.MaxX + 1 && vx > burstAt) return BodyHit.Burst;
            cx = Bounds.MaxX - r; vx = -Abs(vx) * 0.35f;
        }
        return BodyHit.None;
    }

    void StepBall(Ball b, float dt)
    {
        if (b.resting)
        {
            if (b.restBall is { } s)
            {
                if (s.dead || s.held || !s.resting)
                {
                    b.resting = false; b.restBall = null;
                }
                else
                {
                    b.x += (s.x - b.x) * Min(1, 10 * dt);
                    b.y = s.y + (s.r + b.r) * 0.82f;
                    return;
                }
            }
            else if (PileById(b.restPile) is { } p && b.x >= p.Rect.MinX && b.x <= p.Rect.MaxX)
            {
                b.vx *= Max(0, 1 - 6 * dt);
                b.x += b.vx * dt;
                b.spin += b.vx * dt / Max(4, b.r);
                b.y = p.Base(b.x) + p.HeightAt(b.x) + b.r * 0.85f;
                return;
            }
            else
            {
                b.resting = false; b.restPile = null;   // rolled off the edge / surface vanished
            }
        }
        float px = b.x, py = b.y;
        b.vy -= 1100 * dt;
        b.x += b.vx * dt; b.y += b.vy * dt;
        b.spin += b.vx * dt / Max(4, b.r);
        switch (CollideBody(ref b.x, ref b.y, ref b.vx, ref b.vy, b.r, px, py, BurstBall, out var hit))
        {
            case BodyHit.None: break;
            case BodyHit.Rest: b.resting = true; b.restPile = hit!.Id; break;
            case BodyHit.Burst:
                Burst(b.x, b.y, b.r, b.vx, b.vy, hit); b.dead = true;
                break;
        }
        if (b.y < -300) b.dead = true;

        // a flying ball hitting a snowman
        foreach (var m in men)
        {
            if (m.dead || m.held) continue;
            var cs = m.Centres;
            for (int i = 0; i < cs.Length; i++)
            {
                var c = cs[i];
                if (!(Hypot(c.X - b.x, c.Y - b.y) < m.r[i] + b.r)) continue;
                if (Hypot(b.vx - m.vx, b.vy - m.vy) > BurstBall)
                {
                    BurstSnowman(m); Burst(b.x, b.y, b.r, b.vx * 0.3f, b.vy * 0.3f, null); b.dead = true;
                }
                else
                {
                    float d = Max(0.01f, Hypot(b.x - c.X, b.y - c.Y));
                    float nx = (b.x - c.X) / d, ny = (b.y - c.Y) / d;
                    b.x = c.X + nx * (m.r[i] + b.r); b.y = c.Y + ny * (m.r[i] + b.r);
                    float vn = b.vx * nx + b.vy * ny;
                    if (vn < 0) { b.vx -= 1.3f * vn * nx; b.vy -= 1.3f * vn * ny; }
                }
                break;
            }
        }
    }

    void StepMan(Snowman m, float dt)
    {
        if (m.resting)
        {
            if (PileById(m.restPile) is { } p && m.x >= p.Rect.MinX && m.x <= p.Rect.MaxX)
            {
                m.vx *= Max(0, 1 - 6 * dt);
                m.x += m.vx * dt;
                m.y = p.Base(m.x) + p.HeightAt(m.x) + m.r[0] * 0.85f - m.r[0] * 0.88f;
                m.tilt *= Max(0, 1 - 8 * dt);
                return;
            }
            m.resting = false; m.restPile = null;
        }
        float off = m.r[0] * 0.88f;
        float cx = m.x, cy = m.y + off;
        float px = cx, py = cy;
        m.vy -= 1100 * dt;
        cx += m.vx * dt; cy += m.vy * dt;
        m.tilt += (Clamp(-m.vx * 0.0004f, -0.45f, 0.45f) - m.tilt) * Min(1, 4 * dt);
        var hit = CollideBody(ref cx, ref cy, ref m.vx, ref m.vy, m.r[0], px, py, BurstMan, out var hitPile);
        m.x = cx; m.y = cy - off;
        switch (hit)
        {
            case BodyHit.None: break;
            case BodyHit.Rest: m.resting = true; m.restPile = hitPile!.Id; break;
            case BodyHit.Burst: BurstSnowman(m, hitPile); return;
        }
        // head and middle can smash into things too (thrown sideways or upward)
        var cs = m.Centres;
        for (int i = 1; i <= 2; i++)
        {
            float hx = cs[i].X, hy = cs[i].Y, hvx = m.vx, hvy = m.vy;
            float hpx = hx - m.vx * dt, hpy = hy - m.vy * dt;
            if (CollideBody(ref hx, ref hy, ref hvx, ref hvy, m.r[i], hpx, hpy, BurstMan, out _) == BodyHit.Burst)
            {
                BurstSnowman(m); return;
            }
        }
        if (m.y < -400) m.dead = true;
    }

    readonly List<Ball> liveBalls = new();

    void CollideBalls()
    {
        var bs = liveBalls;
        bs.Clear();
        foreach (var q in balls) if (!q.dead && !q.held) bs.Add(q);
        if (bs.Count <= 1) return;
        for (int i = 0; i < bs.Count - 1; i++)
        {
            for (int j = i + 1; j < bs.Count; j++)
            {
                Ball a = bs[i], b = bs[j];
                if (a.dead || b.dead || ReferenceEquals(a.restBall, b) || ReferenceEquals(b.restBall, a)) continue;
                float dx = a.x - b.x, dy = a.y - b.y;
                float d = Hypot(dx, dy), minD = (a.r + b.r) * 0.92f;
                if (!(d < minD && d > 0.01f)) continue;
                if (Hypot(a.vx - b.vx, a.vy - b.vy) > BurstBall + 80)
                {
                    Burst(a.x, a.y, a.r, a.vx * 0.3f, a.vy * 0.3f, null); a.dead = true;
                    Burst(b.x, b.y, b.r, b.vx * 0.3f, b.vy * 0.3f, null); b.dead = true;
                    continue;
                }
                Ball top = a.y >= b.y ? a : b, bot = a.y >= b.y ? b : a;
                float ny = Abs(dy) / d;
                if (ny > 0.55f && bot.resting && !top.resting && Hypot(top.vx, top.vy) < 420)
                {
                    top.resting = true; top.restBall = bot; top.restPile = null;
                    top.vx = 0; top.vy = 0;
                    continue;
                }
                // push apart
                float nx = dx / d, nyy = dy / d, push = minD - d;
                void Shove(Ball m, float s)
                {
                    m.x += nx * push * s; m.y += nyy * push * s;
                    float sign = s > 0 ? 1 : -1;
                    float vn = (m.vx * nx + m.vy * nyy) * sign;
                    if (vn < 0) { m.vx -= 1.3f * vn * nx * sign; m.vy -= 1.3f * vn * nyy * sign; }
                }
                if (a.resting && !b.resting) Shove(b, -1);
                else if (!a.resting && b.resting) Shove(a, 1);
                else if (!a.resting && !b.resting) { Shove(a, 0.5f); Shove(b, -0.5f); }
                else if (a.restBall == null && b.restBall == null)   // side by side on a surface
                {
                    a.x += nx * push * 0.5f; b.x -= nx * push * 0.5f;
                }
            }
        }
    }

    void BuildSnowmen()
    {
        if (men.Count >= 14) return;
        for (int ci = 0; ci < balls.Count; ci++)
        {
            var c = balls[ci];
            if (c.dead || !c.resting || c.restBall != null || c.restPile == null) continue;
            Ball? b = null, a = null;
            foreach (var q in balls) if (!q.dead && q.resting && ReferenceEquals(q.restBall, c)) { b = q; break; }
            if (b == null) continue;
            foreach (var q in balls) if (!q.dead && q.resting && ReferenceEquals(q.restBall, b)) { a = q; break; }
            if (a == null) continue;
            if (!(Abs(b.x - c.x) < c.r * 0.3f && Abs(a.x - b.x) < b.r * 0.3f)) continue;

            var radii = new[] { c.r, b.r, a.r };
            Array.Sort(radii);
            Array.Reverse(radii);
            float surf = c.y - c.r * 0.85f;
            var m = new Snowman(c.x, surf, radii) { resting = true, restPile = c.restPile };
            a.dead = true; b.dead = true; c.dead = true;
            men.Add(m);
            // a little sparkle of snow as it comes together
            foreach (var p in m.Centres)
            {
                for (int k = 0; k < 8; k++)
                {
                    float ang = Rnd(0, Pi * 2);
                    particles.Add(new P(p.X + Cos(ang) * radii[0] * 0.8f, p.Y + Sin(ang) * radii[0] * 0.8f,
                                        Cos(ang) * Rnd(20, 70), Rnd(30, 110), Rnd(1, 2.2f)));
                }
            }
        }
    }

    // MARK: bursting

    void Burst(float x, float y, float r, float vx, float vy, Pile? pile)
    {
        int n = Math.Min(340, (int)(r * r * 0.45f) + 10);
        for (int k = 0; k < n; k++)
        {
            float a = Rnd(0, Pi * 2), d = MathF.Sqrt(Rnd(0, 1)) * r, sp = Rnd(30, 210);
            particles.Add(new P(x + Cos(a) * d, y + Sin(a) * d,
                                Cos(a) * sp + vx * 0.2f,
                                Abs(Sin(a)) * sp * 0.9f + 50 + Max(0, vy) * 0.05f,
                                Rnd(1.4f, 3.3f)));
        }
        // a heap where it hit
        if (pile != null)
        {
            float mh = pile.IsGround ? MaxH.ground : MaxH.window;
            float spread = r * 1.5f;
            for (int j = pile.Index(x - spread); j <= pile.Index(x + spread); j++)
            {
                float cx = pile.Rect.MinX + (j + 0.5f) * Pile.Col;
                float f = Max(0, 1 - Abs(cx - x) / spread);
                pile.H[j] = Min(pile.Cap(j, mh * 1.8f), pile.H[j] + r * 0.55f * f * f * (3 - 2 * f));
            }
        }
    }

    void BurstSnowman(Snowman m, Pile? pile = null)
    {
        if (m.dead) return;
        m.dead = true;
        if (ReferenceEquals(heldMan, m)) heldMan = null;
        var cs = m.Centres;
        for (int i = 0; i < cs.Length; i++)
            Burst(cs[i].X, cs[i].Y, m.r[i], m.vx * 0.5f, m.vy * 0.5f, i == 0 ? pile : null);

        void Debris(float atX, float atY, int hue, float size)
        {
            var q = new P(atX, atY, Rnd(-160, 160) + m.vx * 0.2f, Rnd(120, 320), size)
                    { maxLife = Rnd(6, 9), hue = hue, kind = Kind.Debris };
            q.rot = Rnd(0, Pi * 2); q.vrot = Rnd(-10, 10);
            particles.Add(q);
        }
        SKPoint head = cs[2], mid = cs[1];
        Debris(head.X, head.Y + m.r[2], 1, m.r[2]);              // hat
        Debris(head.X, head.Y, 0, m.r[2] * 0.8f);                // carrot
        Debris(mid.X - m.r[1], mid.Y, 2, m.r[1] * 1.2f);         // arms
        Debris(mid.X + m.r[1], mid.Y, 2, m.r[1] * 1.2f);
        for (int k = 0; k < 5; k++) Debris(head.X, head.Y, 3, Max(1.5f, m.r[2] * 0.09f));   // coal
    }

    // MARK: drawing

    static readonly Grad SnowGrad = new(
        new[] { new Col(1, 1, 1), new Col(0.93f, 0.95f, 1), new Col(0.72f, 0.80f, 0.93f) },
        new[] { 0, 0.55f, 1 });

    void DrawSnowSphere(Gfx g, float px, float py, float r, bool shadow = true)
    {
        if (shadow)
        {
            g.Save();
            g.Shadow(0, -2, 6, new Col(0.1f, 0.15f, 0.3f, 0.4f));
            g.FillColor(new Col(0.85f, 0.9f, 0.98f));
            g.FillEllipse(px - r, py - r, r * 2, r * 2);
            g.Restore();
        }
        g.Save();
        g.AddEllipse(px - r, py - r, r * 2, r * 2); g.ClipPath();
        g.RadialGradient(SnowGrad, px - r * 0.35f, py + r * 0.4f, px, py, r * 1.08f, extend: true);
        g.Restore();
    }

    void DrawBodies(Gfx g)
    {
        foreach (var b in balls)
        {
            DrawSnowSphere(g, b.x, b.y, b.r);
            // a few packed-snow specks that roll with the ball
            g.FillColor(new Col(0.75f, 0.82f, 0.94f, 0.7f));
            for (int k = 0; k < 3; k++)
            {
                float a = b.spin + k * 2.1f, d = b.r * (0.35f + 0.15f * k);
                float s = Max(0.8f, b.r * 0.07f);
                g.FillEllipse(b.x + Cos(a) * d - s, b.y + Sin(a) * d - s, s * 2, s * 2);
            }
        }
        foreach (var m in men) DrawSnowman(g, m);
    }

    void DrawSnowman(Gfx g, Snowman m)
    {
        var lc = m.LocalCentres;
        float r0 = m.r[0], r1 = m.r[1], r2 = m.r[2];
        var coal = new Col(0.12f, 0.12f, 0.14f);
        var wood = new Col(0.38f, 0.23f, 0.12f);
        var red = new Col(0.84f, 0.2f, 0.22f);
        g.Save();
        g.Translate(m.x, m.y); g.Rotate(m.tilt);

        // stick arms (behind the body)
        g.StrokeColor(wood); g.RoundCap(); g.LineWidth(Max(1.5f, r1 * 0.09f));
        for (int si = 0; si < 2; si++)
        {
            float side = si == 0 ? -1 : 1;
            float sx = side * r1 * 0.6f, sy = lc[1].Y + r1 * 0.15f;
            float ex = side * r1 * 1.95f, ey = lc[1].Y + r1 * 0.95f;
            g.Move(sx, sy); g.Line(ex, ey);
            float kx = sx + (ex - sx) * 0.72f, ky = sy + (ey - sy) * 0.72f;
            g.Move(kx, ky); g.Line(kx + side * r1 * 0.2f, ky + r1 * 0.42f);
            g.Move(kx, ky); g.Line(kx + side * r1 * 0.45f, ky - r1 * 0.05f);
        }
        g.StrokePath();

        DrawSnowSphere(g, lc[0].X, lc[0].Y, r0);
        DrawSnowSphere(g, lc[1].X, lc[1].Y, r1);
        DrawSnowSphere(g, lc[2].X, lc[2].Y, r2);

        // buttons
        g.FillColor(coal);
        for (int k = -1; k <= 1; k++)
        {
            float y = lc[1].Y + k * r1 * 0.42f, s = Max(1.2f, r1 * 0.085f);
            g.FillEllipse(-s, y - s, s * 2, s * 2);
        }
        // scarf
        float scarfY = lc[2].Y - r2 * 0.85f;
        g.FillColor(red);
        g.AddRoundRect(-r2 * 0.95f, scarfY - r2 * 0.16f, r2 * 1.9f, r2 * 0.34f, r2 * 0.15f);
        g.FillPath();
        g.AddRoundRect(r2 * 0.35f, scarfY - r2 * 0.95f, r2 * 0.3f, r2 * 0.85f, r2 * 0.1f);
        g.FillPath();
        // face
        var h = lc[2];
        g.FillColor(coal);
        for (int si = 0; si < 2; si++)
        {
            float sx = si == 0 ? -1 : 1;
            float s = Max(1.2f, r2 * 0.1f);
            g.FillEllipse(h.X + sx * r2 * 0.33f - s, h.Y + r2 * 0.22f - s, s * 2, s * 2);
        }
        for (int k = 0; k < 5; k++)
        {
            float a = Pi * (1.2f + 0.15f * k), s = Max(0.8f, r2 * 0.055f);
            g.FillEllipse(h.X + Cos(a) * r2 * 0.5f - s, h.Y - r2 * 0.05f + Sin(a) * r2 * 0.5f - s, s * 2, s * 2);
        }
        g.FillColor(new Col(0.98f, 0.55f, 0.15f));
        g.Move(h.X, h.Y + r2 * 0.06f);
        g.Line(h.X + r2 * 0.9f, h.Y - r2 * 0.06f);
        g.Line(h.X, h.Y - r2 * 0.14f);
        g.FillPath();
        // top hat
        g.Save();
        g.Translate(h.X, h.Y + r2 * 0.72f); g.Rotate(-0.12f);
        g.FillColor(new Col(0.08f, 0.08f, 0.1f));
        g.FillRect(-r2 * 0.85f, 0, r2 * 1.7f, r2 * 0.14f);
        g.FillRect(-r2 * 0.55f, r2 * 0.1f, r2 * 1.1f, r2 * 0.95f);
        g.FillColor(red);
        g.FillRect(-r2 * 0.55f, r2 * 0.14f, r2 * 1.1f, r2 * 0.16f);
        g.Restore();

        g.Restore();
    }

    void DrawDebris(Gfx g, in P p)
    {
        float a = float.IsFinite(p.maxLife) ? Clamp((p.maxLife - p.life) / 1.5f, 0, 1) : 1;
        g.Save();
        g.Translate(p.x, p.y); g.Rotate(p.rot); g.Alpha(a);
        float s = p.size;
        switch (p.hue)
        {
            case 0:
                g.FillColor(new Col(0.98f, 0.55f, 0.15f));
                g.Move(-s * 0.5f, s * 0.15f); g.Line(s * 0.6f, 0);
                g.Line(-s * 0.5f, -s * 0.15f); g.FillPath();
                break;
            case 1:
                g.FillColor(new Col(0.08f, 0.08f, 0.1f));
                g.FillRect(-s * 0.85f, -s * 0.5f, s * 1.7f, s * 0.14f);
                g.FillRect(-s * 0.55f, -s * 0.4f, s * 1.1f, s * 0.95f);
                g.FillColor(new Col(0.84f, 0.2f, 0.22f));
                g.FillRect(-s * 0.55f, -s * 0.36f, s * 1.1f, s * 0.16f);
                break;
            case 2:
                g.StrokeColor(new Col(0.38f, 0.23f, 0.12f));
                g.LineWidth(Max(1.5f, s * 0.08f)); g.RoundCap();
                g.Move(-s * 0.7f, 0); g.Line(s * 0.7f, 0);
                g.Move(s * 0.25f, 0); g.Line(s * 0.45f, s * 0.3f);
                g.StrokePath();
                break;
            default:
                g.FillColor(new Col(0.12f, 0.12f, 0.14f));
                g.FillEllipse(-s, -s, s * 2, s * 2);
                break;
        }
        g.Restore();
    }
}
