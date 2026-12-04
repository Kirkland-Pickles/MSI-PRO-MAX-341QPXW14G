# Open Monitor Control

This is a Windows app to control the **MSI PRO MAX 341QPXW14G** locally over USB. It uses Windows’ built-in HID driver.

## Getting started

1. Connect the monitor’s **USB upstream** port to your PC. A video-only cable won’t expose the controls.
2. Run `MonitorControl.exe` on Windows x64. The standalone build bundles its runtimes in one file.
3. Press **F5** to refresh the monitor or **Ctrl+F** to find a setting. Closing the window keeps brightness, contrast, and volume available from the tray.

## What it controls

Everything that you can change from the monitor’s OSD, you can change from this app.

## Current limits

Tested and built specifically for the **341QPXW14G**. Other models can share its USB controller ID while using a different settings report.

- HDR curve editing starts with MSI’s defaults or the last curve sent by this app. Reading the curve currently stored on the monitor is still open.
- Preset switching and physical G Key activation need more live testing.
- Firmware inspection checks a local image against the connected scaler revision. Flashing requires the signed Realtek programmer from MSI’s `CpIspTool` folder. Live flashing and recovery remain unverified.

## Build or use the protocol

On Windows, install the .NET 10 SDK and Python 3.10 or later.

```powershell
dotnet build ui/MonitorControl.csproj -c Release
& .\ui\bin\Release\net10.0-windows\MonitorControl.exe
py -3 -m unittest discover -s tests
```

Run `.\build-release.ps1` to build the standalone executable at `dist/win-x64/MonitorControl.exe`. The first standalone launch extracts its runtimes into a per-user cache with license notices.

Sharing the protocol work so anyone can build their own monitor tool. Start with [USB transport](msi_usb.py), [report fields](protocol-fields.json), and [writes and readback](controls.py). The command-line interface uses the same settings layer as the app.

```powershell
py -3 controls.py read AudioVolume OSDTimeOut InputSource
py -3 controls.py set OSDTimeOut 15
```

I used [msi-monitor-ctrl](https://github.com/kdar/msi-monitor-ctrl) as a reference for short USB commands. [msigd](https://github.com/couriersud/msigd) and [msi-mpg341c](https://github.com/joshrzemien/msi-mpg341c) cover other MSI monitors.

## License - [Zero-Clause BSD](LICENSE).

Open Monitor Control is an independent project with no affiliation with MSI.

The monitor previews use an MSI product photo. The Zero-Clause BSD license covers the project code.
