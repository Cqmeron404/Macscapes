// Macscapes for Windows: desktop weather that lives *behind* your windows.
// Particles treat every app window as a solid object: they land on window tops, slide down
// window sides, and fly off when you drag a window. They are drawn at desktop level, so they
// can never cover or block what's in a window.
//
// This is the simulation from Sources/main.swift, ported to C#. One Simulation per screen,
// in local points with y up. Drawing goes through Gfx (Skia).

using SkiaSharp;

namespace Macscapes;

public sealed partial class Simulation
{
    public readonly IHost Host;
    readonly float frameX, frameY, frameW, frameH;   // this screen, global device pixels, y down
    public readonly float Scale;                     // device pixels per point
    public readonly Rect Bounds;
    public readonly float GroundY;
    readonly Rect coverRect;                         // the work area: a window that fills it hides everything
    public Effect Effect = Settings.Effect;

    List<P> particles = new();
    List<P> scratch = new();
    readonly List<Ball> balls = new();
    readonly List<Snowman> men = new();
    Ball? heldBall;
    Snowman? heldMan;
    bool optionDown;
    readonly Dictionary<long, Pile> piles = new();
    List<Pile> order = new();      // front-to-back windows, then ground
    List<Pile> orderSpare = new();
    readonly Pile ground;
    public bool Covered { get; private set; }

    double time;
    float spawnAcc;
    float flash;
    float nextLightning = Rnd(10, 25);
    readonly float dustDir = Coin() ? 1 : -1;
    float tumbleAcc;
    readonly List<Bolt> bolts = new();
    Tornado? tornado;
    float nextTornado = Rnd(5, 10);
    float debrisAcc;
    float water = -12;
    readonly List<(float x, double t)> ripples = new();
    readonly List<Fish> fish = new();
    float fishAcc;
    Boat? boat;
    float nextBoat = Rnd(5, 14);
    readonly List<IceShard> iceFalls = new();              // icicles knocked loose and falling
    readonly List<LightString> lightStrings = new();
    (SKPoint a, SKPoint b)? drawingLight;                   // a string being drawn with Alt-drag
    (int s, int a)? dragAnchor;                             // an existing attach point being moved
    bool dragMoved;
    float secondFlash = -1;
    int gen = -1;
    int relaxTick;

    SKPoint mouse = new(-9999, -9999);
    SKPoint mouseVel;
    float mouseStill;
    bool lastLeft;
    SKPoint lastDragPos;

    const long IconIdBase = WinInfo.IconIdBase;

    /// Preview-only: bit 1 skips piles, 2 icicles, 4 particles, so draw time can be attributed.
    public static int DebugSkip;

    public int ParticleCount => particles.Count;
    public float Water => water;
    public bool HasLights => lightStrings.Count > 0;
    public int BallCount => balls.Count;
    public int SnowmanCount => men.Count;
    public int BoltCount => bolts.Count;
    public float TornadoStrength => tornado?.Strength ?? 0;
    public float TornadoX => tornado?.X ?? float.NaN;
    public bool BoatAfloat => boat != null;
    public int FishCount => fish.Count;

    /// `frame` and `work` are this monitor's bounds and work area in global device pixels (y down).
    public Simulation(IHost host, float frameX, float frameY, float frameW, float frameH,
                      float workL, float workT, float workR, float workB, float scale)
    {
        Host = host;
        this.frameX = frameX; this.frameY = frameY; this.frameW = frameW; this.frameH = frameH;
        Scale = scale <= 0 ? 1 : scale;
        Bounds = new Rect(0, 0, frameW / Scale, frameH / Scale);
        // The taskbar plays the part of the Mac's Dock: snow settles on top of it.
        GroundY = Max(0, (frameY + frameH - workB) / Scale);
        coverRect = LocalRect(workL, workT, workR, workB);
        ground = new Pile(long.MinValue, new Rect(0, GroundY - 100_000, Bounds.Width, 100_000), ground: true);
        order.Add(ground);
    }

    SKPoint ToLocal(float gx, float gy) => new((gx - frameX) / Scale, (frameY + frameH - gy) / Scale);

    Rect LocalRect(float l, float t, float r, float b)
        => new((l - frameX) / Scale, (frameY + frameH - b) / Scale, (r - l) / Scale, (b - t) / Scale);

    public void ClearAll()
    {
        particles.Clear();
        balls.Clear(); men.Clear();
        heldBall = null; heldMan = null; optionDown = false;
        foreach (var p in piles.Values) p.Reset(p.Rect);
        ground.Reset(ground.Rect);
        fish.Clear(); boat = null;
        water = -12; ripples.Clear();
        iceFalls.Clear();
    }

    /// Effects whose fallen material is a smooth heightmap (snow, sand).
    bool Heaped => Effect == Effect.Snow || Effect == Effect.Dust;
    bool Rainy => Effect == Effect.Rain || Effect == Effect.Storm || Effect == Effect.Tornado;
    float WindK => (float)Settings.WindStrength;
    /// Horizontal drift per unit of fall speed (tan of the wind angle).
    float Slant => MathF.Tan(Clamp((float)Settings.WindAngle, -60, 60) * Pi / 180);
    /// Storm conditions boost the wind.
    float StormBoost => Effect switch
    {
        Effect.Storm => 1.8f,
        Effect.Tornado => tornado == null ? 2.4f : 3.4f,
        _ => 1,
    };

    /// Dust storm wind: gusty, mostly horizontal, in one direction per session.
    float DustWind
    {
        get
        {
            float dir = Settings.WindAngle > 2 ? 1 : Settings.WindAngle < -2 ? -1 : dustDir;
            return dir * Max(40, (250 + 190 * Sin(time * 0.23) + 90 * Sin(time * 0.71 + 1.3) + 40 * Sin(time * 2.3))
                                 * Max(0.25f, WindK) * (1 + Abs(Slant) * 0.5f));
        }
    }

    (float window, float ground) MaxH => Effect switch
    {
        Effect.Snow => (16, 30),
        Effect.Sakura or Effect.Leaves => (12, 22),
        Effect.Dust => (9, 18),
        Effect.Tornado => (10, 18),
        _ => (0, 0),
    };

    // MARK: windows

    readonly HashSet<long> seen = new();
    readonly List<long> gone = new();

