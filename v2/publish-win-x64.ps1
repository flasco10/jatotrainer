param(
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$v2Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $v2Root
$slnPath = Join-Path $v2Root "Jatotrainer.sln"
$testProj = Join-Path $v2Root "tests\Jatotrainer.Core.Tests\Jatotrainer.Core.Tests.csproj"
$appProj = Join-Path $v2Root "src\Jatotrainer.App\Jatotrainer.App.csproj"
$outDir = Join-Path $v2Root "dist\win-x64"

if (-not $SkipTests) {
    Write-Host "Running unit tests..."
    dotnet test $testProj -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)" }
}

if (Test-Path $outDir) {
    Remove-Item $outDir -Recurse -Force
}
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

Write-Host "Publishing self-contained win-x64 single-file Release..."
dotnet publish $appProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $outDir

if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)" }

# Bundle ffmpeg.exe alongside if available locally for portable distribution
$ffmpegCandidates = @(
    (Join-Path $repoRoot "ffmpeg.exe"),
    (Join-Path $repoRoot "build-tools\ffmpeg.exe")
)
foreach ($ff in $ffmpegCandidates) {
    if (Test-Path $ff) {
        Copy-Item $ff (Join-Path $outDir "ffmpeg.exe") -Force
        Write-Host "Bundled ffmpeg.exe from $ff"
        break
    }
}

Write-Host "Done -> $outDir"
