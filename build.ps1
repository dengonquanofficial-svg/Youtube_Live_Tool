# Build bộ cài YoutubeLiveTool-Setup.exe (1 file duy nhất chứa LiveTool, LiveEngine x86, LiveWatchdog x86, Uninstall, ffmpeg 6.1.1-essentials, hướng dẫn).
# Dùng:  powershell -ExecutionPolicy Bypass -File build.ps1 [-Out "..."] [-FfmpegExe "..."] [-RunTests]
param(
  [string]$Out = (Join-Path (Split-Path $PSScriptRoot -Parent) "YoutubeLiveTool-Setup.exe"),
  [string]$Dist = (Join-Path $PSScriptRoot "dist"),
  [string]$FfmpegExe = "",
  [switch]$RunTests
)
$ErrorActionPreference = "Stop"
$src = Join-Path $PSScriptRoot "src"
$payload = Join-Path $src "Setup\payload"
New-Item -ItemType Directory -Force $payload | Out-Null

function Build($proj) {
  Write-Host "== Build $proj"
  & dotnet build (Join-Path $src "$proj\$proj.csproj") -c Release -nologo -v q
  if ($LASTEXITCODE -ne 0) { throw "Build $proj lỗi" }
}

if (-not (Test-Path (Join-Path $src "app.ico"))) { & (Join-Path $PSScriptRoot "tools\make-icon.ps1") }

Build "LiveEngine"
Build "LiveWatchdog"
Build "LiveTool"
Build "Uninstall"

Copy-Item (Join-Path $src "LiveEngine\bin\Release\LiveEngine.exe") $payload -Force
Copy-Item (Join-Path $src "LiveWatchdog\bin\Release\LiveWatchdog.exe") $payload -Force
Copy-Item (Join-Path $src "LiveTool\bin\Release\YoutubeLiveTool.exe") $payload -Force
Copy-Item (Join-Path $src "Uninstall\bin\Release\Uninstall.exe") $payload -Force
Copy-Item (Join-Path $PSScriptRoot "docs\HUONG-DAN-VPS.txt") $payload -Force

$gzPath = Join-Path $payload "ffmpeg.exe.gz"
if (-not [string]::IsNullOrWhiteSpace($FfmpegExe)) {
  if (-not (Test-Path $FfmpegExe)) { throw "Không thấy $FfmpegExe" }
  if (-not (Test-Path $gzPath) -or ((Get-Item $FfmpegExe).LastWriteTimeUtc -gt (Get-Item $gzPath).LastWriteTimeUtc)) {
    Write-Host "== Nén ffmpeg.exe"
    $fsIn = [IO.File]::OpenRead($FfmpegExe)
    $fsOut = [IO.File]::Create($gzPath)
    $gz = New-Object IO.Compression.GZipStream($fsOut, [IO.Compression.CompressionLevel]::Optimal)
    $fsIn.CopyTo($gz); $gz.Dispose(); $fsOut.Dispose(); $fsIn.Dispose()
  }
} elseif (-not (Test-Path $gzPath)) {
  throw "Thiếu $gzPath (truyền -FfmpegExe trỏ tới ffmpeg.exe tương thích Win 7 SP1+)"
}

# Tính SHA-256 cho mọi file trong payload (gồm cả ffmpeg.exe sau giải nén) để Setup bỏ qua file không đổi.
$sha = [Security.Cryptography.SHA256]::Create()
$hashes = @{}
foreach ($name in @("LiveEngine.exe", "LiveWatchdog.exe", "YoutubeLiveTool.exe", "Uninstall.exe", "HUONG-DAN-VPS.txt")) {
  $p = Join-Path $payload $name
  $fs = [IO.File]::OpenRead($p)
  $hashes[$name] = ([BitConverter]::ToString($sha.ComputeHash($fs))).Replace("-", "")
  $fs.Dispose()
}
$gzIn = [IO.File]::OpenRead($gzPath)
$ds = New-Object IO.Compression.GZipStream($gzIn, [IO.Compression.CompressionMode]::Decompress)
$hashes["ffmpeg.exe"] = ([BitConverter]::ToString($sha.ComputeHash($ds))).Replace("-", "")
$ds.Dispose(); $gzIn.Dispose(); $sha.Dispose()

$jsonLines = @("{")
$keys = @($hashes.Keys)
for ($i = 0; $i -lt $keys.Count; $i++) {
  $k = $keys[$i]
  $comma = if ($i -lt $keys.Count - 1) { "," } else { "" }
  $jsonLines += ('  "{0}": "{1}"{2}' -f $k, $hashes[$k], $comma)
}
$jsonLines += "}"
[IO.File]::WriteAllText((Join-Path $payload "payload-hashes.json"), ($jsonLines -join "`r`n"), (New-Object Text.UTF8Encoding($false)))

Build "Setup"
$built = Join-Path $src "Setup\bin\Release\YoutubeLiveTool-Setup.exe"
try {
  Copy-Item $built $Out -Force -ErrorAction Stop
  Write-Host "== Xong: $Out ($([math]::Round((Get-Item $Out).Length / 1MB, 1)) MB)"
} catch { Write-Warning "Không ghi được $Out (đang mở?)." }

New-Item -ItemType Directory -Force $Dist | Out-Null
Copy-Item $built (Join-Path $Dist "YoutubeLiveTool-Setup.exe") -Force
Write-Host "== Bản phát hành: $Dist\YoutubeLiveTool-Setup.exe"

if ($RunTests) {
  Write-Host "== Chạy CoreTests"
  & dotnet run --project (Join-Path $PSScriptRoot "tests\CoreTests\CoreTests.csproj") -c Release
  if ($LASTEXITCODE -ne 0) { throw "CoreTests thất bại" }
}