    void SyncWindows()
    {
        if (Host.Generation == gen) return;
        gen = Host.Generation;
        float dt = Host.PollDT;
        seen.Clear();
        var newOrder = orderSpare;
        newOrder.Clear();
        Covered = false;
        foreach (var w in Host.Windows)
        {
            var r = LocalRect(w.L, w.T, w.R, w.B);
            if (!r.Intersects(Bounds)) continue;
            if (r.Inset(-2, -2).Contains(coverRect)) Covered = true;
            if (!seen.Add(w.Id)) continue;
            if (piles.TryGetValue(w.Id, out var p))
            {
                p.Radius = w.Radius;
                float dx = r.MinX - p.Rect.MinX, dy = r.MaxY - p.Rect.MaxY, dw = r.Width - p.Rect.Width;
                if (Abs(dx) > 0.5f || Abs(dy) > 0.5f || Abs(dw) > 0.5f)
                {
                    BreakIcicles(p, dx / dt, dy / dt);   // moving the window knocks its icicles off
                    p.Reset(r);                          // keep geometry fresh first …
                    Spill(p, r, dx / dt, dy / dt, old: true);
                    CarryBodies(w.Id, dx, dy, dx / dt, dy / dt);
                }
                else if (Abs(r.Height - p.Rect.Height) > 0.5f)
                {
                    p.Rect = r;                          // only the bottom edge moved: nothing on top is disturbed
                }
                newOrder.Add(p);
            }
            else
            {
                p = new Pile(w.Id, r, w.Radius);
                piles[w.Id] = p;
                newOrder.Add(p);
            }
        }
        gone.Clear();
        foreach (var id in piles.Keys) if (!seen.Contains(id)) gone.Add(id);
        foreach (var id in gone)
        {
            var p = piles[id];
            Spill(p, p.Rect, 0, 0, old: false);
            CarryBodies(id, 0, 0, 0, 1, release: true);
            piles.Remove(id);
        }
        newOrder.Add(ground);
        orderSpare = order;
        order = newOrder;
    }

    // Saved contents of a pile before reset, so Spill can read them.
    readonly Dictionary<long, (float[] h, List<Rest> rests)> pendingH = new();

    void Spill(Pile p, Rect r, float vx, float vy, bool old)
    {
        // When called after Reset (old == true) we read the snapshot taken in SnapshotBeforeMove().
        float[] hs; List<Rest> rests;
        if (old)
        {
            if (pendingH.TryGetValue(p.Id, out var snap)) { hs = snap.h; rests = snap.rests; }
            else { hs = Array.Empty<float>(); rests = new List<Rest>(); }
        }
        else { hs = p.H; rests = p.Rests; }
        pendingH.Remove(p.Id);
        float fvx = Clamp(vx, -2500, 2500), fvy = Clamp(vy, -2500, 2500);
        int budget = 700;
        if (Heaped)
        {
            for (int i = 0; i < hs.Length; i++)
            {
                float hh = hs[i];
                if (!(hh > 0.6f) || budget <= 0) continue;
                int n = Math.Min(budget, (int)(hh / 3) + 1);
                budget -= n;
                for (int k = 0; k < n; k++)
                {
                    var q = new P(r.MinX + i * Pile.Col + Rnd(0, 3), r.MaxY + Rnd(0, hh),
                                  fvx * 0.85f + Rnd(-40, 40), fvy * 0.85f + Rnd(10, 90),
                                  Effect == Effect.Dust ? Rnd(0.8f, 1.8f) : Rnd(1.4f, 3));
                    q.ignoreID = p.Id; q.ignoreT = 0.25f;
                    particles.Add(q);
                }
            }
        }
        foreach (var s in rests)
        {
            var q = new P(r.MinX + s.dx, r.MaxY + s.dy + 2,
                          fvx * 0.85f + Rnd(-50, 50), fvy * 0.85f + Rnd(20, 120), s.size);
            q.rot = s.rot; q.vrot = Rnd(-4, 4); q.hue = s.hue;
            q.ignoreID = p.Id; q.ignoreT = 0.25f;
            particles.Add(q);
        }
    }

    void SnapshotBeforeMove()
    {
        // Capture pile contents for windows that are about to be reset.
        if (Host.Generation == gen) return;
        foreach (var w in Host.Windows)
        {
            if (!piles.TryGetValue(w.Id, out var p)) continue;
            var r = LocalRect(w.L, w.T, w.R, w.B);
            if (Abs(r.MinX - p.Rect.MinX) > 0.5f || Abs(r.MaxY - p.Rect.MaxY) > 0.5f || Abs(r.Width - p.Rect.Width) > 0.5f)
                pendingH[p.Id] = ((float[])p.H.Clone(), new List<Rest>(p.Rests));
        }
    }

    // MARK: collision

    enum Hit { None, Landed, Removed }

    Hit Collide(ref P p, float px, float py, out Pile? landedOn, out float surfOut)
    {
        landedOn = null; surfOut = 0;
        foreach (var pile in order)
        {
            var r = pile.Rect;
            if (p.x < r.MinX || p.x >= r.MaxX) continue;
            float bas = pile.Base(p.x);
            float surf = bas + pile.HeightAt(p.x);
            if (p.y >= surf || p.y <= r.MinY) continue;
            if (p.ignoreT > 0 && p.ignoreID == pile.Id) continue;
            // came down onto the surface (including the curved corners)
            if (py >= bas - 0.5f)
            {
                if (Effect == Effect.Fireflies && p.kind == Kind.Main)
                {
                    p.y = surf + 0.5f; p.vy = Abs(p.vy) * 0.6f;
                    return Hit.None;
                }
                landedOn = pile; surfOut = surf;
                return Hit.Landed;
            }
            if (px < r.MinX) { p.x = r.MinX - 0.5f; p.vx = -Abs(p.vx) * 0.3f; return Hit.None; }
            if (px >= r.MaxX) { p.x = r.MaxX + 0.5f; p.vx = Abs(p.vx) * 0.3f; return Hit.None; }
            if (py <= r.MinY) { p.y = r.MinY - 0.5f; p.vy = -Abs(p.vy) * 0.3f; return Hit.None; }
            return Hit.Removed;      // a window appeared on top of it: it's hidden, drop it
        }
        return Hit.None;
    }

    bool IsFree(SKPoint pt)
    {
        if (pt.Y <= GroundY + 4) return false;
        foreach (var pile in order)
        {
            if (pile.IsGround) continue;
            if (pile.Rect.Inset(-6, -6).Contains(pt)) return false;
        }
        return true;
    }

