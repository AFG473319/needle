# Publishes the portable app and compiles the per-user installer (publish\installer\NeedleSetup.exe).
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$appOut = Join-Path $root 'publish\installer-app'
$project = Join-Path $root 'src\Needle\Needle.csproj'

dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $appOut
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$candidates = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
)
$iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found. Install it from https://jrsoftware.org/isdl.php first.' }

& $iscc (Join-Path $PSScriptRoot 'Needle.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

Write-Output "Installer: $(Join-Path $root 'publish\installer\NeedleSetup.exe')"
