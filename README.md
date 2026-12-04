<div align="center">

<img src="artifacts/icons/png/tritonscope-256.png" alt="TritonScope icon" width="128">

# TritonScope

**Control a Rigol DS1102E oscilloscope from your PC, and watch its traces live.**

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platforms: Windows and Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-informational)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)

</div>

TritonScope is a desktop app for Windows and Linux that drives the Rigol
DS1102E oscilloscope over USB or RS232. Every function of the scope is
available from the app, so the scope stays fully usable even when its own
front panel isn't. Traces stream live onto a copy of the scope's screen, and
captures can be saved for later.

> **Status:** early development. There is nothing to build or run yet; this
> page describes what TritonScope will do.

## Features

- **Full control.** Channels, timebase, trigger, acquisition, measurements,
  math and display settings, read from the scope when the app connects.
- **Virtual front panel.** On-screen buttons and knobs that act exactly like
  the scope's own, for anything the other panels don't cover.
- **Live view.** Both channels drawn on the scope's 12 × 8 division grid, a
  few times a second, with cursors and measurements worked out from the
  samples.
- **Captures.** Single shots, and the full sample memory after Stop, saved as
  CSV, JSON and PNG.
- **USB or RS232.** USB is fast and the one to use; RS232 works as a fallback.

## Supported scopes

TritonScope is built for the **Rigol DS1102E**. The other DS1000E and DS1000D
models (DS1052E, DS1102D, DS1052D) use the same commands and should work too,
but haven't been tested.

## Connecting the scope

| Connection | Windows | Linux |
|---|---|---|
| USB | [NI-VISA](https://www.ni.com/en/support/downloads/drivers/download.ni-visa.html) (a current version; the one bundled with Rigol's UltraScope doesn't install cleanly) | The kernel's `usbtmc` driver, plus a udev rule that gives your user access to `/dev/usbtmc*` |
| RS232 | A serial port or USB serial adapter | A serial port or USB serial adapter |

RS232 is much slower than USB: at the scope's default 9600 baud a two-channel
refresh takes over a second. The baud rate is set in the scope's Utility menu,
so it can't be changed while the front panel is out of action.

## Built with

- [.NET 10](https://dotnet.microsoft.com/) and
  [Avalonia UI](https://avaloniaui.net/) for one app on Windows and Linux
- [CommunityToolkit.Mvvm](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/)
  for the view models
- [SkiaSharp](https://github.com/mono/SkiaSharp) for the live scope screen

## Repository layout

| Path | What's there |
|---|---|
| `artifacts/icons` | The app icon: SVG sources, PNGs from 16 to 1024 px, and the Windows `.ico`. Run `build-icons.ps1` there to rebuild them after editing an SVG. |

## License

[MIT](LICENSE)