    // MARK: step

    public void Step(float dt)
    {
        if (Effect != Settings.Effect) { Effect = Settings.Effect; ClearAll(); }
        Host.RefreshIfNeeded();
        SnapshotBeforeMove();
        SyncWindows();

        var m = ToLocal(Host.MouseX, Host.MouseY);
        PollButtons(m);
        if (Covered) return;
        time += dt;

        // pointer
        if (mouse.X > -9000)
        {
            float mvx = (m.X - mouse.X) / dt, mvy = (m.Y - mouse.Y) / dt;
            mouseVel = new SKPoint(mouseVel.X * 0.6f + mvx * 0.4f, mouseVel.Y * 0.6f + mvy * 0.4f);
        }
        mouse = m;
        float mSpeed = Hypot(mouseVel.X, mouseVel.Y);
        mouseStill = mSpeed < 20 ? mouseStill + dt : 0;

        Spawn(dt);
        if (mSpeed > 220 && Bounds.Inset(-40, -40).Contains(mouse)) BrushPiles();

        // lightning
        if (Rainy)
        {
            nextLightning -= dt;
            if (nextLightning <= 0)
            {
                flash = 1; secondFlash = 0.18f;
                switch (Effect)
                {
                    case Effect.Storm: nextLightning = Rnd(2.5f, 9); StrikeBolt(); break;
                    case Effect.Tornado: nextLightning = Rnd(6, 16); StrikeBolt(); break;
                    default: nextLightning = Rnd(18, 45); break;
                }
            }
            if (secondFlash > 0) { secondFlash -= dt; if (secondFlash <= 0) flash = 0.8f; }
        }
        flash = Max(0, flash - dt * 3.2f);
        foreach (var b in bolts) b.Life += dt;
        bolts.RemoveAll(b => b.Life > 0.45f);
        if (Effect == Effect.Tornado) StepTornado(dt); else tornado = null;
        StepWater(dt);

        float windK = WindK;
        float wind = (Sin(time * 0.13) * 22 + Sin(time * 0.41) * 10 + Sin(time * 1.7) * 6 * windK) * windK * StormBoost;
        float sl = Slant;
        var mh = MaxH;
        float dustWind = Effect == Effect.Dust ? DustWind : 0;
        var outp = scratch;
        outp.Clear();
        if (outp.Capacity < particles.Count) outp.Capacity = particles.Count;

        for (int idx = 0; idx < particles.Count; idx++)
        {
            var p = particles[idx];
            p.life += dt;
            if (p.ignoreT > 0) p.ignoreT -= dt;
            float px = p.x, py = p.y;

            if (p.kind == Kind.Splash)
            {
                p.vy -= 900 * dt;
            }
            else if (p.kind == Kind.Debris)
            {
                p.vy -= 700 * dt; p.rot += p.vrot * dt;
            }
            else if (p.kind == Kind.Runoff)
            {
                p.vy -= 1350 * dt;                              // falls fast once off the edge
                p.vx += (Abs(p.vy) * sl - p.vx) * dt * 2;       // leans with the wind angle
            }
            else if (p.kind == Kind.Spark)
            {
                p.vy -= 320 * dt; p.vx *= 1 - 0.8f * dt;
            }
            else switch (Effect)
            {
                case Effect.Snow:
                {
                    float tx = wind + Sin(time * 1.3 + p.phase) * 16 * Max(0.3f, windK) + Abs(p.vy) * sl;
                    p.vx += (tx - p.vx) * dt * 1.4f;
                    float tv = -(p.size * 18 + 22);
                    p.vy += (tv - p.vy) * dt * 2;
                    break;
                }
                case Effect.Rain:
                case Effect.Storm:
                case Effect.Tornado:
                    if (p.hue >= 20)     // flying leaves, twigs and paper
                    {
                        float tx = wind * 4 + Abs(p.vy) * sl + Sin(time * 1.4 + p.phase) * 90;
                        p.vx += (tx - p.vx) * dt * 1.3f;
                        float tv = -95 + Sin(time * 2.2 + p.phase) * 70;
                        p.vy += (tv - p.vy) * dt * 1.2f;
                        p.rot += p.vrot * dt;
                    }
                    else
                    {
                        p.vx += (wind * 3 + Abs(p.vy) * sl - p.vx) * dt * 2;
                    }
                    break;
                case Effect.Sakura:
                {
                    float tx = wind * 1.6f + Sin(time * 1.1 + p.phase) * 42 + Abs(p.vy) * sl;
                    p.vx += (tx - p.vx) * dt * 1.2f;
                    float tv = -42 + Sin(time * 2.1 + p.phase) * 16;
                    p.vy += (tv - p.vy) * dt * 1.5f;
                    p.rot += p.vrot * dt;
                    break;
                }
                case Effect.Leaves:
                {
                    float tx = wind * 2 + Sin(time * 0.9 + p.phase) * 55 + Abs(p.vy) * sl;
                    p.vx += (tx - p.vx) * dt * 1.0f;
                    float tv = -62 + Sin(time * 1.7 + p.phase) * 22;
                    p.vy += (tv - p.vy) * dt * 1.3f;
                    p.rot += p.vrot * dt;
                    break;
                }
                case Effect.Fireflies:
                {
                    p.vx += (Cos(time * 0.6 + p.phase * 3) * 30 + Rnd(-25, 25)) * dt;
                    p.vy += (Sin(time * 0.5 + p.phase * 2) * 30 + Rnd(-25, 25)) * dt;
                    if (mouseStill > 0.6f)
                    {
                        double a = time * 0.8 + p.phase;
                        float tx = mouse.X + Cos(a) * (24 + p.size * 10), ty = mouse.Y + Sin(a) * (24 + p.size * 10);
                        float dx = tx - p.x, dy = ty - p.y;
                        float d = Max(1, Hypot(dx, dy));
                        if (d < 700) { p.vx += dx / d * 70 * dt; p.vy += dy / d * 70 * dt; }
                    }
                    p.vx *= 1 - 0.6f * dt; p.vy *= 1 - 0.6f * dt;
                    float s = Hypot(p.vx, p.vy);
                    if (s > 70) { p.vx *= 70 / s; p.vy *= 70 / s; }
                    if (p.y > Bounds.MaxY - 40) p.vy -= 40 * dt;
                    break;
                }
                case Effect.Starfall:
                    break;
                case Effect.Dust:
                    if (p.hue == 9)      // tumbleweed: rolls and bounces downwind
                    {
                        p.vx += (dustWind * 0.75f - p.vx) * dt * 0.9f;
                        p.vy -= 520 * dt;
                        p.rot -= p.vx / Max(6, p.size) * dt;
                    }
                    else
                    {
                        float w = dustWind * (0.75f + 0.5f * Sin(p.phase * 7));
                        p.vx += (w - p.vx) * dt * 2.2f;
                        float tv = -28 + Sin(time * 3.1 + p.phase * 5) * 60;
                        p.vy += (tv - p.vy) * dt * 1.8f;
                    }
                    break;
            }

            // pointer wake for light falling things
            if (p.kind == Kind.Main && mSpeed > 150
                && (Effect == Effect.Snow || Effect == Effect.Sakura || Effect == Effect.Leaves))
            {
                float dx = p.x - mouse.X, dy = p.y - mouse.Y;
                float d2 = dx * dx + dy * dy;
                if (d2 < 90 * 90)
                {
                    float f = (1 - MathF.Sqrt(d2) / 90) * 5 * dt;
                    p.vx += mouseVel.X * f; p.vy += mouseVel.Y * f;
                    p.vrot += Rnd(-6, 6) * f;
                }
            }

            if (tornado != null && p.kind == Kind.Main) tornado.Pull(ref p, dt, time);

            p.x += p.vx * dt;
            p.y += p.vy * dt;

            if (p.life > p.maxLife) continue;
            // off-screen: drop it unless the wind is still carrying it in
            if (p.y < -80 || p.y > Bounds.MaxY + 600) continue;
            if ((p.x < -80 && p.vx <= 4) || (p.x > Bounds.MaxX + 80 && p.vx >= -4)
                || p.x < -Bounds.Width || p.x > Bounds.MaxX + Bounds.Width) continue;

            if (water > 0 && HandleWater(ref p, py, outp)) continue;

            switch (Collide(ref p, px, py, out var pile, out float surf))
            {
                case Hit.None:
                    outp.Add(p);
                    break;
                case Hit.Removed:
                    break;
                case Hit.Landed:
                    Land(p, pile!, surf, mh, outp);
                    break;
            }
        }
        scratch = particles;
        particles = outp;

        if (Effect == Effect.Snow) StepBodies(dt);

        // piles: settle, melt, age
        relaxTick += 1;
        StepLights(dt);
        StepIcicles(dt);
        bool doRelax = relaxTick % 4 == 0;
        foreach (var pile in order)
        {
            if (Heaped)
            {
                // Gentler smoothing on the ground so snow keeps its uneven drifts.
                if (doRelax) pile.Relax(pile.IsGround ? 2.4f : 1.6f, pile.IsGround ? 0.16f : 0.3f);
                pile.Decay((Effect == Effect.Dust ? 0.06f : 0.035f) * dt);
            }
            else if (pile.Rests.Count > 0)
            {
                pile.Decay(0.07f * dt);
                for (int i = 0; i < pile.Rests.Count; i++)
                {
                    var s = pile.Rests[i]; s.age += dt; pile.Rests[i] = s;
                }
                pile.Rests.RemoveAll(s => s.age > 150);
            }
        }
    }

