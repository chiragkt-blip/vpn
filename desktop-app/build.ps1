# Builds the WG-Easy desktop app: the wg-easy web UI plus a one-click launcher.
#
#   powershell -ExecutionPolicy Bypass -File desktop-app\build.ps1
#
# -LauncherOnly rebuilds just WG-Easy.exe; -SkipInstall reuses node_modules.
# Your data in runtime\etc\wireguard and the window profile are kept.
param(
    [switch]$LauncherOnly,
    [switch]$SkipInstall
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$here = $PSScriptRoot
$repo = Split-Path -Parent $here
$src = Join-Path $repo 'src'
$runtime = Join-Path $here 'runtime'
$launcher = Join-Path $here 'launcher'
$exe = Join-Path $repo 'WG-Easy.exe'

function Invoke-Native([string]$file, [string[]]$arguments) {
    & $file @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$file $($arguments -join ' ') failed with exit code $LASTEXITCODE"
    }
}

function New-SquareImage([System.Drawing.Image]$source, [int]$size) {
    # Resize first; texture brushes sample large images poorly.
    $resized = New-Object System.Drawing.Bitmap $size, $size
    $scaler = [System.Drawing.Graphics]::FromImage($resized)
    $scaler.InterpolationMode = 'HighQualityBicubic'
    $scaler.PixelOffsetMode = 'HighQuality'
    $scaler.CompositingQuality = 'HighQuality'
    $scaler.DrawImage($source, 0, 0, $size, $size)
    $scaler.Dispose()

    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.InterpolationMode = 'HighQualityBicubic'
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.PixelOffsetMode = 'HighQuality'
    $graphics.CompositingQuality = 'HighQuality'
    $graphics.Clear([System.Drawing.Color]::Transparent)
    # Rounded corners, like other modern Windows app icons.
    $radius = [Math]::Max(2, [int]($size * 0.2))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $radius * 2, $radius * 2, 180, 90)
    $path.AddArc($size - $radius * 2 - 1, 0, $radius * 2, $radius * 2, 270, 90)
    $path.AddArc($size - $radius * 2 - 1, $size - $radius * 2 - 1, $radius * 2, $radius * 2, 0, 90)
    $path.AddArc(0, $size - $radius * 2 - 1, $radius * 2, $radius * 2, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.TextureBrush $resized
    $graphics.FillPath($brush, $path)
    $brush.Dispose(); $path.Dispose(); $graphics.Dispose(); $resized.Dispose()
    return $bitmap
}

function Get-PngBytes([System.Drawing.Bitmap]$bitmap) {
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    return ,$stream.ToArray()
}

