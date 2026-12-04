# Builds the package for one processor and checks it (W35-S16-AC3, AC5): the agent, its supervisor and the extension's bridge, published
# together with their own .NET runtime into one folder with the licences beside them, then zipped. The check refuses anything but this
# package's own files. Toesig's programs and libraries must each name the product and the version built, each program built for this
# processor and carrying its own runtime. Every other file (the runtime's and the licences) must be named with its SHA-256 in the
# committed list for this processor (src/Toesig.Agent.Core/Update/runtime-*.txt, ADR-0085 as amended), which the agent's library must
# carry too, since it is what the updater holds a new build to. The zip is made from the files checked, one by one, and read back. It is a
# check of the build's own output, not a defence against someone who controls the build machine.
#
#   powershell -ExecutionPolicy Bypass -File scripts/package.ps1 -Rid win-x64 -Out <folder> -Tier FAMILY -Version 1.2.3
#   ... -CheckOnly                (checks the folder already there, as CI does after planting something in it)
#   ... -WriteRuntimeList         (writes this processor's list from a fresh publish, after the SDK in global.json moves; then build again)
#
# Runs in Windows PowerShell 5.1 and in PowerShell 7. Writes the package under <folder>; the publish also writes the projects' bin and
# obj folders, as any build does.
param(
    [Parameter(Mandatory = $true)][ValidateSet('win-x64', 'win-arm64')][string]$Rid,
    [Parameter(Mandatory = $true)][string]$Out,
    [ValidateSet('DEVELOPER', 'IN_PERSON', 'FAMILY')][string]$Tier,
    [ValidatePattern('^[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}$')][string]$Version,
    [switch]$CheckOnly,
    [switch]$WriteRuntimeList
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$arch = $Rid.Substring(4)
$folder = Join-Path $Out "toesig-agent-windows-$arch"
$zip = "$folder.zip"
$list = Join-Path $root "src/Toesig.Agent.Core/Update/runtime-$Rid.txt"
$programs = @('Toesig.Agent', 'Toesig.Supervisor', 'Toesig.Bridge')
$libraries = @('Toesig.Agent.Core', 'Toesig.Agent.Surfaces')
$utf8 = New-Object System.Text.UTF8Encoding($false)
$latin1 = [System.Text.Encoding]::GetEncoding(28591)
if (-not $Tier -or -not $Version) { throw 'give the tier and the version this package is built as (-Tier, -Version)' }

# Toesig's own programs and libraries (their symbols inside them) and each program's settings, by name exactly.
$own = New-Object System.Collections.Generic.List[string]
foreach ($p in $programs) { foreach ($kind in '.exe', '.dll', '.deps.json', '.runtimeconfig.json') { $own.Add("$p$kind") } }
foreach ($l in $libraries) { $own.Add("$l.dll") }

# The licence the repository is under, the runtime's own licences from the runtime packs the publish used (under names that say whose
# they are) and the typefaces' licences.
function Copy-Licences([string]$into) {
    $packs = (& dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
    $deps = Get-Content -LiteralPath (Join-Path $into 'Toesig.Agent.deps.json') -Raw | ConvertFrom-Json
    $runtime = ($deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like "runtimepack.Microsoft.NETCore.App.Runtime.$Rid/*" }) -replace '.*/', ''
    $desktop = ($deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like "runtimepack.Microsoft.WindowsDesktop.App.Runtime.$Rid/*" }) -replace '.*/', ''
    if (-not $runtime -or -not $desktop) { throw 'the runtime packs the publish used are not named in its dependency list' }
    $core = Join-Path $packs "microsoft.netcore.app.runtime.$Rid/$runtime"
    $windows = Join-Path $packs "microsoft.windowsdesktop.app.runtime.$Rid/$desktop"
    Copy-Item -LiteralPath (Join-Path $core 'LICENSE.TXT') -Destination (Join-Path $into 'dotnet-runtime-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $core 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $into 'dotnet-runtime-THIRD-PARTY-NOTICES.txt')
    Copy-Item -LiteralPath (Join-Path $windows 'LICENSE') -Destination (Join-Path $into 'dotnet-windowsdesktop-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $into 'LICENSE.txt')
    # The two typefaces the setup window and the chat panel are set in live inside Toesig's interface library; their licence asks that a
    # person can read it beside them, so it ships as text too.
    foreach ($font in 'OFL-Plus-Jakarta-Sans.txt', 'OFL-JetBrains-Mono.txt') {
        Copy-Item -LiteralPath (Join-Path $root "src/Toesig.Agent.Surfaces/Fonts/$font") -Destination (Join-Path $into $font)
    }
}

if (-not $CheckOnly) {
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    foreach ($project in $programs) {
        & dotnet publish (Join-Path $root "src/$project") --configuration Release --runtime $Rid --self-contained true --output $folder --nologo -v quiet "-p:Version=$Version" "-p:ToesigDistributionTier=$Tier"
        if ($LASTEXITCODE -ne 0) { throw "$project did not publish for $Rid" }
    }
    Copy-Licences $folder
}
elseif (-not (Test-Path -LiteralPath $folder)) { throw "there is no package to check at $folder" }

function Get-Sha256([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }

# A new list, after the SDK moves. The library just published carries the old one, so this package is not zipped: build again, and the
# library then carries the list just written.
if ($WriteRuntimeList) {
    $names = [string[]]@(Get-ChildItem -LiteralPath $folder -File -Force | Where-Object { -not $own.Contains($_.Name) } | ForEach-Object { $_.Name })
    [Array]::Sort($names, [StringComparer]::Ordinal)
    $text = ($names | ForEach-Object { "$(Get-Sha256 (Join-Path $folder $_))  $_" }) -join "`n"
    [System.IO.File]::WriteAllText($list, "$text`n", $utf8)
    Write-Output "$Rid`: wrote the runtime list, $($names.Count) files; build again, so the agent's library carries it"
    exit 0
}

$problems = New-Object System.Collections.Generic.List[string]
$listed = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal)
foreach ($line in [System.IO.File]::ReadAllLines($list, $utf8)) {
    if ($line.Length -gt 66) { $listed[$line.Substring(66)] = $line.Substring(0, 64) }
}
if ($listed.Count -eq 0) { throw "the runtime list for $Rid is empty or missing: $list" }

# One folder of files, hidden ones included, each of them this package's by name exactly, and none of them missing.
Get-ChildItem -LiteralPath $folder -Directory -Force | ForEach-Object { $problems.Add("a folder of its own: $($_.Name)") }
$files = @(Get-ChildItem -LiteralPath $folder -File -Force)
$present = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
foreach ($file in $files) {
    [void]$present.Add($file.Name)
    if (-not $own.Contains($file.Name) -and -not $listed.ContainsKey($file.Name)) { $problems.Add("not one of this package's files: $($file.Name)") }
    elseif ($listed.ContainsKey($file.Name) -and -not $own.Contains($file.Name)) {
        if ((Get-Sha256 $file.FullName) -cne $listed[$file.Name]) { $problems.Add("$($file.Name) is not the runtime's file this package is built with") }
    }
}
foreach ($name in @($own) + @($listed.Keys)) { if (-not $present.Contains($name)) { $problems.Add("missing from the package: $name") } }

# The agent's library carries the list exactly as committed: it is what the updater holds the next build to.
$library = Join-Path $folder 'Toesig.Agent.Core.dll'
if (Test-Path -LiteralPath $library) {
    $carried = $latin1.GetString([System.IO.File]::ReadAllBytes($library))
    if ($carried.IndexOf($latin1.GetString([System.IO.File]::ReadAllBytes($list)), [StringComparison]::Ordinal) -lt 0) { $problems.Add("the agent's library does not carry the runtime list as committed: build again") }
}

# Toesig's programs and libraries name the product and the version built; each program is built for this processor and carries its
# runtime rather than asking for one.
foreach ($name in $own | Where-Object { $_ -like '*.exe' -or $_ -like '*.dll' }) {
    $path = Join-Path $folder $name
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $info = (Get-Item -LiteralPath $path).VersionInfo
    if ($info.ProductName -cne 'Toesig') { $problems.Add("$name does not name the product Toesig") }
    elseif ((($info.ProductVersion -split '\+')[0]) -cne $Version) { $problems.Add("$name is not version $Version") }
}
$machine = @{ 'x64' = 0x8664; 'arm64' = 0xAA64 }[$arch]
foreach ($program in $programs) {
    $exe = Join-Path $folder "$program.exe"
    if (Test-Path -LiteralPath $exe) {
        $bytes = [System.IO.File]::ReadAllBytes($exe)
        $found = [System.BitConverter]::ToUInt16($bytes, [System.BitConverter]::ToInt32($bytes, 0x3C) + 4)
        if ($found -ne $machine) { $problems.Add(("$program.exe is built for machine 0x{0:X4}, not {1}" -f $found, $arch)) }
    }
    $config = Join-Path $folder "$program.runtimeconfig.json"
    if (Test-Path -LiteralPath $config) {
        $options = (Get-Content -LiteralPath $config -Raw | ConvertFrom-Json).runtimeOptions
        if (-not $options.includedFrameworks -or $options.framework -or $options.frameworks) { $problems.Add("$program would look for a machine-wide .NET runtime") }
    }

    # Each program finds in the folder every runtime file its dependency list names, at the version named or later: three files differ
    # between the two runtime packs, and the three publishes into one folder keep whichever is newer.
    $dependencies = Join-Path $folder "$program.deps.json"
    if (Test-Path -LiteralPath $dependencies) {
        $deps = Get-Content -LiteralPath $dependencies -Raw | ConvertFrom-Json
        foreach ($target in $deps.targets.PSObject.Properties) {
            foreach ($dependency in $target.Value.PSObject.Properties) {
                foreach ($asset in @($dependency.Value.runtime.PSObject.Properties) + @($dependency.Value.native.PSObject.Properties) | Where-Object { $_ }) {
                    $leaf = Split-Path -Leaf $asset.Name
                    $file = Join-Path $folder $leaf
                    if (-not (Test-Path -LiteralPath $file)) {
                        # A file the package should hold is already said as missing; this says only what no list accounts for.
                        if (-not $listed.ContainsKey($leaf) -and -not $own.Contains($leaf)) { $problems.Add("$program needs $($asset.Name), which this package does not hold") }
                        continue
                    }
                    $wanted = $asset.Value.assemblyVersion
                    if (-not $wanted) { continue }
                    try { $have = [System.Reflection.AssemblyName]::GetAssemblyName($file).Version }
                    catch { $problems.Add("$($asset.Name) is not a library the runtime can read"); continue }
                    if ($have -lt [version]$wanted) { $problems.Add("$program needs a later $($asset.Name) than this package holds") }
                }
            }
        }
    }
}

# The agent carries the tier it was built as: the assembly's own metadata, its name and its value as the compiler writes them.
$agent = Join-Path $folder 'Toesig.Agent.dll'
if (Test-Path -LiteralPath $agent) {
    $marked = [string][char]22 + 'ToesigDistributionTier' + [string][char]$Tier.Length + $Tier
    if ($latin1.GetString([System.IO.File]::ReadAllBytes($agent)).IndexOf($marked, [StringComparison]::Ordinal) -lt 0) { $problems.Add("the agent does not carry the tier $Tier") }
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Output "REFUSED: $_" }
    exit 1
}

if ($CheckOnly) {
    Write-Output "$arch`: the package holds this package's files and nothing else"
    exit 0
}

# The zip, made from the files just checked and nothing else, then read back and compared with them.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $files) {
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $file.Name, [System.IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $archive.Dispose() }
$read = [System.IO.Compression.ZipFile]::OpenRead($zip)
try { $entries = [string[]]@($read.Entries | ForEach-Object { $_.FullName }) } finally { $read.Dispose() }
$checked = [string[]]@($files | ForEach-Object { $_.Name })
[Array]::Sort($entries, [StringComparer]::Ordinal)
[Array]::Sort($checked, [StringComparer]::Ordinal)
if (($entries -join '|') -cne ($checked -join '|')) { Write-Output 'REFUSED: the zip does not hold exactly the files checked'; exit 1 }

# Within what the updater takes (ReleasePackage: 200 MB downloaded, 600 MB unpacked).
$unpacked = ($files | Measure-Object -Property Length -Sum).Sum
$zipped = (Get-Item -LiteralPath $zip).Length
if ($zipped -gt 200MB -or $unpacked -gt 600MB) { Write-Output 'REFUSED: the package is larger than the updater takes'; exit 1 }
Write-Output ("{0}: {1} files, {2:N1} MB unpacked, {3:N1} MB zipped; version {4}, tier {5}; this package's files and nothing else" -f $arch, $files.Count, ($unpacked / 1MB), ($zipped / 1MB), $Version, $Tier)