    /// The Mac app watches global mouse events; here the left button is polled once per frame.
    void PollButtons(SKPoint m)
    {
        bool left = Host.LeftButton;
        if (left && !lastLeft)
        {
            LightMouse(m, 0, Host.Alt);
            ClickAt(m);
            lastDragPos = m;
        }
        else if (left && lastLeft)
        {
            if (m != lastDragPos) { LightMouse(m, 1, Host.Alt); lastDragPos = m; }
        }
        else if (!left && lastLeft)
        {
            LightMouse(m, 2, Host.Alt);
        }
        lastLeft = left;
    }

    void Land(P p, Pile pile, float surf, (float window, float ground) mh, List<P> outp)
    {
        if (p.kind == Kind.Debris)         // hats, carrots and sticks come to rest on the snow
        {
            var q = p; q.y = surf + 1; q.vx = 0; q.vy = 0; q.vrot = 0;
            outp.Add(q); return;
        }
        if (p.kind == Kind.Runoff)         // water running off an item: slide to the edge, then fall
        {
            if (pile.IsGround)
            {
                outp.Add(new P(p.x, surf + 1, Rnd(-40, 40), Rnd(30, 90), Rnd(0.7f, 1.1f))
                         { maxLife = 0.3f, kind = Kind.Splash });
            }
            else
            {
                bool left = (p.x - pile.Rect.MinX) < (pile.Rect.MaxX - p.x);
                var q = p;
                q.x = left ? pile.Rect.MinX - 1 : pile.Rect.MaxX + 1;
                q.y = surf; q.vx = left ? -18 : 18; q.vy = 0;
                q.ignoreID = pile.Id; q.ignoreT = 0.25f;
                outp.Add(q);
            }
            return;
        }
        if (p.kind != Kind.Main) return;
        float maxH = pile.IsGround ? mh.ground : mh.window;
        switch (Effect)
        {
            case Effect.Snow:
                pile.AddSnow(p.x, p.size, maxH);
                break;
            case Effect.Dust:
                if (p.hue == 9)      // tumbleweed bounces along
                {
                    var q = p; q.y = surf + 1;
                    q.vy = Max(90, Abs(p.vy) * 0.5f) + Rnd(0, 140);
                    q.ignoreID = pile.Id; q.ignoreT = 0.05f;
                    outp.Add(q);
                }
                else
                {
                    pile.AddSnow(p.x, p.size * 0.55f, maxH);
                }
                break;
            case Effect.Sakura:
            case Effect.Leaves:
                if (!pile.AddRest(p.x, p.size, p.hue, maxH))
                {
                    // surface is full here: tumble off
                    var q = p; q.y = surf + 1; q.vy = 20; q.vx += Coin() ? 60 : -60;
                    q.ignoreID = pile.Id; q.ignoreT = 0.15f;
                    outp.Add(q);
                }
                break;
            case Effect.Rain:
            case Effect.Storm:
            case Effect.Tornado:
                if (p.hue >= 20)
                {
                    if (Effect == Effect.Tornado && !pile.AddRest(p.x, p.size, p.hue, maxH))
                    {
                        var q = p; q.y = surf + 1; q.vy = 40; q.ignoreID = pile.Id; q.ignoreT = 0.15f;
                        outp.Add(q);
                    }
                    return;
                }
                // a splash where it hits …
                for (int k = RndInt(1, 2); k > 0; k--)
                {
                    outp.Add(new P(p.x, surf + 1, Rnd(-70, 70), Rnd(60, 150), Rnd(0.8f, 1.4f))
                             { maxLife = 0.45f, kind = Kind.Splash });
                }
                // … and on a window, some of it runs off the edge and trickles down to the bottom
                if (!pile.IsGround && Rnd(0, 1) < 0.5f)
                {
                    bool left = (p.x - pile.Rect.MinX) < (pile.Rect.MaxX - p.x);
                    var q = new P(left ? pile.Rect.MinX - 1 : pile.Rect.MaxX + 1, surf,
                                  left ? -16 : 16, 0, Rnd(1.6f, 2.6f)) { kind = Kind.Runoff };
                    q.ignoreID = pile.Id; q.ignoreT = 0.2f;
                    outp.Add(q);
                }
                break;
            case Effect.Starfall:
                for (int k = RndInt(10, 18); k > 0; k--)
                {
                    float a = Rnd(0.15f, Pi - 0.15f), s = Rnd(60, 260);
                    outp.Add(new P(p.x, surf + 1, Cos(a) * s + p.vx * 0.15f, Sin(a) * s, Rnd(0.8f, 1.8f))
                             { maxLife = Rnd(0.5f, 1.2f), hue = RndInt(0, 2), kind = Kind.Spark });
                }
                break;
            case Effect.Fireflies:
                break;
        }
    }

