$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Updater 1.2.24, true Vulkan: the publisher reads the two lists (-RendererSetsPath), checks every file taken out against the
# release and every jar put in against its own bytes, and refuses on any difference. The jars travel in the payload under a
# root of their own, and the release asks for no newer updater.

$Root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $Root 'tools\CobbleMusicRelease.Core.psm1') -Force
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Assert-True([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Assert-Refused([scriptblock]$Action, [string]$Pattern, [string]$Message) {
    $refusal = $null
    try { & $Action | Out-Null } catch { $refusal = $_.Exception.Message }
    if ($null -eq $refusal) { throw "Accepted $Message." }
    if ($refusal -notlike $Pattern) { throw "Refused $Message for another reason: $refusal" }
}
function New-ModJar([string]$Path, [string]$Id, [string]$Version) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    $archive = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $stream = $archive.CreateEntry('fabric.mod.json').Open()
        $bytes = [Text.Encoding]::UTF8.GetBytes("{`"schemaVersion`":1,`"id`":`"$Id`",`"version`":`"$Version`",`"description`":`"one`nline`"}")
        $stream.Write($bytes, 0, $bytes.Length)
        $stream.Dispose()
    }
    finally { $archive.Dispose() }
}
function Get-Entry([string]$Full, [string]$Name) {
    return [ordered]@{ file = $Name; size = (Get-Item -LiteralPath $Full).Length; sha256 = (Get-FileHash -LiteralPath $Full -Algorithm SHA256).Hash.ToLowerInvariant() }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('cobble-renderer-sets-' + [guid]::NewGuid().ToString('N'))
try {
    # The release tree, and the lists where their maker keeps them: some folders deeper, sources named from the top.
    $mods = Join-Path $work 'tree\mods'
    New-ModJar (Join-Path $mods 'sodium-0.8.13.jar') 'sodium' '0.8.13'
    New-ModJar (Join-Path $mods 'voxy-0.2.19-gl.jar') 'voxy' '0.2.19'
    New-ModJar (Join-Path $mods 'Cobblemon-1.8.2.jar') 'cobblemon' '1.8.2'
    $own = Join-Path $work 'hub\made\true-vulkan\own'
    New-ModJar (Join-Path $own 'vulkanmod.jar') 'vulkanmod' '0.3.5'
    New-ModJar (Join-Path $own 'voxy-vk.jar') 'voxy' '0.2.19-vk'
    $fileSet = ConvertTo-CobbleFileRecordSet -Context 'fixture files' -Entries @(Get-ChildItem -LiteralPath $mods -Filter '*.jar' | ForEach-Object {
        $entry = Get-Entry $_.FullName "mods/$($_.Name)"
        [pscustomobject]@{ path = $entry.file; size = $entry.size; sha256 = $entry.sha256 }
    })
    $listPath = Join-Path $work 'hub\made\true-vulkan\TRUE-VULKAN-LISTS.json'
    function Write-Lists([scriptblock]$Edit) {
        $lists = [ordered]@{
            what = 'true Vulkan as a choice'; packMods = 3
            remove = @((Get-Entry (Join-Path $mods 'sodium-0.8.13.jar') 'mods/sodium-0.8.13.jar'), (Get-Entry (Join-Path $mods 'voxy-0.2.19-gl.jar') 'mods/voxy-0.2.19-gl.jar'))
            add = @((Get-Entry (Join-Path $own 'vulkanmod.jar') 'mods/vulkanmod-reforged.jar'), (Get-Entry (Join-Path $own 'voxy-vk.jar') 'mods/voxy-vk-current.jar'))
            settings = [ordered]@{ swapped = @() }
        }
        $lists.add[0].source = 'made/true-vulkan/own/vulkanmod.jar'
        $lists.add[1].source = 'made/true-vulkan/own/voxy-vk.jar'
        foreach ($entry in @($lists.remove) + @($lists.add)) { $entry.id = 'x'; $entry.version = '1' }
        if ($Edit) { & $Edit $lists }
        [IO.File]::WriteAllText($listPath, ($lists | ConvertTo-Json -Depth 8))
    }
    function Read-Lists { return Read-CobbleRendererSetList -Path $listPath -FileSet $fileSet -ModsDirectory $mods }

    Write-Lists $null
    $read = Read-Lists
    $json = $read.Section | ConvertTo-Json -Depth 12 -Compress
    $sodium = $fileSet.ByKey['MODS/SODIUM-0.8.13.JAR']
    Assert-True ($json.StartsWith("{`"true_vulkan`":{`"remove`":[{`"path`":`"mods/sodium-0.8.13.jar`",`"size`":$($sodium.size),`"sha256`":`"$($sodium.sha256)`"},", [StringComparison]::Ordinal)) "The signed section has another form: $json"
    Assert-True (@($read.Files).Count -eq 2) 'Not every jar goes into the payload.'
    Assert-True ($read.Files[1].path -ceq 'z-renderer-sets/true_vulkan/mods/vulkanmod-reforged.jar' -or $read.Files[0].path -ceq 'z-renderer-sets/true_vulkan/mods/vulkanmod-reforged.jar') 'The jars do not lie under their own root.'
    $updaterSource = [IO.File]::ReadAllText((Join-Path $Root 'updater\CobbleMusicUpdater\RendererSets.cs'))
    Assert-True ($updaterSource.Contains('PayloadRoot = "z-renderer-sets/" + RendererNames.TrueVulkan + "/"') -and $updaterSource.Contains('TrueVulkan = "true_vulkan"')) 'Updater and publisher disagree about the place in the payload.'

    # An absolute source, and sources named from a given folder.
    Write-Lists { param($l) $l.add[0].source = Join-Path $own 'vulkanmod.jar' }
    Assert-True (@((Read-Lists).Files).Count -eq 2) 'An absolute source was refused.'
    Write-Lists { param($l) $l.add[0].source = 'vulkanmod.jar'; $l.add[1].source = 'voxy-vk.jar' }
    Assert-True (@((Read-CobbleRendererSetList -Path $listPath -FileSet $fileSet -SourceRoot $own).Files).Count -eq 2) '-RendererSetsSourceRoot was ignored.'
    Assert-Refused { Read-Lists } 'The jar for * was not found*' 'a source nobody can find'
    Write-Lists { param($l) $l.remove = @() }
    Assert-Refused { Read-Lists } 'With true Vulkan laid, two jars would carry the mod id voxy*' 'two jars with one mod id after the swap'
    Write-Lists { param($l) $l.remove = @(); $l.add = @($l.add[0]) }
    Assert-True (@((Read-Lists).Section['true_vulkan']['remove']).Count -eq 0) 'A set that only adds was refused.'

    foreach ($case in @(
        @{ Why = 'another size to take out'; Like = '*but this release has*'; Edit = { param($l) $l.remove[0].size++ } },
        @{ Why = 'another hash to take out'; Like = '*but this release has*'; Edit = { param($l) $l.remove[0].sha256 = 'a' * 64 } },
        @{ Why = 'a file the release does not have'; Like = '*does not have*'; Edit = { param($l) $l.remove[0].file = 'mods/sodium-0.8.12.jar' } },
        @{ Why = 'a name in other letters'; Like = '*names it*'; Edit = { param($l) $l.remove[0].file = 'mods/Sodium-0.8.13.jar' } },
        @{ Why = 'a file taken out twice'; Like = '*duplicate*'; Edit = { param($l) $l.remove = @($l.remove) + @($l.remove[0]) } },
        @{ Why = 'another size to put in'; Like = '*is not the listed one*'; Edit = { param($l) $l.add[0].size++ } },
        @{ Why = 'another hash to put in'; Like = '*is not the listed one*'; Edit = { param($l) $l.add[0].sha256 = 'b' * 64 } },
        @{ Why = 'a jar put in twice'; Like = '*duplicate*'; Edit = { param($l) $l.add = @($l.add) + @($l.add[0]) } },
        @{ Why = 'a jar over a file that stays'; Like = '*already lays*'; Edit = { param($l) $l.add[0].file = 'mods/Cobblemon-1.8.2.jar' } },
        @{ Why = 'a jar in a subfolder'; Like = '*plain jar*'; Edit = { param($l) $l.add[0].file = 'mods/sub/x.jar' } },
        @{ Why = 'a file outside mods'; Like = '*plain jar*'; Edit = { param($l) $l.add[0].file = 'config/x.json' } },
        @{ Why = 'a path that climbs out'; Like = '*unsafe*'; Edit = { param($l) $l.add[0].file = 'mods/../x.jar' } },
        @{ Why = 'the join fix'; Like = '*plain jar*'; Edit = { param($l) $l.add[0].file = 'mods/kewz-subtle-effects-stub-2.jar' } },
        @{ Why = 'an empty list of jars'; Like = '*puts nothing in*'; Edit = { param($l) $l.add = @() } },
        @{ Why = 'a missing list'; Like = "*has no 'remove' list*"; Edit = { param($l) $l.Remove('remove') } },
        @{ Why = 'an entry without a hash'; Like = "*has no 'sha256'*"; Edit = { param($l) $l.add[0].Remove('sha256') } },
        @{ Why = 'a jar without its source'; Like = '*without saying where*'; Edit = { param($l) $l.add[0].Remove('source') } }
    )) {
        Write-Lists $case.Edit
        Assert-Refused { Read-Lists } $case.Like $case.Why
    }
    # The jar changed after the lists were made.
    Write-Lists $null
    $vulkanJar = Join-Path $own 'vulkanmod.jar'
    $before = [IO.File]::ReadAllBytes($vulkanJar)
    [IO.File]::WriteAllBytes($vulkanJar, $before + [byte[]](0))
    Assert-Refused { Read-Lists } '*is not the listed one*' 'a jar that changed since'
    [IO.File]::WriteAllBytes($vulkanJar, $before)
    [IO.File]::WriteAllText($listPath, '{ "remove": [')
    Assert-Refused { Read-Lists } '*not valid JSON*' 'a torn list'

    # In the manifest: checked again before and after signing, with no floor of its own.
    Write-Lists $null
    $read = Read-Lists
    $section = ($read.Section | ConvertTo-Json -Depth 12) | ConvertFrom-Json
    $manifest = [pscustomobject]@{ minimumUpdaterVersion = '1.2.16'; payload = [pscustomobject]@{ size = 1 }; rendererSets = $section }
    Assert-True (Assert-CobbleRendererSetsManifest -Manifest $manifest -FileSet $fileSet) 'A sound manifest was refused.'
    Assert-True (Assert-CobbleRendererSetsManifest -Manifest ([pscustomobject]@{ payload = @{}; rendererSets = $read.Section }) -FileSet $fileSet) 'The publisher''s own manifest shape was refused.'
    Assert-True (-not (Assert-CobbleRendererSetsManifest -Manifest ([pscustomobject]@{ minimumUpdaterVersion = '1.2.16' }) -FileSet $fileSet)) 'A release without the set is not left alone.'
    Assert-Refused { Assert-CobbleRendererSetsManifest -Manifest ([pscustomobject]@{ rendererSets = $null }) -FileSet $fileSet } '*null*' 'an explicit null'
    Assert-Refused { Assert-CobbleRendererSetsManifest -Manifest ([pscustomobject]@{ rendererSets = $section }) -FileSet $fileSet } '*payload*' 'a set without a payload'
    $section.true_vulkan.remove[0].size++
    Assert-Refused { Assert-CobbleRendererSetsManifest -Manifest $manifest -FileSet $fileSet } '*but this release has*' 'a manifest changed afterwards'

    # The payload: every jar in its place, nothing else.
    $seedFile = Join-Path $work 'options.txt'
    [IO.File]::WriteAllText($seedFile, 'a:1')
    $seed = [pscustomobject]@{ path = 'options.txt'; size = 3L; sha256 = (Get-FileHash -LiteralPath $seedFile -Algorithm SHA256).Hash.ToLowerInvariant() }
    function Test-Payload([object[]]$InZip, [object[]]$Renderer) {
        $zip = Join-Path $work 'payload.zip'
        if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
        $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
        try { foreach ($file in $InZip) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.full, $file.path, [IO.Compression.CompressionLevel]::NoCompression) } }
        finally { $archive.Dispose() }
        return Assert-CobblePayloadZipInventory -ZipPath $zip -ExpectedFiles @($seed) -ExpectedSeedFiles @($seed) -ExpectedRendererFiles $Renderer
    }
    $options = [pscustomobject]@{ full = $seedFile; path = 'options.txt' }
    Assert-True (Test-Payload (@($options) + @($read.Files)) $read.Files) 'The right payload was refused.'
    Assert-Refused { Test-Payload (@($options) + @($read.Files[0])) $read.Files } '*missing inventoried files*' 'a payload without one of the jars'
    Assert-Refused { Test-Payload (@($options) + @($read.Files)) @() } '*outside the updater allowlist*' 'renderer jars nobody announced'
    $swapped = @([pscustomobject]@{ full = $read.Files[1].full; path = $read.Files[0].path }, [pscustomobject]@{ full = $read.Files[0].full; path = $read.Files[1].path })
    Assert-Refused { Test-Payload (@($options) + $swapped) $read.Files } '*does not match*' 'two jars in each other''s place'

    Assert-True (Test-CobbleNeverDistributePath -Path 'config/kewz-renderer.json') 'A player''s choice of renderer could become a default for everyone.'
    foreach ($script in @('tools\Publish-CobbleMusicRelease.ps1', 'tools\CobbleMusicRelease.Core.psm1')) {
        $errors = $null
        [void][Management.Automation.Language.Parser]::ParseFile((Join-Path $Root $script), [ref]$null, [ref]$errors)
        Assert-True ($errors.Count -eq 0) "$script does not parse: $($errors -join '; ')"
    }
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'Renderer set publisher checks passed: lists in the form of TRUE-VULKAN-LISTS.json, sources by folder, 27 refusals, one mod id per jar after the swap, no updater floor, payload inventory, the choice file never shipped.'
