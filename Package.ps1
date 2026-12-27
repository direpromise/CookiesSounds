#Requires -Version 7.0
# Package the tested release DLL and only the assets it loads.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$name = 'CookiesSounds'
$source = $PSScriptRoot
$manifest = Get-Content -LiteralPath "$source/manifest.json" -Raw | ConvertFrom-Json
$version = [string]$manifest.version_number
if ($manifest.name -cne $name -or $version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw 'Expected the repository package name and a three-part version.'
}
[xml]$project = Get-Content -LiteralPath "$source/$name.csproj" -Raw
$dll = [Reflection.AssemblyName]::GetAssemblyName("$source/$name.dll")
if ($project.Project.PropertyGroup.Version -cne $version -or $dll.Name -cne $name -or $dll.Version.ToString(3) -cne $version) {
    throw "The project, manifest and release DLL must all be $name $version."
}
# Verify the shipped DLL without loading Unity or executing the plugin.
$stream = [IO.File]::OpenRead("$source/$name.dll")
$pe = $null
try {
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    foreach ($handle in $reader.MemberReferences) {
        $member = $reader.GetMemberReference($handle)
        if ($reader.GetString($member.Name) -in 'get_ManagerObject', 'ManagerObject') {
            throw 'Plugins must not depend on the BepInEx manager object.'
        }
    }
    $entriesFound = 0
    foreach ($handle in $reader.TypeDefinitions) {
        $type = $reader.GetTypeDefinition($handle)
        if ($type.BaseType.Kind -ne 'TypeReference') { continue }
        $base = $reader.GetTypeReference([System.Reflection.Metadata.TypeReferenceHandle]$type.BaseType)
        if ($reader.GetString($base.Name) -ne 'BaseUnityPlugin') { continue }
        $entriesFound++
        $methods = foreach ($method in $type.GetMethods()) { $reader.GetString($reader.GetMethodDefinition($method).Name) }
        if ('Awake' -notin $methods -or ($methods -match '^(Start|Update|LateUpdate|FixedUpdate|OnEnable|OnDisable|OnDestroy|OnGUI|OnApplicationQuit)$')) {
            throw 'Use Awake for plugin initialization. Put ongoing work on a separate component.'
        }
    }
    if ($entriesFound -ne 1) { throw "Expected one BepInEx entry point for $name." }
} finally {
    if ($pe) { $pe.Dispose() }
    $stream.Dispose()
}

$code = Get-Content -LiteralPath "$source/Plugin.cs" -Raw
if ($code -cnotmatch ('const\s+string\s+(?:modVersion|Version)\s*=\s*"' + [regex]::Escape($version) + '"')) {
    throw "The source plugin version must be $version."
}
if ($manifest.description.Length -gt 250) { throw 'The Thunderstore description exceeds 250 characters.' }
$entries = [ordered]@{}
foreach ($file in 'manifest.json', 'README.md', 'CHANGELOG.md', 'icon.png') { $entries[$file] = "$source/$file" }
if (Test-Path -LiteralPath "$source/LICENSE") { $entries['LICENSE'] = "$source/LICENSE" }
$prefix = "BepInEx/plugins/$name"
$entries["$prefix/$name.dll"] = "$source/$name.dll"
$files = @(Get-ChildItem -LiteralPath "$source/Sounds" -File -Recurse -Filter '*.ogg' | Sort-Object FullName)
if (!$files.Count) { throw 'No clips in Sounds.' }
foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($source, $file.FullName).Replace('\', '/')
    if ($relative -cnotmatch '^Sounds/[^/]+/[^/]+\.ogg$') { throw "Unexpected audio path $relative" }
    $entries["$prefix/$relative"] = $file.FullName
}
$entries["$prefix/ogg/README.txt"] = "$source/ogg/README.txt"
foreach ($clip in (Get-ChildItem -LiteralPath "$source/ogg" -File -Filter '*.ogg' | Sort-Object Name)) {
    if ($clip.Name -in 'rt_scanner_signal_01.ogg', 'High Pitched rt_scanner_signal_01.ogg') {
        throw "Removed scanner clip found in the release folder: $($clip.Name)"
    }
    $entries["$prefix/ogg/$($clip.Name)"] = $clip.FullName
}
# Two logical slots use the same recordings as other cues. Do not ship either twice.
foreach ($shared in 'Sounds/HangarDoorOpening/Origins5-4.ogg', 'Sounds/IcecreamTruckFar/Fire-Sale-Alternate-8.ogg') {
    if (!$entries.Contains("$prefix/$shared")) { throw "Missing shared recording $shared" }
}
foreach ($alias in 'Sounds/HangarDoorOpening/Origins6-4.ogg', 'Sounds/IcecreamTruckV2VehicleDeliveryVerFar/Fire-Sale-Alternate-25.ogg') {
    if ($entries.Contains("$prefix/$alias")) { throw "Duplicate sound slot $alias is already mapped by SoundBank." }
}
# Only hash same-size candidates, so routine packaging avoids rereading all the audio.
$candidates = $entries.Values | Where-Object { $_ -like '*.ogg' } | ForEach-Object { Get-Item -LiteralPath $_ }
foreach ($set in ($candidates | Group-Object Length | Where-Object Count -gt 1)) {
    $seen = @{}
    foreach ($clip in $set.Group) {
        $hash = (Get-FileHash -LiteralPath $clip.FullName).Hash
        if ($seen.ContainsKey($hash)) { throw "Duplicate audio $($clip.Name) and $($seen[$hash])" }
        $seen[$hash] = $clip.Name
    }
}

