# DeviceTopo

A live device-tree and USB connection topology viewer for Windows 10 and 11.

## Download — v1.2.0 (Windows x64)

- [Installer](https://github.com/umutcanozcann/DeviceTopo/releases/download/v1.2.0/DeviceTopoUSB_Kurulum_1.2.0.exe) — SHA-256: `4afbd444d72888d888ecf579e02e1c49ccccba05c34bf92d0f048bb70b47ac03`
- [Standalone executable](https://github.com/umutcanozcann/DeviceTopo/releases/download/v1.2.0/DeviceTopo.exe) — SHA-256: `99605885231f9e75951bd7bc2f88836ce027836568ae7b066116794c5a76330a`

Both are self-contained Windows x64 builds; no separate .NET runtime installation is needed. The binaries are not code-signed, so Windows SmartScreen may display a warning. See the [release page](https://github.com/umutcanozcann/DeviceTopo/releases/tag/v1.2.0).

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

Version: 1.2.0. No license has been specified. Publicly readable source code does not by itself grant permission to reuse or redistribute it.
