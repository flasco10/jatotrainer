param(
    [switch]$SkipTests,
    # Release builds pass the tag's version (e.g. 2.0.1); the in-app updater compares it with GitHub's latest tag.
    [string]$Version
)

$ErrorActionPreference = "Stop"
$v2Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $v2Root
$slnPath = Join-Path $v2Root "Jatotrainer.sln"
$testProj = Join-Path $v2Root "tests\Jatotrainer.Core.Tests\Jatotrainer.Core.Tests.csproj"
$appProj = Join-Path $v2Root "src\Jatotrainer.App\Jatotrainer.App.csproj"
$outDir = Join-Path $v2Root "dist\win-x64"

# Native libraries are included in the source package; release CI rebuilds them from pinned sources.
$nativeDir = Join-Path $repoRoot "vendor\minacalc\native\win-x64"
$missingCalcs = @("0.72.3", "0.73.0", "0.75.0") | Where-Object { -not (Test-Path (Join-Path $nativeDir "jato_msd_$_.dll")) }
if ($missingCalcs) {
    python (Join-Path $repoRoot "build_minacalc.py") --target win-x64
    if ($LASTEXITCODE -ne 0) { throw "Build the native MSD calculators with Python and a C++20 compiler before publishing." }
}

if (-not $SkipTests) {
    Write-Host "Running unit tests..."
    dotnet test $slnPath -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)" }
}

if (Test-Path $outDir) {
    Remove-Item $outDir -Recurse -Force
}
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

# ReadyToRun precompiles the code: opens ~0.6 s faster with no slow first minute, for ~12 MB more exe and ~65 MB more RAM.
Write-Host "Publishing self-contained win-x64 single-file Release..."
dotnet publish $appProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishReadyToRun=true `
    -p:DebugType=none `
    $(if ($Version) { "-p:Version=$Version" }) `
    -o $outDir

if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)" }

# Bundle ffmpeg.exe next to the app. Prefer the slim build from build_ffmpeg.sh, then one in the repo root or on PATH.
$pathFfmpeg = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue).Source
$ffmpegCandidates = @(
    (Join-Path $repoRoot "build-tools\audio\ffmpeg.exe"),
    (Join-Path $repoRoot "ffmpeg.exe"),
    $pathFfmpeg
) | Where-Object { $_ }
$bundled = $false
foreach ($ff in $ffmpegCandidates) {
    if (Test-Path $ff) {
        Copy-Item $ff (Join-Path $outDir "ffmpeg.exe") -Force
        # FFmpeg and LAME are (L)GPL: their licenses must ship next to the exe.
        $ffDir = Split-Path -Parent $ff
        if (Test-Path (Join-Path $ffDir "licenses")) {
            Copy-Item (Join-Path $ffDir "licenses") (Join-Path $outDir "licenses") -Recurse -Force
            Copy-Item (Join-Path $ffDir "FFMPEG-BUILD.txt") $outDir -Force -ErrorAction SilentlyContinue
        }
        Write-Host "Bundled ffmpeg.exe from $ff"
        $bundled = $true
        break
    }
}
if (-not $bundled) {
    Write-Warning "No ffmpeg.exe found: this build can't make rate audio until the user installs FFmpeg."
}

Write-Host "Done -> $outDir"