# Count embedded art as well as loose files. Review the budget when adding new artwork.
$art = "$source/icon.png"
$pngBytes = ($art | ForEach-Object { (Get-Item -LiteralPath $_).Length } | Measure-Object -Sum).Sum
if ($pngBytes -gt 58KB) { throw "PNG assets exceed 58 KiB ($pngBytes bytes). Check lossless compression." }

foreach ($path in $entries.Values) {
    $file = Get-Item -LiteralPath $path -Force
    if ($file.PSIsContainer -or $file.Length -eq 0 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Invalid package input $path"
    }
}
$icon = [IO.File]::ReadAllBytes("$source/icon.png")
if ([BitConverter]::ToString($icon, 0, 8) -ne '89-50-4E-47-0D-0A-1A-0A' -or
    [BitConverter]::ToString($icon, 16, 8) -ne '00-00-01-00-00-00-01-00') {
    throw 'Thunderstore requires a 256 by 256 PNG icon.'
}

# Ogg is already compressed. The highest deflate level can make some clips larger.
# Compare them at build time only, without ever decoding or changing the audio.
function Get-OggCompressionLevel([string]$path, [IO.Compression.CompressionLevel]$maximum) {
    $normal = [IO.Compression.CompressionLevel]::Optimal
    if ($maximum -eq $normal) { return $normal }
    $sourceStream = [IO.File]::OpenRead($path)
    $buffer = [IO.MemoryStream]::new()
    try {
        $best = $normal
        $length = [long]::MaxValue
        foreach ($level in $normal, $maximum) {
            $sourceStream.Position = 0
            $buffer.SetLength(0)
            $deflater = [IO.Compression.DeflateStream]::new($buffer, $level, $true)
            try { $sourceStream.CopyTo($deflater) } finally { $deflater.Dispose() }
            if ($buffer.Length -lt $length) { $length = $buffer.Length; $best = $level }
        }
        return $best
    } finally { $sourceStream.Dispose(); $buffer.Dispose() }
}

$compression = if ([Enum]::GetNames([IO.Compression.CompressionLevel]) -contains 'SmallestSize') { [IO.Compression.CompressionLevel]::SmallestSize } else { [IO.Compression.CompressionLevel]::Optimal }
$out = Join-Path $source 'dist'
[IO.Directory]::CreateDirectory($out) | Out-Null
# Thunderstore supports animated images but not GitHub's native attachment player.
# Link the two previews to the public players, never to the expiring video URLs.
$readme = [IO.File]::ReadAllText($entries['README.md'])
$players = 'https://github.com/direpromise/CookiesSounds#-did-that-clown-horn-just-talk'
$poster = '(\]\(https://raw\.githubusercontent\.com/direpromise/CookiesSounds/main/media/(?:horn|gift)\.webp\)\])\(https://github\.com/user-attachments/assets/[\da-f-]{36}\)'
$storeReadme = $readme -creplace $poster, ('$1(' + $players + ')')
if ($storeReadme -cne $readme) {
    $storeReadme = $storeReadme.Replace('Turn the sound on for these two! 🔊', 'Click either clip to watch both videos with sound on GitHub! 🔊')
}
$entries['README.md'] = Join-Path $out 'README.md'
[IO.File]::WriteAllText($entries['README.md'], $storeReadme, [Text.UTF8Encoding]::new($false))

$path = Join-Path $out "ChocolateCookies-$name-$version.zip"
$stage = Join-Path $out ([IO.Path]::GetRandomFileName())
try {
    $zip = [IO.Compression.ZipFile]::Open($stage, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $entries.GetEnumerator()) {
            $entryLevel = if ($entry.Key -like '*.ogg') { Get-OggCompressionLevel $entry.Value $compression } else { $compression }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $entry.Value, $entry.Key, $entryLevel) | Out-Null
        }
    } finally { $zip.Dispose() }
    [IO.File]::Move($stage, $path, $true)
} finally {
    if ([IO.File]::Exists($stage)) { [IO.File]::Delete($stage) }
}

# tcli uploads this exact ZIP. Keep manifest.json as the only source of metadata.
$metadata = @(
    '[config]'
    'schemaVersion = "0.0.1"'
    '[package]'
    'namespace = "ChocolateCookies"'
    "name = " + (ConvertTo-Json $name -Compress)
    "versionNumber = " + (ConvertTo-Json $version -Compress)
    "description = " + (ConvertTo-Json $manifest.description -Compress)
    "websiteUrl = " + (ConvertTo-Json $manifest.website_url -Compress)
    'containsNsfwContent = false'
    '[package.dependencies]'
    foreach ($dependency in $manifest.dependencies) {
        if ($dependency -cnotmatch '^([A-Za-z0-9_]+-[A-Za-z0-9_]+)-(\d+\.\d+\.\d+)$' -or
            $Matches[1] -ieq "ChocolateCookies-$name") { throw "Invalid dependency $dependency" }
        '"{0}" = "{1}"' -f $Matches[1], $Matches[2]
    }
    '[build]'
    'icon = "../icon.png"'
    'readme = "./README.md"'
    'outdir = "./build"'
    foreach ($entry in $entries.GetEnumerator()) {
        if ($entry.Key -in 'manifest.json', 'README.md', 'icon.png') { continue }
        $relative = [IO.Path]::GetRelativePath($source, $entry.Value).Replace('\', '/')
        '[[build.copy]]'
        "source = " + (ConvertTo-Json "../$relative" -Compress)
        "target = " + (ConvertTo-Json $entry.Key -Compress)
    }
    '[publish]'
    'repository = "https://thunderstore.io"'
    'communities = ["lethal-company"]'
    '[publish.categories]'
    'lethal-company = ["mods", "clientside", "audio", "ai-generated"]'
)
Set-Content -LiteralPath "$out/thunderstore.toml" -Value $metadata -Encoding utf8NoBOM
Write-Host "Created $path with $($entries.Count) files."
