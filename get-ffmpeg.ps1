<#
  Downloads the newest FFmpeg release build for Windows (GPL, static: includes x265, SVT-AV1 and libvmaf)
  from BtbN's FFmpeg-Builds and puts ffmpeg.exe and ffprobe.exe in the "tools" folder next to this script.

  BtbN rebuilds its "latest" release every day and swaps the files, so a given file can be missing for a while.
  This script therefore asks GitHub which files exist right now and tries, in order:
      the newest release line (for example 9.0), then older release lines, then the development (master) build.
  Every download is checked against BtbN's published SHA-256 checksums.

  Usage:   powershell -ExecutionPolicy Bypass -File get-ffmpeg.ps1
           (or just run update-ffmpeg.bat, or build.bat which calls this when tools\ffmpeg.exe is missing)
  Options: -Branch 9.0   try this release line first
           -Master       use the development (master) build first
#>
param(
    [string]$Branch = "",
    [switch]$Master,
    [string]$OutDir = ""     # where ffmpeg.exe and ffprobe.exe go (default: the tools folder next to this script)
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"          # the progress bar makes big downloads very slow
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$base    = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest"
$apiUrl  = "https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/tags/latest"
$headers = @{ "User-Agent" = "JellyfinEncoder" }
$root    = Split-Path -Parent $MyInvocation.MyCommand.Path
$tools   = if ($OutDir -ne "") { $OutDir } else { Join-Path $root "tools" }
$work    = Join-Path ([IO.Path]::GetTempPath()) ("ffmpeg-dl-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tools | Out-Null
New-Item -ItemType Directory -Force -Path $work  | Out-Null

# ---- which files can we try, newest first?
function Get-Candidates {
    $branches = @()
    $masterItem = $null
    try {
        $rel = Invoke-RestMethod -Uri $apiUrl -Headers $headers
        foreach ($a in $rel.assets) {
            if ($a.name -match '^ffmpeg-n(\d+(?:\.\d+)*)-latest-win64-gpl-\d+(?:\.\d+)*\.zip$') {
                $v = $Matches[1]
                if ($v -notmatch '\.') { $v = "$v.0" }
                $branches += [pscustomobject]@{ Version = [version]$v; Label = $v; Name = $a.name; Url = $a.browser_download_url }
            }
            elseif ($a.name -eq "ffmpeg-master-latest-win64-gpl.zip") {
                $masterItem = [pscustomobject]@{ Version = $null; Label = "master"; Name = $a.name; Url = $a.browser_download_url }
            }
        }
        $branches = @($branches | Sort-Object -Property Version -Descending)
        Write-Host ("GitHub lists " + $branches.Count + " release line(s) and " + $(if ($masterItem) { "the" } else { "no" }) + " master build right now.")
    }
    catch {
        Write-Host "Could not read the file list from GitHub ($($_.Exception.Message)); trying the usual names instead."
        $branches = @(
            [pscustomobject]@{ Version = [version]"9.0"; Label = "9.0"; Name = "ffmpeg-n9.0-latest-win64-gpl-9.0.zip"; Url = "$base/ffmpeg-n9.0-latest-win64-gpl-9.0.zip" },
            [pscustomobject]@{ Version = [version]"8.1"; Label = "8.1"; Name = "ffmpeg-n8.1-latest-win64-gpl-8.1.zip"; Url = "$base/ffmpeg-n8.1-latest-win64-gpl-8.1.zip" }
        )
    }
    if (-not $masterItem) {
        $masterItem = [pscustomobject]@{ Version = $null; Label = "master"; Name = "ffmpeg-master-latest-win64-gpl.zip"; Url = "$base/ffmpeg-master-latest-win64-gpl.zip" }
    }

    $ordered = @()
    if ($Master) { $ordered += $masterItem }
    if ($Branch -ne "") { $ordered += @($branches | Where-Object { $_.Label -eq $Branch }) }
    $ordered += @($branches | Where-Object { $ordered -notcontains $_ })
    if ($ordered -notcontains $masterItem) { $ordered += $masterItem }
    return $ordered
}

function Test-Checksum($path, $name, $sums) {
    if (-not $sums) { Write-Host "  (no checksum list available, skipping the integrity check)"; return $true }
    $line = $sums -split "`n" | Where-Object { $_ -like "*$name*" } | Select-Object -First 1
    if (-not $line) { Write-Host "  (no checksum is listed for this file, skipping the integrity check)"; return $true }
    $expected = ($line.Trim() -split '\s+')[0].ToLowerInvariant()
    $actual = (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expected -eq $actual) { Write-Host "  checksum OK"; return $true }
    Write-Host "  checksum does NOT match (the file may have been replaced during the download)"
    return $false
}

$failed = $false
try {
    $sums = $null
    try {
        $content = (Invoke-WebRequest -Uri "$base/checksums.sha256" -UseBasicParsing).Content
        if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
        $sums = [string]$content
    }
    catch { Write-Host "Could not download the checksum list, continuing without the integrity check." }

    $zip = $null
    $usedUrl = $null
    $usedLabel = $null
    foreach ($c in (Get-Candidates)) {
        Write-Host ""
        Write-Host ("Trying FFmpeg " + $c.Label + ": " + $c.Name + " (about 190 MB) ...")
        try {
            $out = Join-Path $work $c.Name
            Invoke-WebRequest -Uri $c.Url -OutFile $out -UseBasicParsing
            if (Test-Checksum $out $c.Name $sums) {
                $zip = $out
                $usedUrl = $c.Url
                $usedLabel = $c.Label
                break
            }
        }
        catch {
            Write-Host ("  not available: " + $_.Exception.Message)
        }
    }
    if (-not $zip) { throw "Could not download a usable ffmpeg. Check your internet connection and try again later, or copy ffmpeg.exe and ffprobe.exe into the tools folder yourself." }

    Write-Host ""
    Write-Host "Unpacking ..."
    $unpacked = Join-Path $work "unpacked"
    Expand-Archive -Path $zip -DestinationPath $unpacked -Force

    $ffmpeg  = Get-ChildItem -Path $unpacked -Recurse -Filter "ffmpeg.exe"  | Select-Object -First 1
    $ffprobe = Get-ChildItem -Path $unpacked -Recurse -Filter "ffprobe.exe" | Select-Object -First 1
    if (-not $ffmpeg -or -not $ffprobe) { throw "ffmpeg.exe or ffprobe.exe was not found inside the download." }

    Copy-Item -Path $ffmpeg.FullName  -Destination (Join-Path $tools "ffmpeg.exe")  -Force
    Copy-Item -Path $ffprobe.FullName -Destination (Join-Path $tools "ffprobe.exe") -Force
    $license = Get-ChildItem -Path $unpacked -Recurse -Filter "LICENSE.txt" | Select-Object -First 1
    if ($license) { Copy-Item -Path $license.FullName -Destination (Join-Path $tools "LICENSE-ffmpeg.txt") -Force }

    # Check that this build has everything the program needs (native programs write to stderr, so relax error handling here).
    $exe = Join-Path $tools "ffmpeg.exe"
    $ErrorActionPreference = "Continue"
    $versionLine = (& $exe -hide_banner -version 2>&1 | Select-Object -First 1 | Out-String).Trim()
    $encoders    = (& $exe -hide_banner -encoders 2>&1 | Out-String)
    $filters     = (& $exe -hide_banner -filters 2>&1 | Out-String)
    $ErrorActionPreference = "Stop"

    $missing = @()
    if ($encoders -notmatch "libx265")   { $missing += "libx265" }
    if ($encoders -notmatch "libsvtav1") { $missing += "libsvtav1" }
    if ($missing.Count -gt 0) { throw ("This ffmpeg build is missing: " + ($missing -join ", ") + ".") }
    if ($filters -notmatch "libvmaf") {
        Write-Warning "This build has no libvmaf, so quality scores will use SSIM instead of VMAF."
    }

    $lines = @(
        "FFmpeg build used by Jellyfin Encoder",
        "Version:    $versionLine",
        "Line:       $usedLabel",
        "Downloaded: " + (Get-Date -Format "yyyy-MM-dd"),
        "From:       $usedUrl",
        "Built by:   BtbN/FFmpeg-Builds (https://github.com/BtbN/FFmpeg-Builds)",
        "License:    GPL, see LICENSE-ffmpeg.txt. Source code for FFmpeg and the libraries inside it is available from",
        "            https://ffmpeg.org/download.html and from the build scripts in the repository above.",
        "",
        "You can replace ffmpeg.exe and ffprobe.exe with any other build that has libx265, libsvtav1 and (recommended) libvmaf."
    )
    Set-Content -Path (Join-Path $tools "README-ffmpeg.txt") -Value $lines -Encoding UTF8

    Write-Host ""
    Write-Host "Done. FFmpeg $usedLabel installed: $versionLine"
    Write-Host "Installed to: $tools"
}
catch {
    Write-Host ""
    Write-Host ("ERROR: " + $_.Exception.Message) -ForegroundColor Red
    $failed = $true
}
finally {
    Remove-Item -Path $work -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failed) { exit 1 }