    void BrushPiles()
    {
        foreach (var pile in order)
        {
            var r = pile.Rect;
            if (!(mouse.X > r.MinX - 10 && mouse.X < r.MaxX + 10
                  && mouse.Y > r.MaxY - 8 && mouse.Y < r.MaxY + 40)) continue;
            if (Heaped)
            {
                int c = pile.Index(mouse.X);
                for (int j = Math.Max(0, c - 6); j <= Math.Min(pile.H.Length - 1, c + 6); j++)
                {
                    if (!(pile.H[j] > 1)) continue;
                    float take = pile.H[j] * 0.7f;
                    pile.H[j] -= take;
                    for (int k = (int)(take / 2.5f) + 1; k > 0; k--)
                    {
                        var q = new P(r.MinX + j * Pile.Col, r.MaxY + Rnd(0, take),
                                      mouseVel.X * 0.5f + Rnd(-40, 40), Abs(mouseVel.Y) * 0.3f + Rnd(40, 140),
                                      Rnd(1.4f, 3));
                        q.ignoreID = pile.Id; q.ignoreT = 0.2f;
                        particles.Add(q);
                    }
                }
            }
            else if (pile.Rests.Count > 0)
            {
                pile.Rests.RemoveAll(s =>
                {
                    float x = r.MinX + s.dx, y = r.MaxY + s.dy;
                    if (!(Hypot(x - mouse.X, y - mouse.Y) < 46)) return false;
                    var q = new P(x, y + 2, mouseVel.X * 0.6f + Rnd(-40, 40),
                                  Abs(mouseVel.Y) * 0.3f + Rnd(60, 180), s.size);
                    q.rot = s.rot; q.vrot = Rnd(-8, 8); q.hue = s.hue;
                    q.ignoreID = pile.Id; q.ignoreT = 0.2f;
                    particles.Add(q);
                    int i = pile.Index(x);
                    pile.H[i] = Max(0, pile.H[i] - s.size * 0.3f);
                    return true;
                });
            }
        }
    }

