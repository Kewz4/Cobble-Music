<#
Pins a later Prism Launcher for every updater 1.2.29 and later, without a new updater: writes updater/channel/prism.json and
signs it with the release key. Try the version first (docs/UPDATER.md, "Prism Launcher's own update").

  .\tools\New-PrismPin.ps1 -Version 12.1.0

Fetches both official x64 portable zips itself, compares their size and SHA-256 with what GitHub's API names, checks that each
holds only program files the updater knows, and lets the updater verify the signed result. Changes only the two channel files;
nothing is committed or pushed. The signing key is read by the updater program only and never printed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9]{1,4}(\.[0-9]{1,4}){1,2}$')][string]$Version,
    [string]$MinimumUpdaterVersion = '1.2.29',
    [string]$PrivateKeyPath = (Join-Path $env:USERPROFILE '.cobble-music\keys\cobble-music-release-private.key'),
    [string]$UpdaterExe,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $UpdaterExe) { $UpdaterExe = Join-Path $root 'updater\dist\win-x64\CobbleMusicUpdater.exe' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'updater\channel' }
if (-not (Test-Path -LiteralPath $UpdaterExe -PathType Leaf)) { throw "The updater program (1.2.29 or later) is missing: $UpdaterExe" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$knownFolders = 'iconengines', 'imageformats', 'jars', 'platforms', 'styles', 'tls'
$knownFiles = 'prismlauncher.exe', 'prismlauncher_filelink.exe', 'prismlauncher_updater.exe', 'qt.conf', 'qtlogging.ini', 'manifest.txt', 'portable.txt'
$release = Invoke-RestMethod -Uri "https://api.github.com/repos/PrismLauncher/PrismLauncher/releases/tags/$Version"
if ($release.draft -or $release.prerelease) { throw "Prism $Version is not a finished release." }
$work = Join-Path ([IO.Path]::GetTempPath()) ('prism-pin-' + [Guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path $work | Out-Null
try {
    $files = @{}
    foreach ($build in @{ Key = 'minGw'; Name = "PrismLauncher-Windows-MinGW-w64-Portable-$Version.zip" }, @{ Key = 'msvc'; Name = "PrismLauncher-Windows-MSVC-Portable-$Version.zip" }) {
        $asset = @($release.assets | Where-Object name -CEQ $build.Name)
        if ($asset.Count -ne 1) { throw "Prism $Version has no file $($build.Name); the names have changed, so the updater needs a look first." }
        $path = Join-Path $work $build.Name
        Invoke-WebRequest -Uri "https://github.com/PrismLauncher/PrismLauncher/releases/download/$Version/$($build.Name)" -OutFile $path
        $size = (Get-Item -LiteralPath $path).Length; $sha = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($size -ne $asset[0].size -or $asset[0].digest -cne "sha256:$sha") { throw "$($build.Name) is not what GitHub names: $size $sha, GitHub $($asset[0].size) $($asset[0].digest)" }
        $zip = [IO.Compression.ZipFile]::OpenRead($path)
        try {
            $strange = @($zip.Entries.FullName | ForEach-Object { $_.Replace('\', '/') } | Where-Object { -not $_.EndsWith('/') } | Where-Object {
                $parts = $_.Split('/'); if ($parts.Count -eq 1) { $parts[0] -notin $knownFiles -and $parts[0] -notlike '*.dll' } else { $parts[0] -notin $knownFolders } })
        } finally { $zip.Dispose() }
        if ($strange.Count) { throw "$($build.Name) holds something this updater does not know as part of the program: $($strange -join ', ')" }
        $files[$build.Key] = [ordered]@{ name = $build.Name; size = $size; sha256 = $sha }
        Write-Host "ok  $($build.Name)  $size  $sha"
    }
    $json = [ordered]@{ schemaVersion = 1; version = $Version; minimumUpdaterVersion = $MinimumUpdaterVersion; minGw = $files.minGw; msvc = $files.msvc } | ConvertTo-Json -Compress
    $newJson = Join-Path $work 'prism.json'; $newSignature = Join-Path $work 'prism.sig'
    [IO.File]::WriteAllText($newJson, $json + "`n", [Text.UTF8Encoding]::new($false))
    foreach ($arguments in @('--sign-manifest', $newJson, '--private-key-file', $PrivateKeyPath, '--signature-output', $newSignature), @('--verify-prism-list', $newJson, '--signature-file', $newSignature)) {
        $process = Start-Process -FilePath $UpdaterExe -ArgumentList ($arguments | ForEach-Object { '"' + $_ + '"' }) -PassThru -Wait -NoNewWindow
        if ($process.ExitCode -ne 0) { throw "The updater refused $($arguments[0])." }
    }
    Copy-Item -LiteralPath $newJson, $newSignature -Destination $OutputDirectory -Force
    Write-Host "Prism $Version is pinned in $OutputDirectory (prism.json, prism.sig). Commit both to main; the next start of every updater $MinimumUpdaterVersion or later takes it."
} finally { Remove-Item -LiteralPath $work -Recurse -Force }
