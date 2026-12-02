// Macscapes for Windows: a thin CoreGraphics-shaped layer over Skia, so the drawing code ported
// from Swift keeps the same structure (a current path, fill/stroke state, global alpha, shadows,
// a save/restore stack). The canvas is flipped by the caller so y points up, as on the Mac.

using SkiaSharp;

namespace Macscapes;

public readonly struct Col
{
    public readonly float R, G, B, A;
    public Col(float r, float g, float b, float a = 1) { R = r; G = g; B = b; A = a; }
    public Col WithAlpha(float a) => new(R, G, B, a);
    public SKColor ToSk(float mul = 1) => new(B8(R), B8(G), B8(B), B8(A * mul));
    static byte B8(float v) => float.IsNaN(v) ? (byte)0 : (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
}

/// A gradient's stops, built once and reused every frame.
public sealed class Grad
{
    public readonly SKColor[] Colors;
    public readonly float[] Locs;
    public Grad(Col[] colors, float[] locs)
    {
        Colors = colors.Select(c => c.ToSk()).ToArray();
        Locs = locs;
    }
}

public static class PathExt
{
    /// CoreGraphics argument order: destination first, then the control point.
    public static void Quad(this SKPath p, float toX, float toY, float cx, float cy) => p.QuadTo(cx, cy, toX, toY);
    public static void Curve(this SKPath p, float toX, float toY, float c1x, float c1y, float c2x, float c2y)
        => p.CubicTo(c1x, c1y, c2x, c2y, toX, toY);
    public static void Ellipse(this SKPath p, float x, float y, float w, float h) => p.AddOval(new SKRect(x, y, x + w, y + h));
    public static void Lines(this SKPath p, IReadOnlyList<SKPoint> pts)
    {
        if (pts.Count == 0) return;
        p.MoveTo(pts[0]);
        for (int i = 1; i < pts.Count; i++) p.LineTo(pts[i]);
    }
}

public sealed class Gfx : IDisposable
{
    struct State
    {
        public float Alpha;
        public Col Fill, Stroke;
        public float LineWidth;
        public SKStrokeCap Cap;
        public SKStrokeJoin Join;
        public bool HasShadow;
        public float ShadowDx, ShadowDy, ShadowSigma;
        public Col ShadowCol;
    }

    SKCanvas c = null!;
    State s;
    readonly Stack<State> stack = new();
    readonly SKPath path = new();
    readonly SKPaint fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    readonly SKPaint stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    readonly SKPaint grad = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    readonly SKPaint shadow = new() { IsAntialias = true };
    readonly Dictionary<float, SKMaskFilter> blurs = new();

    public void Begin(SKCanvas canvas)
    {
        c = canvas;
        stack.Clear();
        path.Reset();
        s = new State
        {
            Alpha = 1, Fill = new Col(0, 0, 0), Stroke = new Col(0, 0, 0), LineWidth = 1,
            Cap = SKStrokeCap.Butt, Join = SKStrokeJoin.Miter, HasShadow = false,
        };
    }

    // MARK: state

    public void Save() { stack.Push(s); c.Save(); }
    public void Restore() { c.Restore(); if (stack.Count > 0) s = stack.Pop(); }
    public void Translate(float x, float y) => c.Translate(x, y);
    public void Rotate(float radians) => c.RotateRadians(radians);
    public void Scale(float x, float y) => c.Scale(x, y);
    public void Alpha(float a) => s.Alpha = Clamp(a, 0, 1);
    public void FillColor(Col col) => s.Fill = col;
    public void StrokeColor(Col col) => s.Stroke = col;
    public void LineWidth(float w) => s.LineWidth = w;
    public void RoundCap() => s.Cap = SKStrokeCap.Round;
    public void RoundJoin() => s.Join = SKStrokeJoin.Round;
    public void NoShadow() => s.HasShadow = false;

    /// A soft shadow (or glow, with no offset) under everything drawn until NoShadow or Restore.
    /// CoreGraphics' blur radius is roughly twice a Gaussian sigma.
    public void Shadow(float dx, float dy, float blur, Col color)
    {
        s.HasShadow = true;
        s.ShadowDx = dx; s.ShadowDy = dy; s.ShadowSigma = blur * 0.5f; s.ShadowCol = color;
    }

    SKPaint FillPaint()
    {
        fill.Color = s.Fill.ToSk(s.Alpha);
        return fill;
    }

    SKPaint StrokePaint()
    {
        stroke.Color = s.Stroke.ToSk(s.Alpha);
        stroke.StrokeWidth = s.LineWidth;
        stroke.StrokeCap = s.Cap;
        stroke.StrokeJoin = s.Join;
        return stroke;
    }

    /// The shadow is the same shape drawn first through a blur. A blurred mask is far cheaper on the
    /// CPU than a drop-shadow image filter, which matters because every frame is drawn in software.
    SKPaint ShadowPaint(bool stroked)
    {
        // As in CoreGraphics, a shadow is only as opaque as the thing casting it.
        shadow.Color = s.ShadowCol.ToSk(s.Alpha * (stroked ? s.Stroke.A : s.Fill.A));
        shadow.Style = stroked ? SKPaintStyle.Stroke : SKPaintStyle.Fill;
        if (stroked)
        {
            shadow.StrokeWidth = s.LineWidth;
            shadow.StrokeCap = s.Cap;
            shadow.StrokeJoin = s.Join;
        }
        SKMaskFilter? blur = null;
        if (s.ShadowSigma > 0.05f && !blurs.TryGetValue(s.ShadowSigma, out blur))
        {
            if (blurs.Count > 32) { foreach (var old in blurs.Values) old.Dispose(); blurs.Clear(); }
            blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, s.ShadowSigma);
            blurs[s.ShadowSigma] = blur;
        }
        shadow.MaskFilter = blur;
        return shadow;
    }

    void DrawPath(SKPath p, bool stroked)
    {
        if (s.HasShadow)
        {
            c.Save();
            c.Translate(s.ShadowDx, s.ShadowDy);
            c.DrawPath(p, ShadowPaint(stroked));
            c.Restore();
        }
        c.DrawPath(p, stroked ? StrokePaint() : FillPaint());
    }

    void DrawOval(SKRect r, bool stroked)
    {
        if (s.HasShadow)
        {
            c.Save();
            c.Translate(s.ShadowDx, s.ShadowDy);
            c.DrawOval(r, ShadowPaint(stroked));
            c.Restore();
        }
        c.DrawOval(r, stroked ? StrokePaint() : FillPaint());
    }

    void DrawRect(SKRect r, bool stroked)
    {
        if (s.HasShadow)
        {
            c.Save();
            c.Translate(s.ShadowDx, s.ShadowDy);
            c.DrawRect(r, ShadowPaint(stroked));
            c.Restore();
        }
        c.DrawRect(r, stroked ? StrokePaint() : FillPaint());
    }

    // MARK: the current path

    public void Move(float x, float y) => path.MoveTo(x, y);
    public void Line(float x, float y) => path.LineTo(x, y);
    public void Move(SKPoint p) => path.MoveTo(p);
    public void Line(SKPoint p) => path.LineTo(p);
    public void Quad(float toX, float toY, float cx, float cy) => path.QuadTo(cx, cy, toX, toY);
    public void Curve(float toX, float toY, float c1x, float c1y, float c2x, float c2y)
        => path.CubicTo(c1x, c1y, c2x, c2y, toX, toY);
    public void Close() => path.Close();
    public void AddEllipse(float x, float y, float w, float h) => path.AddOval(new SKRect(x, y, x + w, y + h));
    public void AddRoundRect(float x, float y, float w, float h, float r) => path.AddRoundRect(new SKRect(x, y, x + w, y + h), r, r);

    public void FillPath() { DrawPath(path, false); path.Reset(); }
    public void StrokePath() { DrawPath(path, true); path.Reset(); }
    public void ClipPath() { c.ClipPath(path, SKClipOperation.Intersect, true); path.Reset(); }

    // MARK: shapes that don't touch the current path

    public void FillP(SKPath p) => DrawPath(p, false);
    public void StrokeP(SKPath p) => DrawPath(p, true);
    public void ClipP(SKPath p) => c.ClipPath(p, SKClipOperation.Intersect, true);
    public void FillRect(float x, float y, float w, float h) => DrawRect(new SKRect(x, y, x + w, y + h), false);
    public void FillRect(Rect r) => FillRect(r.X, r.Y, r.W, r.H);
    public void StrokeRect(float x, float y, float w, float h) => DrawRect(new SKRect(x, y, x + w, y + h), true);
    public void FillEllipse(float x, float y, float w, float h) => DrawOval(new SKRect(x, y, x + w, y + h), false);
    public void StrokeEllipse(float x, float y, float w, float h) => DrawOval(new SKRect(x, y, x + w, y + h), true);
    public void FillCircle(float cx, float cy, float r) => DrawOval(new SKRect(cx - r, cy - r, cx + r, cy + r), false);

    // MARK: gradients (they fill the current clip, as in CoreGraphics)

    public void LinearGradient(Grad g, float x0, float y0, float x1, float y1)
    {
        using var sh = SKShader.CreateLinearGradient(new SKPoint(x0, y0), new SKPoint(x1, y1),
                                                     g.Colors, g.Locs, SKShaderTileMode.Clamp);
        grad.Shader = sh;
        grad.Color = new SKColor(255, 255, 255, (byte)(s.Alpha * 255));
        c.DrawPaint(grad);
        grad.Shader = null;
    }

    /// `extend` fills the whole clip past the end circle; otherwise only the end circle is painted.
    public void RadialGradient(Grad g, float sx, float sy, float ex, float ey, float endRadius, bool extend = false)
    {
        if (endRadius <= 0) return;
        bool same = sx == ex && sy == ey;
        using var sh = same
            ? SKShader.CreateRadialGradient(new SKPoint(ex, ey), endRadius, g.Colors, g.Locs, SKShaderTileMode.Clamp)
            : SKShader.CreateTwoPointConicalGradient(new SKPoint(sx, sy), 0, new SKPoint(ex, ey), endRadius,
                                                     g.Colors, g.Locs, SKShaderTileMode.Clamp);
        grad.Shader = sh;
        grad.Color = new SKColor(255, 255, 255, (byte)(s.Alpha * 255));
        if (extend) c.DrawPaint(grad);
        else c.DrawCircle(ex, ey, endRadius, grad);
        grad.Shader = null;
    }

    public void Dispose()
    {
        foreach (var f in blurs.Values) f.Dispose();
        blurs.Clear();
        path.Dispose(); fill.Dispose(); stroke.Dispose(); grad.Dispose(); shadow.Dispose();
    }
}