    void Spawn(float dt)
    {
        float lp = Host.LowPower ? 0.5f : 1;
        float k = (float)Settings.Intensity * lp * Bounds.Width / 1000;
        float top = Bounds.MaxY + 8;
        if (particles.Count >= 4000) return;

        if (Effect == Effect.Fireflies)
        {
            int target = (int)(28 * k);
            int tries = 0;
            int live = 0;
            foreach (var q in particles) if (q.kind == Kind.Main) live++;
            while (live < target && tries < 20)
            {
                tries += 1;
                var pt = new SKPoint(Rnd(0, Bounds.Width), Rnd(GroundY + 10, Bounds.MaxY - 30));
                if (IsFree(pt))
                {
                    particles.Add(new P(pt.X, pt.Y, Rnd(-20, 20), Rnd(-20, 20), Rnd(0.9f, 1.8f)));
                    live += 1;
                }
            }
            return;
        }

        float rate = Effect switch
        {
            Effect.Snow => 42 * k,
            Effect.Rain => 240 * k,
            Effect.Storm => 420 * k,
            Effect.Tornado => 380 * k,
            Effect.Sakura => 9 * k,
            Effect.Leaves => 5 * k,
            Effect.Starfall => Max(0.25f, 0.45f * k),
            Effect.Dust => 260 * k,
            _ => 0,
        };
        float slant = Slant;
        spawnAcc += rate * dt;
        while (spawnAcc >= 1)
        {
            spawnAcc -= 1;
            // with a slanted wind, spawn far enough upwind to cover the screen
            float reach = slant * Bounds.Height;
            float x = Rnd(Min(-0.1f * Bounds.Width, -0.1f * Bounds.Width - reach),
                          Max(1.1f * Bounds.Width, 1.1f * Bounds.Width - reach));
            switch (Effect)
            {
                case Effect.Snow:
                {
                    float s = Rnd(1.2f, 3.6f);
                    float vy = -(s * 18 + 22);
                    float drift = Abs(vy) * slant;                 // match the wind so flakes don't curl in late
                    if (Abs(slant) > 0.12f && Rnd(0, 1) < Min(0.6f, Abs(slant) * 0.55f))
                    {
                        // seed from the upwind side too, so a cross-wind leaves no bare triangles at the edges
                        bool fromLeft = slant > 0;
                        particles.Add(new P(fromLeft ? -6 : Bounds.Width + 6, Rnd(GroundY, top), drift, vy, s));
                    }
                    else
                    {
                        particles.Add(new P(x, top, drift, vy, s));
                    }
                    break;
                }
                case Effect.Rain:
                case Effect.Storm:
                case Effect.Tornado:
                {
                    float heavy = Effect == Effect.Rain ? 1 : 1.15f;
                    float vy = -Rnd(720, 950) * heavy;
                    particles.Add(new P(x, top + Rnd(0, 40), Abs(vy) * slant, vy, Rnd(10, 18) * heavy));
                    break;
                }
                case Effect.Sakura:
                {
                    var p = new P(x, top, 0, -40, Rnd(3.5f, 6.5f)) { hue = RndInt(0, 2) };
                    p.rot = Rnd(0, Pi * 2); p.vrot = Rnd(-2.5f, 2.5f);
                    particles.Add(p);
                    break;
                }
                case Effect.Leaves:
                {
                    var p = new P(x, top, 0, -60, Rnd(6, 10)) { hue = RndInt(0, 4) };
                    p.rot = Rnd(0, Pi * 2); p.vrot = Rnd(-3, 3);
                    particles.Add(p);
                    break;
                }
                case Effect.Starfall:
                {
                    float dir = Coin() ? -1 : 1;
                    float sx = dir < 0 ? Rnd(0.3f, 1.25f) * Bounds.Width : Rnd(-0.25f, 0.7f) * Bounds.Width;
                    particles.Add(new P(sx, top + 20, dir * Rnd(260, 460), -Rnd(320, 540), Rnd(1.6f, 2.4f)));
                    break;
                }
                case Effect.Dust:
                {
                    // blown in from the upwind edge, plus some from above
                    bool fromSide = Coin() || Coin();
                    float sx = fromSide ? (dustDir > 0 ? -8 : Bounds.MaxX + 8) : x;
                    float sy = fromSide ? Rnd(GroundY, Bounds.MaxY) : top;
                    particles.Add(new P(sx, sy, DustWind * Rnd(0.6f, 1.1f), Rnd(-40, 20), Rnd(0.7f, 2.2f))
                                  { hue = RndInt(0, 3) });
                    break;
                }
            }
        }
        if (Effect == Effect.Tornado)      // wind-blown debris from the upwind side
        {
            float dir = Settings.WindAngle >= 0 ? 1 : -1;
            debrisAcc += dt * 9 * k * (tornado == null ? 1 : 2.8f);
            while (debrisAcc >= 1)
            {
                debrisAcc -= 1;
                var p = new P(dir > 0 ? Rnd(-40, -10) : Bounds.MaxX + Rnd(10, 40), Rnd(GroundY + 20, Bounds.MaxY),
                              dir * Rnd(150, 350), Rnd(-40, 60), Rnd(5, 9)) { hue = RandomDebrisHue() };
                p.rot = Rnd(0, Pi * 2); p.vrot = Rnd(-8, 8);
                particles.Add(p);
            }
        }
        if (Effect == Effect.Dust)
        {
            tumbleAcc += dt * 0.09f * (float)Settings.Intensity;
            if (tumbleAcc >= 1)
            {
                tumbleAcc = 0;
                var p = new P(dustDir > 0 ? -30 : Bounds.MaxX + 30, Rnd(GroundY + 60, Bounds.MaxY * 0.75f),
                              DustWind * 0.6f, 0, Rnd(12, 22)) { hue = 9 };
                p.phase = Rnd(0, 100);
                particles.Add(p);
            }
        }
    }

    // MARK: drawing

    static readonly Col[] PetalCols =
    {
        new(1.0f, 0.80f, 0.86f), new(0.98f, 0.70f, 0.79f), new(1.0f, 0.90f, 0.93f),
    };
    static readonly Col[] LeafCols =
    {
        new(0.86f, 0.36f, 0.12f), new(0.94f, 0.56f, 0.16f), new(0.74f, 0.20f, 0.10f),
        new(0.95f, 0.76f, 0.27f), new(0.55f, 0.30f, 0.12f),
    };
    static readonly Col[] GreenLeafCols =
    {
        new(0.30f, 0.62f, 0.22f), new(0.42f, 0.72f, 0.28f), new(0.22f, 0.50f, 0.20f), new(0.55f, 0.78f, 0.33f),
    };
    static readonly Col[] SparkCols =
    {
        new(1, 0.95f, 0.8f), new(1, 0.75f, 0.4f), new(0.75f, 0.85f, 1),
    };
    static readonly Grad Glow = new(
        new[] { new Col(1, 0.93f, 0.55f, 0.85f), new Col(0.85f, 1, 0.4f, 0.25f), new Col(0.8f, 1, 0.3f, 0) },
        new[] { 0, 0.3f, 1 });
    static readonly Grad SnowPileGrad = new(
        new[] { new Col(1, 1, 1, 0.97f), new Col(0.93f, 0.95f, 0.99f, 0.95f), new Col(0.80f, 0.86f, 0.95f, 0.92f) },
        new[] { 0, 0.45f, 1 });
    static readonly Grad SandPileGrad = new(
        new[] { new Col(0.93f, 0.80f, 0.60f, 0.97f), new Col(0.82f, 0.65f, 0.44f, 0.96f), new Col(0.62f, 0.45f, 0.28f, 0.94f) },
        new[] { 0, 0.45f, 1 });
    static readonly Col[] SandCols =
    {
        new(0.86f, 0.70f, 0.48f, 0.55f), new(0.78f, 0.60f, 0.38f, 0.55f),
        new(0.93f, 0.82f, 0.62f, 0.5f), new(0.66f, 0.50f, 0.32f, 0.55f),
    };

    void DrawPetal(Gfx g, float x, float y, float s, float rot, float flip, int hue, float a)
    {
        g.Save();
        g.Translate(x, y); g.Rotate(rot); g.Scale(1, flip);
        g.Alpha(a);
        g.FillColor(PetalCols[hue % 3]);
        g.Move(-s, 0);
        g.Curve(s, s * 0.18f, -s * 0.6f, s * 0.9f, s * 0.5f, s * 0.8f);
        g.Line(s * 0.7f, 0);
        g.Line(s, -s * 0.18f);
        g.Curve(-s, 0, s * 0.5f, -s * 0.8f, -s * 0.6f, -s * 0.9f);
        g.FillPath();
        g.Restore();
    }

