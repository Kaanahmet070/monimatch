# Builds the Windows installer: publishes the app with the .NET runtime inside, then packs it with Inno Setup 6.
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is not installed (jrsoftware.org).' }
$version = ([xml](Get-Content "$root\Directory.Build.props" -Raw)).Project.PropertyGroup.Version | Where-Object { $_ }
$app = "$root\artifacts\app"
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish "$root\src\SoftCal.App\SoftCal.App.csproj" -c Release -r win-x64 --self-contained true -o $app -nologo
if ($LASTEXITCODE) { throw 'The app did not build.' }
& $iscc /Qp "/DAppVersion=$version" "$PSScriptRoot\monimatch.iss"
if ($LASTEXITCODE) { throw 'The installer did not build.' }
Get-Item "$root\artifacts\installer\Monimatch-Kurulum-$version.exe"
