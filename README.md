# DeviceTopo

A live device-tree and USB connection topology viewer for Windows 10 and 11.

## Download — v1.3.0 (Windows x64)

- [Installer](https://github.com/umutcanozcann/DeviceTopo/releases/download/v1.3.0/DeviceTopoUSB_Kurulum_1.3.0.exe) — SHA-256: `b1204ade3221bdff25d57565bc83849417174ce88b35d887732d8a8c9d6e362c`
- [Standalone executable](https://github.com/umutcanozcann/DeviceTopo/releases/download/v1.3.0/DeviceTopo.exe) — SHA-256: `bd3ced3b05ade744341b7945c3bd5a59d80fb9d48c005461085445141a69312d`

Both are self-contained Windows x64 builds; no separate .NET runtime installation is needed. The binaries are not code-signed, so Windows SmartScreen may display a warning. See the [release page](https://github.com/umutcanozcann/DeviceTopo/releases/tag/v1.3.0).

## Features

- Browse the live device tree, connection locations, device properties, and a log of recent changes.
- View USB controllers, hubs, ports, and attached devices in a visual topology diagram.
- Inspect USB link standards and measurable data flow. USB network-adapter speed polling is off by default because it may disrupt some adapters.
- Export the USB diagram as PNG and export device data.

The interface is available in English and Turkish. Switch it with the 🌐 picker on the toolbar or the tray menu's 🌐 Language item. On first run it follows the Windows display language. Releases up to v1.2.0 are Turkish only.

## Build from source

Requires Windows x64 and the .NET 9 SDK. The app uses Windows Forms and Windows device APIs and does not run on other operating systems.

```powershell
dotnet build .\DeviceTopo.csproj -c Release
dotnet run --project .\DeviceTopo.csproj -c Release
```

To build the self-contained installer on Windows, run `Kurulum\kurulum_olustur.ps1`. It publishes the app for `win-x64`, compiles the installer with the .NET Framework compiler, and writes `dist\DeviceTopoUSB_Kurulum_1.2.0.exe`.

> The `--teshis` and `--oku` options are for diagnostics and read-load testing. `--oku` can perform heavy reads on selected disks; use caution on production machines. Diagnostic logs and local build outputs are not included in this repository.

## License

Proprietary — © HopeTech. All rights reserved. See [LICENSE](LICENSE): you may read the source and install and use the official release builds; copying, modification and redistribution require written permission.