    void DrawLeaf(Gfx g, float x, float y, float s, float rot, float flip, int hue, float a, bool green = false)
    {
        g.Save();
        g.Translate(x, y); g.Rotate(rot); g.Scale(1, flip);
        g.Alpha(a);
        g.FillColor(green ? GreenLeafCols[hue % 4] : LeafCols[hue % 5]);
        g.Move(-s, 0);
        g.Quad(s, 0, -s * 0.1f, s * 0.75f);
        g.Quad(-s, 0, -s * 0.1f, -s * 0.75f);
        g.FillPath();
        g.StrokeColor(new Col(0.35f, 0.16f, 0.06f, 0.55f));
        g.LineWidth(0.8f);
        g.Move(-s * 1.35f, -s * 0.05f); g.Line(s * 0.8f, 0);
        g.StrokePath();
        g.Restore();
    }

    void DrawTumbleweed(Gfx g, in P p)
    {
        float r = p.size;
        g.Save();
        g.Translate(p.x, p.y + r);      // p.y is the contact point
        g.Rotate(p.rot);
        g.Shadow(0, -2, 4, new Col(0.2f, 0.12f, 0.05f, 0.35f));
        g.StrokeColor(new Col(0.58f, 0.42f, 0.24f, 0.95f));
        g.LineWidth(1.3f);
        for (int k = 0; k < 9; k++)                         // tangled loops
        {
            float a = k * 0.7f + p.phase;
            float rx = r * (0.55f + 0.4f * Abs(Sin(a * 1.7f))), ry = r * (0.35f + 0.5f * Abs(Cos(a * 1.3f)));
            g.Save(); g.Rotate(a);
            g.StrokeEllipse(-rx, -ry, rx * 2, ry * 2);
            g.Restore();
        }
        g.StrokeColor(new Col(0.42f, 0.29f, 0.15f, 0.9f));
        g.LineWidth(0.9f);
        for (int k = 0; k < 6; k++)
        {
            float a = k * 1.05f + p.phase * 0.3f;
            g.Move(Cos(a) * r * 0.2f, Sin(a) * r * 0.2f);
            g.Line(Cos(a + 0.4f) * r * 0.95f, Sin(a + 0.4f) * r * 0.95f);
        }
        g.StrokePath();
        g.Restore();
    }

    float[] smoothA = new float[64], smoothB = new float[64];
    SKPoint[] pilePts = new SKPoint[64];
    readonly SKPath pilePath = new();
    readonly SKPath batchA = new(), batchB = new();

