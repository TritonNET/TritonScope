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

> **Status:** early development. On Windows the app connects to the scope over
> USB and shows it live: channels, timebase, trigger, run and stop, and
> measurements. Math and reference traces, the other menus, RS232, Linux and
> Android are still to come. With no scope connected it shows made-up data
> (DEMO).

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

Use the USB port on the back of the scope. The scope's USB device setting
(Utility > IO Setup > USB Device) must be **Computer**, not PictBridge.

| Connection | Windows | Linux |
|---|---|---|
| USB | WinUSB, installed for the scope with Zadig. Or NI-VISA, if it's already installed. | The kernel's `usbtmc` driver, plus a udev rule |
| RS232 | A serial port or USB serial adapter | A serial port or USB serial adapter |

### USB on Windows

Windows has no driver for the scope's USB protocol. Pick one of these:

- **WinUSB, with Zadig** (small, nothing else to install). Download Zadig from
  [zadig.akeo.ie](https://zadig.akeo.ie/) and plug the scope in. In Zadig,
  choose Options > List All Devices, pick the scope (VID 1AB1, PID 0588),
  choose **WinUSB**, and click Install Driver (or Replace Driver).
- **NI-VISA.** If NI-VISA is installed, TritonScope uses it, and nothing else
  is needed. Use a current version: the one bundled with Rigol's UltraScope
  doesn't install cleanly on Windows 11.

Installing WinUSB takes the scope away from NI-VISA, UltraScope and VISA
scripts. To give it back, open Device Manager, find the scope, and roll back
its driver.

### USB on Linux

The kernel's `usbtmc` driver shows the scope as `/dev/usbtmc0`. To let your
user open it, add this rule as `/etc/udev/rules.d/70-rigol-ds1000e.rules`:

```
SUBSYSTEM=="usbmisc", KERNEL=="usbtmc*", ATTRS{idVendor}=="1ab1", ATTRS{idProduct}=="0588", MODE="0660", TAG+="uaccess"
```

Then run `sudo udevadm control --reload-rules` and plug the scope in again.

### Connecting from the app

Click the amber **DEMO** badge beside the TritonScope name. The app finds the
scope on USB and connects, and the badge turns green and reads **LIVE**. If it
can't connect, a short note under the badge says why. Click the badge again to
disconnect. Closing the app disconnects too, and gives the scope its own keys
back.

### Checking the connection

`tscope` is a small command-line tool that checks the USB link:

```
dotnet run --project src/TritonScope.Cli -- list     # the scopes found, and how each is reached
dotnet run --project src/TritonScope.Cli -- idn      # ask the scope who it is
dotnet run --project src/TritonScope.Cli -- wave     # read one CH1 waveform and draw it as text
dotnet run --project src/TritonScope.Cli -- speed    # find how fast the scope can be asked
```

While it's connected, the scope shows "Rmt" and ignores its own keys. Its
FORCE key gives the panel back.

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
| `src/TritonScope.GUI` | The app's screens, shared by the desktop and Android apps. |
| `src/TritonScope.GUI.Desktop`, `src/TritonScope.GUI.Android` | The desktop (Windows, Linux) and Android apps. |
| `src/TritonScope.Core` | The link to the scope: USB (WinUSB, VISA, Linux `usbtmc`), the USBTMC protocol, the scope's commands, and the live loop that keeps the app in step with the scope. |
| `src/TritonScope.Core.Tests` | Tests for the link and the live loop, against a simulated USB device. |
| `src/TritonScope.GUI.Tests` | Tests for how the app's controls map to scope commands and back, and for drawing the scope's traces. |
| `src/TritonScope.Cli` | `tscope`, the command-line connection checker. |

## License

[MIT](LICENSE)