# Classic 32-bit DIB icon entry, which every Windows API can read.
function Get-DibBytes([System.Drawing.Bitmap]$bitmap) {
    $size = $bitmap.Width
    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter $stream
    $writer.Write([uint32]40); $writer.Write([int32]$size); $writer.Write([int32]($size * 2))
    $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]0)
    $writer.Write([uint32]0); $writer.Write([int32]0); $writer.Write([int32]0)
    $writer.Write([uint32]0); $writer.Write([uint32]0)
    $rect = New-Object System.Drawing.Rectangle 0, 0, $size, $size
    $data = $bitmap.LockBits($rect, 'ReadOnly', [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $pixels = New-Object byte[] ($data.Stride * $size)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
    $bitmap.UnlockBits($data)
    for ($y = $size - 1; $y -ge 0; $y--) { $writer.Write($pixels, $y * $data.Stride, $size * 4) }
    $maskStride = [int][Math]::Ceiling($size / 32.0) * 4
    $writer.Write((New-Object byte[] ($maskStride * $size)))
    $writer.Flush()
    return ,$stream.ToArray()
}

function New-AppIcons {
    $source = [System.Drawing.Image]::FromFile((Join-Path $src 'public\apple-touch-icon.png'))
    try {
        $entries = @()
        foreach ($size in 256, 64, 48, 40, 32, 24, 20, 16) {
            $bitmap = New-SquareImage $source $size
            $bytes = if ($size -ge 256) { Get-PngBytes $bitmap } else { Get-DibBytes $bitmap }
            $entries += , @($size, $bytes)
            $bitmap.Dispose()
        }
        $file = [System.IO.File]::Create((Join-Path $launcher 'app.ico'))
        $writer = New-Object System.IO.BinaryWriter $file
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$entries.Count)
        $offset = 6 + 16 * $entries.Count
        foreach ($entry in $entries) {
            $dimension = if ($entry[0] -ge 256) { 0 } else { $entry[0] }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$entry[1].Length); $writer.Write([uint32]$offset)
            $offset += $entry[1].Length
        }
        foreach ($entry in $entries) { $writer.Write([byte[]]$entry[1]) }
        $writer.Close()

        $logo = New-SquareImage $source 144
        $logo.Save((Join-Path $launcher 'logo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
        $logo.Dispose()
    }
    finally {
        $source.Dispose()
    }
}

function Build-Launcher {
    Write-Host '==> Building WG-Easy.exe' -ForegroundColor Cyan
    New-AppIcons
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $csc = Join-Path $framework 'csc.exe'
    if (-not (Test-Path $csc)) { throw '.NET Framework 4 compiler (csc.exe) was not found.' }
    Invoke-Native $csc @(
        '/nologo', '/target:winexe', '/optimize+', '/codepage:65001',
        "/out:$exe",
        "/win32icon:$(Join-Path $launcher 'app.ico')",
        "/resource:$(Join-Path $launcher 'app.ico'),app.ico",
        "/resource:$(Join-Path $launcher 'logo.png'),logo.png",
        '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Management.dll',
        (Join-Path $launcher 'Launcher.cs')
    )
}

function Build-Server {
    $node = Get-Command node -ErrorAction SilentlyContinue
    if (-not $node) { throw 'Node.js is required. Install it from https://nodejs.org and run this again.' }
    $pnpm = 'pnpm@' + ((Get-Content (Join-Path $src 'package.json') -Raw | ConvertFrom-Json).packageManager -replace '^pnpm@', '')

    Push-Location $src
    try {
        if (-not $SkipInstall) {
            Write-Host "==> Installing dependencies with $pnpm" -ForegroundColor Cyan
            Invoke-Native 'npx' @('-y', $pnpm, 'install', '--frozen-lockfile')
        }
        Write-Host '==> Building the web UI' -ForegroundColor Cyan
        Invoke-Native 'npx' @('-y', $pnpm, 'exec', 'nuxt', 'build')
    }
    finally {
        Pop-Location
    }

    Write-Host '==> Assembling desktop-app\runtime' -ForegroundColor Cyan
    New-Item -ItemType Directory -Force $runtime | Out-Null
    foreach ($old in 'server', 'public', 'nitro.json') {
        $target = Join-Path $runtime $old
        if (Test-Path $target) { Remove-Item -Recurse -Force $target }
    }
    Copy-Item -Recurse -Force (Join-Path $src '.output\*') $runtime

    # Same layout as the Docker image: migrations next to the server.
    $database = Join-Path $runtime 'server\database'
    New-Item -ItemType Directory -Force $database | Out-Null
    Copy-Item -Recurse -Force (Join-Path $src 'server\database\migrations') $database

    # The build does not trace libsql's Windows binary (nitrojs/nitro#3328).
    $libsql = (Get-Content (Join-Path $runtime 'server\node_modules\libsql\package.json') -Raw | ConvertFrom-Json).version
    $binding = Join-Path $src "node_modules\.pnpm\@libsql+win32-x64-msvc@$libsql\node_modules\@libsql\win32-x64-msvc"
    if (-not (Test-Path $binding)) { throw "libsql Windows binary $libsql was not installed." }
    $scope = Join-Path $runtime 'server\node_modules\@libsql'
    New-Item -ItemType Directory -Force $scope | Out-Null
    Copy-Item -Recurse -Force $binding $scope

    New-Item -ItemType Directory -Force (Join-Path $runtime 'etc\wireguard') | Out-Null
}

if (-not $LauncherOnly) { Build-Server }
Build-Launcher
Write-Host "==> Done. Double-click $exe to start." -ForegroundColor Green
