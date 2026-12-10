# Build Youtube Live Tool thành MỘT file YoutubeLiveTool.exe hoàn chỉnh (đã nhúng LiveEngine, LiveView, ffmpeg, ffprobe, hướng dẫn).
# Dùng:  powershell -ExecutionPolicy Bypass -File build.ps1 [-Out "D:\Live\YoutubeLiveTool.exe"] [-FfmpegDir "..."]
param(
  [string]$Out = (Join-Path (Split-Path $PSScriptRoot -Parent) "YoutubeLiveTool.exe"),
  [string]$Dist = (Join-Path $PSScriptRoot "dist"),
  [string]$FfmpegDir = (Join-Path (Split-Path $PSScriptRoot -Parent) "LIVE XUYEN-20230619T034511Z-001\LIVE NHAC 2 - Copy\Live\ffmpeg-20161023-89ec4ad-win64-static\bin")
)
$ErrorActionPreference = "Stop"
$src = Join-Path $PSScriptRoot "src"
$payload = Join-Path $src "LiveTool\payload"
New-Item -ItemType Directory -Force $payload | Out-Null

function Build($proj) {
  Write-Host "== Build $proj"
  & dotnet build (Join-Path $src "$proj\$proj.csproj") -c Release -nologo -v q
  if ($LASTEXITCODE -ne 0) { throw "Build $proj lỗi" }
}

if (-not (Test-Path (Join-Path $src "app.ico"))) { & (Join-Path $PSScriptRoot "tools\make-icon.ps1") }

Build "LiveEngine"
Build "LiveView"
Copy-Item (Join-Path $src "LiveEngine\bin\Release\LiveEngine.exe") $payload -Force
Copy-Item (Join-Path $src "LiveView\bin\Release\LiveView.exe") $payload -Force
Copy-Item (Join-Path $PSScriptRoot "docs\HUONG-DAN-VPS.txt") $payload -Force

# Nén ffmpeg/ffprobe (chỉ nén lại khi bản nguồn mới hơn).
foreach ($tool in "ffmpeg.exe", "ffprobe.exe") {
  $in = Join-Path $FfmpegDir $tool
  $gzPath = Join-Path $payload "$tool.gz"
  if (-not (Test-Path $in)) { throw "Không thấy $in (truyền -FfmpegDir)" }
  if ((Test-Path $gzPath) -and ((Get-Item $gzPath).LastWriteTimeUtc -gt (Get-Item $in).LastWriteTimeUtc)) { continue }
  Write-Host "== Nén $tool"
  $fsIn = [IO.File]::OpenRead($in)
  $fsOut = [IO.File]::Create($gzPath)
  $gz = New-Object IO.Compression.GZipStream($fsOut, [IO.Compression.CompressionLevel]::Optimal)
  $fsIn.CopyTo($gz); $gz.Dispose(); $fsOut.Dispose(); $fsIn.Dispose()
}

Build "LiveTool"
$built = Join-Path $src "LiveTool\bin\Release\YoutubeLiveTool.exe"
try {
  Copy-Item $built $Out -Force -ErrorAction Stop
  Write-Host "== Xong: $Out ($([math]::Round((Get-Item $Out).Length / 1MB, 1)) MB)"
} catch { Write-Warning "Không ghi được $Out (đang mở?). Đóng Youtube Live Tool rồi build lại." }

# Bản preview: cùng một exe, chỉ khác tên (có chữ "Preview") nên tự tạo 5 luồng mẫu, máy chủ "demo".
$previewDir = Join-Path (Split-Path $Out -Parent) "YoutubeLiveTool-Preview"
New-Item -ItemType Directory -Force $previewDir | Out-Null
$previewExe = Join-Path $previewDir "YoutubeLiveTool-Preview.exe"
try {
  Copy-Item $built $previewExe -Force -ErrorAction Stop
  Write-Host "== Xong: $previewExe"
} catch { Write-Warning "Không ghi được $previewExe (đang mở?)." }

# Bản phát hành (đưa lên GitHub Releases): dist\YoutubeLiveTool.exe + dist\YoutubeLiveTool-Preview.exe
New-Item -ItemType Directory -Force $Dist | Out-Null
Copy-Item $built (Join-Path $Dist "YoutubeLiveTool.exe") -Force
Copy-Item $built (Join-Path $Dist "YoutubeLiveTool-Preview.exe") -Force
Write-Host "== Bản phát hành: $Dist"
