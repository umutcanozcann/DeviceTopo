# DeviceTopo USB kurulum paketini üretir: dist\DeviceTopoUSB_Kurulum_<sürüm>.exe
# 1) DeviceTopo'yu bağımsız (self-contained) tek dosya olarak yayımlar
# 2) .NET Framework csc.exe ile kurulum programını derler, yayımlanan exe'yi içine gömer
$ErrorActionPreference = 'Stop'
$kok = Split-Path $PSScriptRoot
$surum = '1.2.0'
Set-Location $kok

if (-not (Test-Path "$kok\DeviceTopo.ico")) { & "$PSScriptRoot\simge_olustur.ps1" }

dotnet publish "$kok\DeviceTopo.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o "$kok\publish" -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish başarısız" }

$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force "$kok\dist" | Out-Null
$cikti = "$kok\dist\DeviceTopoUSB_Kurulum_$surum.exe"
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 `
    "/win32icon:$kok\DeviceTopo.ico" "/win32manifest:$PSScriptRoot\kurulum.manifest" `
    "/resource:$kok\publish\DeviceTopo.exe,DeviceTopo.exe" `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    "/out:$cikti" "$PSScriptRoot\Kurulum.cs"
if ($LASTEXITCODE -ne 0) { throw "csc başarısız" }

$h = (Get-FileHash $cikti -Algorithm SHA256).Hash
"kurulum: $cikti"
"boyut  : {0:N1} MB" -f ((Get-Item $cikti).Length / 1MB)
"sha256 : $h"
