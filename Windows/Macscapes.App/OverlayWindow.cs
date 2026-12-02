// One transparent, click-through window per monitor, kept directly in front of the desktop and
// behind every app window. Counterpart of Overlay/OverlayView in Sources/main.swift.
//
// The scene is drawn by Skia into a premultiplied 32-bit bitmap and handed to the compositor with
// UpdateLayeredWindow, which gives true per-pixel transparency.

using SkiaSharp;
using static Macscapes.App.Native;

namespace Macscapes.App;

internal sealed class OverlayWindow : NativeWindow, IDisposable
{
    public readonly Simulation Sim;
    readonly Gfx gfx = new();
    readonly int x, y, w, h;
    readonly float scale;
    IntPtr memDC, bitmap, oldBitmap;
    SKSurface? surface;
    bool blank;

    public OverlayWindow(IHost host, Screen screen)
    {
        var b = screen.Bounds;            // device pixels (the process is per-monitor DPI aware)
        var wa = screen.WorkingArea;
        x = b.X; y = b.Y; w = Math.Max(1, b.Width); h = Math.Max(1, b.Height);
        scale = ScaleAt(b.X + b.Width / 2, b.Y + b.Height / 2);

        CreateHandle(new CreateParams
        {
            Caption = "Macscapes",
            X = x, Y = y, Width = w, Height = h,
            Style = unchecked((int)WS_POPUP),
            ExStyle = (int)(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE),
        });

        memDC = CreateCompatibleDC(IntPtr.Zero);
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = 40, biWidth = w, biHeight = -h,      // negative height = top-down rows
                biPlanes = 1, biBitCount = 32, biCompression = 0,
            },
        };
        bitmap = CreateDIBSection(memDC, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
            throw new InvalidOperationException("Could not create the overlay bitmap.");
        oldBitmap = SelectObject(memDC, bitmap);
        surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), bits, w * 4)
                  ?? throw new InvalidOperationException("Could not create the drawing surface.");

        Sim = new Simulation(host, b.X, b.Y, b.Width, b.Height, wa.Left, wa.Top, wa.Right, wa.Bottom, scale);

        Present();                                         // start fully transparent
        blank = true;
        ShowWindow(Handle, SW_SHOWNOACTIVATE);
    }

    public void Frame(float dt)
    {
        if (surface == null) return;
        Sim.Step(dt);
        // Behind a maximised or full-screen window there is nothing to show: clear once, then idle.
        if (Sim.Covered && blank) return;

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Save();
        canvas.Translate(0, h);
        canvas.Scale(scale, -scale);                       // points, y up, as the simulation expects
        gfx.Begin(canvas);
        Sim.Draw(gfx);
        canvas.Restore();
        Present();
        blank = Sim.Covered;
    }

    void Present()
    {
        var dst = new POINT(x, y);
        var size = new SIZE(w, h);
        var src = new POINT(0, 0);
        var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, memDC, ref src, 0, ref blend, ULW_ALPHA);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }   // every click goes through
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        surface?.Dispose(); surface = null;
        gfx.Dispose();
        if (memDC != IntPtr.Zero)
        {
            SelectObject(memDC, oldBitmap);
            DeleteObject(bitmap);
            DeleteDC(memDC);
            memDC = IntPtr.Zero; bitmap = IntPtr.Zero;
        }
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