    /// Draws the whole scene. The canvas must already be set up in points with y up.
    public void Draw(Gfx g)
    {
        if (Covered) return;

        if (flash > 0)
        {
            g.FillColor(new Col(0.85f, 0.9f, 1, flash * 0.22f));
            g.FillRect(Bounds);
        }
        if (Effect == Effect.Dust)      // sandy haze behind the windows, thicker in gusts
        {
            float gust = Clamp(Abs(DustWind) / 560, 0, 1);
            g.FillColor(new Col(0.74f, 0.55f, 0.33f, 0.07f + 0.13f * gust));
            g.FillRect(Bounds);
        }

        if (Effect == Effect.Storm || Effect == Effect.Tornado)   // dark storm light behind the windows
        {
            float a = Effect == Effect.Storm ? 0.12f : (tornado == null ? 0.14f : 0.22f);
            g.FillColor(new Col(0.16f, 0.19f, 0.24f, a));
            g.FillRect(Bounds);
        }
        DrawBolts(g);
        tornado?.Draw(g, time);

        // piles
        foreach (var pile in order)
        {
            if ((DebugSkip & 1) != 0) break;
            var r = pile.Rect;
            if (Heaped)
            {
                if (!pile.AnyAbove(0.3f)) continue;
                float x0 = Max(r.MinX, -10), x1 = Min(r.MaxX, Bounds.MaxX + 10);
                int i0 = pile.Index(x0), i1 = pile.Index(x1);
                int n = i1 - i0 + 1;
                if (n < 1) continue;
                if (smoothA.Length < n)
                {
                    smoothA = new float[n * 2]; smoothB = new float[n * 2]; pilePts = new SKPoint[n * 2];
                }

                // Smooth the heightmap for drawing so the surface reads as soft drifts, not steps.
                var s = smoothA; var t = smoothB;
                Array.Copy(pile.H, i0, s, 0, n);
                if (n > 2)
                {
                    for (int pass = 0; pass < 3; pass++)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            float a = s[Math.Max(0, i - 2)], b = s[Math.Max(0, i - 1)],
                                  d = s[Math.Min(n - 1, i + 1)], e = s[Math.Min(n - 1, i + 2)];
                            t[i] = (a + 2 * b + 3 * s[i] + 2 * d + e) / 9;
                        }
                        (s, t) = (t, s);
                    }
                }
                float peak = 0;
                for (int k = 0; k < n; k++)
                {
                    float x = r.MinX + (i0 + k + 0.5f) * Pile.Col;
                    pilePts[k] = new SKPoint(x, pile.Base(x) + s[k]);
                    if (s[k] > peak) peak = s[k];
                }

                var path = pilePath;
                path.Reset();
                path.MoveTo(x0, pile.Base(x0));
                path.LineTo(pilePts[0]);
                // Quadratic curves through midpoints give a smooth, rounded surface.
                if (n > 2)
                {
                    for (int k = 1; k < n - 1; k++)
                    {
                        float mx = (pilePts[k].X + pilePts[k + 1].X) / 2, my = (pilePts[k].Y + pilePts[k + 1].Y) / 2;
                        path.Quad(mx, my, pilePts[k].X, pilePts[k].Y);
                    }
                }
                path.LineTo(pilePts[n - 1]);
                path.LineTo(x1, pile.Base(x1));
                for (int k = n - 1; k >= 0; k--)   // back along the shape's curved top
                    path.LineTo(pilePts[k].X, pile.Base(pilePts[k].X));
                path.Close();

                g.Save();
                // 1) soft glow so the top edge feathers into the background
                bool sand = Effect == Effect.Dust;
                if (sand) g.Shadow(0, 0, 4, new Col(0.85f, 0.66f, 0.42f, 0.5f));
                else g.Shadow(0, 0, 6, new Col(0.92f, 0.95f, 1, 0.75f));
                g.FillColor(sand ? new Col(0.84f, 0.68f, 0.47f, 0.95f) : new Col(0.95f, 0.97f, 1, 0.9f));
                g.FillP(path);
                g.Restore();
                // 2) gentle top-to-bottom shading: bright crust, cool blue-grey underneath
                g.Save();
                g.ClipP(path);
                g.LinearGradient(sand ? SandPileGrad : SnowPileGrad, 0, r.MaxY + peak, 0, r.MaxY - 2);
                g.Restore();
            }
            else if (Effect == Effect.Sakura || Effect == Effect.Leaves || Effect == Effect.Tornado)
            {
                foreach (var s in pile.Rests)
                {
                    float a = s.age > 145 ? Max(0, (150 - s.age) / 5) : 1;
                    float x = r.MinX + s.dx, y = r.MaxY + s.dy;
                    if (Effect == Effect.Sakura) DrawPetal(g, x, y, s.size, s.rot, 0.55f, s.hue, a * 0.95f);
                    else if (Effect == Effect.Tornado) DrawStormDebris(g, x, y, s.size, s.rot * 0.25f, 0.6f, s.hue, a);
                    else DrawLeaf(g, x, y, s.size, s.rot * 0.25f, 0.6f, s.hue, a);
                }
            }
        }

        if ((DebugSkip & 2) == 0) DrawIcicles(g);
        if (Effect == Effect.Snow) DrawBodies(g);
        DrawWater(g);
        DrawBoat(g);
        DrawLights(g);      // behind every window, so the strings never cover window content

        // particles
        if ((DebugSkip & 4) != 0) return;
        var ps = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(particles);
        switch (Effect)
        {
            case Effect.Snow:
            {
                var path = batchA; path.Reset();
                foreach (ref readonly var p in ps)
                    if (p.kind != Kind.Debris) path.AddCircle(p.x, p.y, p.size / 2);
                g.FillColor(new Col(1, 1, 1, 0.9f));
                g.FillP(path);
                foreach (ref readonly var p in ps)
                    if (p.kind == Kind.Debris) DrawDebris(g, p);
                break;
            }
            case Effect.Rain:
            case Effect.Storm:
            case Effect.Tornado:
            {
                var path = batchA; path.Reset();
                var sp = batchB; sp.Reset();
                foreach (ref readonly var p in ps)
                    if (p.hue >= 20) DrawStormDebris(g, p.x, p.y, p.size, p.rot, Sin(time * 3 + p.phase), p.hue, 1);
                foreach (ref readonly var p in ps)
                {
                    if (p.hue >= 20) continue;
                    if (p.kind == Kind.Spark)            // lightning impact
                    {
                        float a = Max(0, 1 - p.life / p.maxLife);
                        g.FillColor(SparkCols[2].WithAlpha(a));
                        g.FillEllipse(p.x - p.size, p.y - p.size, p.size * 2, p.size * 2);
                    }
                    else if (p.kind == Kind.Splash)
                    {
                        sp.Ellipse(p.x - p.size, p.y - p.size, p.size * 2, p.size * 2);
                    }
                    else if (p.kind == Kind.Runoff)      // a rounded droplet trickling down
                    {
                        sp.Ellipse(p.x - p.size * 0.6f, p.y - p.size, p.size * 1.2f, p.size * 2);
                    }
                    else
                    {
                        float v = Max(1, Hypot(p.vx, p.vy));
                        path.MoveTo(p.x, p.y);
                        path.LineTo(p.x - p.vx / v * p.size, p.y - p.vy / v * p.size);
                    }
                }
                g.StrokeColor(new Col(0.78f, 0.86f, 1, 0.55f));
                g.LineWidth(1.1f); g.RoundCap();
                g.StrokeP(path);
                g.FillColor(new Col(0.85f, 0.92f, 1, 0.6f));
                g.FillP(sp);
                break;
            }
            case Effect.Sakura:
                foreach (ref readonly var p in ps)
                    DrawPetal(g, p.x, p.y, p.size, p.rot, Sin(time * 3 + p.phase), p.hue, 0.95f);
                break;
            case Effect.Leaves:
                foreach (ref readonly var p in ps)
                    DrawLeaf(g, p.x, p.y, p.size, p.rot, Sin(time * 2.4 + p.phase), p.hue, 1);
                break;
            case Effect.Fireflies:
                foreach (ref readonly var p in ps)
                {
                    float b = MathF.Pow(0.5f + 0.5f * Sin(time * 1.7 + p.phase * 5), 2.2f);
                    float rad = p.size * 5;
                    g.Save();
                    g.Alpha(0.15f + 0.85f * b);
                    g.RadialGradient(Glow, p.x, p.y, p.x, p.y, rad);
                    g.Restore();
                }
                break;
            case Effect.Dust:
                g.RoundCap();
                for (int hue = 0; hue < 4; hue++)
                {
                    var path = batchA; path.Reset();
                    foreach (ref readonly var p in ps)
                    {
                        if (p.hue != hue) continue;
                        path.MoveTo(p.x, p.y);
                        path.LineTo(p.x - p.vx * 0.014f * p.size, p.y - p.vy * 0.014f * p.size);
                    }
                    g.StrokeColor(SandCols[hue]); g.LineWidth(hue == 3 ? 1.6f : 1.1f);
                    g.StrokeP(path);
                }
                foreach (ref readonly var p in ps)
                    if (p.hue == 9) DrawTumbleweed(g, p);
                break;
            case Effect.Starfall:
                foreach (ref readonly var p in ps)
                {
                    if (p.kind == Kind.Spark)
                    {
                        float a = Max(0, 1 - p.life / p.maxLife);
                        g.FillColor(SparkCols[p.hue % 3].WithAlpha(a));
                        g.FillEllipse(p.x - p.size / 2, p.y - p.size / 2, p.size, p.size);
                    }
                    else
                    {
                        float v = Max(1, Hypot(p.vx, p.vy)), ux = p.vx / v, uy = p.vy / v;
                        const float len = 110;
                        g.RoundCap();
                        for (int seg = 0; seg < 8; seg++)
                        {
                            float t0 = seg / 8f, t1 = (seg + 1) / 8f;
                            g.StrokeColor(new Col(0.85f, 0.9f, 1, (1 - t0) * 0.7f));
                            g.LineWidth(p.size * (1 - t0 * 0.8f));
                            g.Move(p.x - ux * len * t0, p.y - uy * len * t0);
                            g.Line(p.x - ux * len * t1, p.y - uy * len * t1);
                            g.StrokePath();
                        }
                        g.FillColor(new Col(1, 1, 1, 1));
                        g.FillEllipse(p.x - p.size, p.y - p.size, p.size * 2, p.size * 2);
                    }
                }
                break;
        }
    }
}
