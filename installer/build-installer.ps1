# Publishes the portable app and compiles the per-user installer (publish\installer\NeedleSetup.exe).
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$appOut = Join-Path $root 'publish\installer-app'
$project = Join-Path $root 'src\Needle\Needle.csproj'
$props = [xml](Get-Content (Join-Path $root 'Directory.Build.props'))
$version = $props.Project.PropertyGroup.Version

$portable = Join-Path $root 'publish\win-x64\Needle.exe'
$portableFresh = $false
if (Test-Path $portable) {
    $exeTime = (Get-Item $portable).LastWriteTime
    $srcFiles = Get-ChildItem (Join-Path $root 'src\Needle') -Recurse -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.Extension -in '.cs', '.xaml', '.csproj', '.resx', '.ico' }
    $buildFiles = @(
        (Join-Path $root 'Directory.Build.props'),
        (Join-Path $root 'global.json')
    ) | Where-Object { Test-Path $_ } | ForEach-Object { Get-Item $_ }
    $newestSource = @($srcFiles) + @($buildFiles) |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $portableFresh = ($null -eq $newestSource) -or ($exeTime -ge $newestSource.LastWriteTime)
}
if ($portableFresh) {
    New-Item -ItemType Directory -Force -Path $appOut | Out-Null
    Copy-Item $portable (Join-Path $appOut 'Needle.exe') -Force
}
else {
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $appOut
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
}

# Bundle yt-dlp next to the app so downloads work without a separate install.
# This script never downloads anything: it copies an existing yt-dlp.exe from
# tools\ (or the portable output, where CI places it on the runner). Nothing
# else is needed at runtime — no FFmpeg or Deno, because downloads pick a
# ready-made audio file instead of merging or converting.
$ytDlp = Join-Path $root 'tools\yt-dlp.exe'
$portableYtDlp = Join-Path $root 'publish\win-x64\yt-dlp.exe'
if (-not (Test-Path $ytDlp) -and (Test-Path $portableYtDlp)) {
    New-Item -ItemType Directory -Force -Path (Split-Path $ytDlp -Parent) | Out-Null
    Copy-Item $portableYtDlp $ytDlp -Force
}
if (-not (Test-Path $ytDlp)) {
    throw 'yt-dlp.exe not found in tools\. Place the single-file yt-dlp.exe (about 24 MB, from github.com/yt-dlp/yt-dlp) there. Builds never download tools on this machine; CI fetches it on the runner.'
}
Copy-Item $ytDlp (Join-Path $appOut 'yt-dlp.exe') -Force

$candidates = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
)
$iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found. Install it from https://jrsoftware.org/isdl.php first.' }

& $iscc "/DMyAppVersion=$version" (Join-Path $PSScriptRoot 'Needle.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

Write-Output "Installer: $(Join-Path $root 'publish\installer\NeedleSetup.exe')"
