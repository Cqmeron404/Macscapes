# Macscapes for Windows

A C# port of the Mac app in `../Sources`. Same weather, same physics: particles land on window
tops, slide off when a window moves, and are drawn at desktop level so they never cover a window.

**Status: written but not yet compiled or run.** See "What still needs a real Windows PC" below.

## Layout

| Folder | What it is |
| --- | --- |
| `Macscapes.Core` | The simulation and all drawing, ported file for file from the Swift sources. Platform neutral (draws with SkiaSharp). |
| `Macscapes.App` | The Windows shell: one click-through overlay window per monitor, window and desktop-icon tracking, the tray menu, settings. |
| `Macscapes.Preview` | A console tool that runs each effect on a pretend desktop and writes PNGs. Runs on Windows or macOS. |

## Build

Needs the .NET 10 SDK. On Windows or macOS:

```
dotnet publish Macscapes.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

That produces `dist/Macscapes.exe`, which is meant to run on 64-bit Windows 10 and Windows 11 with
nothing else installed. Use `-r win-arm64` for Arm PCs.

No SDK to hand? The `Build Macscapes for Windows` GitHub Actions workflow builds the same .exe on a
Windows runner and attaches it, along with the preview images, to the workflow run.

To render the preview images:

```
dotnet run --project Macscapes.Preview -c Release -- preview-out
```

## How the Mac pieces map to Windows

| Mac | Windows |
| --- | --- |
| Menu bar item | Notification-area (tray) icon. Left or right click opens the menu. |
| Option key (snowballs, hanging lights) | Alt key |
| Dock (snow settles on it) | Taskbar |
| Window list via CGWindowList | `EnumWindows` plus the DWM frame bounds |
| Desktop icons via Finder accessibility (needs permission) | Desktop icons via UI Automation (no permission needed) |
| Desktop-level NSWindow | Layered, click-through window kept directly in front of the desktop |
| CoreGraphics | SkiaSharp, through a small CoreGraphics-shaped wrapper (`Gfx.cs`) |
| UserDefaults | `%APPDATA%\Macscapes\settings.json` |
| Open at Login | "Start with Windows" (a per-user Run registry entry) |
| Low Power Mode | Battery Saver |

Two things differ on purpose:

- The weather is drawn in front of desktop icons rather than behind them. With "Solid Desktop
  Icons" on (the default) particles land on icons instead of passing over them.
- Notification Center widgets have no Windows counterpart, so that code was not ported.

## What still needs a real Windows PC

None of this could be exercised where the port was written:

- Compiling at all. Expect a few small compile fixes on the first build.
- The overlay's place in the window stack (`DesktopLevel` in `DesktopIcons.cs`), including what
  happens on Win+D (Show Desktop).
- Which windows count as solid (`WinHost.cs`). The filter is deliberately conservative.
- Desktop icon positions from UI Automation.
- Frame rate on large or high-DPI monitors. Drawing is on the CPU at full device resolution.
- Mixed-DPI multi-monitor setups.
