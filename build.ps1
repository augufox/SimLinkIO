# Builds SimLinkIO.asi, SimLinkIO.package and the developer SDK.
# dist and sdk are updated only after every check has passed.
#
#   ./build.ps1 -GameRefs <folder> -S3pi <folder>
#
# Requires the Visual Studio C++ build tools (x86) and the .NET Framework 4 compiler.
param(
    # Folder with mscorlib and SimIFace exported from your own copy of the game.
    # They are matched by assembly name, so the file names do not matter.
    [Parameter(Mandatory = $true)][string]$GameRefs,
    # Folder with the s3pi libraries, for example an s3pe installation.
    [Parameter(Mandatory = $true)][string]$S3pi
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src = Join-Path $root 'src'
$tests = Join-Path $root 'tests'
$work = Join-Path $root 'build'
$check = Join-Path $work 'check'
$missing = Join-Path $check 'missing'
$dist = Join-Path $root 'dist'
$sdk = Join-Path $root 'sdk'
New-Item -ItemType Directory -Force -Path $work,$check,$missing,$dist,$sdk | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe'
$found = @{}
foreach ($file in Get-ChildItem -LiteralPath $GameRefs -Filter '*.dll' -File) {
    # Native or still encrypted files have no assembly name.
    try { $name = [Reflection.AssemblyName]::GetAssemblyName($file.FullName).Name } catch { continue }
    if ($name -eq 'mscorlib' -or $name -eq 'SimIFace') { $found[$name] = $file.FullName }
}
foreach ($name in 'mscorlib','SimIFace') {
    if (-not $found[$name]) { throw "Assembly $name not found in $GameRefs" }
}
$refs = $found['mscorlib'] + ';' + $found['SimIFace']
$api = Join-Path $work 'FoxSimLinkIO.dll'
$boot = Join-Path $work 'FoxSimLinkIOBoot.dll'
$asi = Join-Path $work 'SimLinkIO.asi'
$package = Join-Path $work 'SimLinkIO.package'

Push-Location $work
try {
    & (Join-Path $root 'native/build_native.cmd')
    if ($LASTEXITCODE) { throw 'Native build failed' }
} finally { Pop-Location }
$common = '/nologo','/target:library','/noconfig','/nostdlib','/optimize+','/codepage:65001',"/reference:$refs"
& $csc @common "/out:$api" (Join-Path $src 'Bridge.cs') (Join-Path $src 'ModIO.cs') (Join-Path $src 'Tools.cs') (Join-Path $src 'SessionIO.cs')
if ($LASTEXITCODE) { throw 'Core build failed' }
& $csc @common "/reference:$api" "/out:$boot" (Join-Path $src 'Boot.cs')
if ($LASTEXITCODE) { throw 'Boot build failed' }

foreach ($lib in 'Interfaces','Package','NameMapResource','ScriptResource') {
    Add-Type -Path (Join-Path $S3pi "s3pi.$lib.dll")
}
if (-not ('SimLinkIOKey' -as [type])) {
    Add-Type -TypeDefinition @'
public static class SimLinkIOKey {
    public static ulong Of(string name) {
        unchecked {
            ulong hash = 14695981039346656037UL;
            foreach (byte value in System.Text.Encoding.UTF8.GetBytes(name.ToLowerInvariant()))
                hash = (hash * 1099511628211UL) ^ value;
            return hash;
        }
    }
}
'@
}
$streams = New-Object System.Collections.ArrayList
$pkg = [s3pi.Package.Package]::NewPackage(0)
$nameMap = New-Object NameMapResource.NameMapResource(1, [IO.MemoryStream]::new([byte[]](1,0,0,0,0,0,0,0)))
$scripts = @{'FoxSimLinkIO'=$api; 'FoxSimLinkIOBoot'=$boot}
$entryClass = 'Fox.SimLinkIOBoot.Boot'
$xml = '<?xml version="1.0" encoding="utf-8"?><base><Current_Tuning><kInstantiator value="True" /></Current_Tuning></base>'

function Add-IOResource([uint32]$type, [string]$name, [IO.Stream]$stream) {
    [uint64]$id = 0
    if ($name) {
        $id = [SimLinkIOKey]::Of($name)
        $nameMap.Add($id, $name)
    }
    $stream.Position = 0
    [void]$streams.Add($stream)
    $key = New-Object s3pi.Interfaces.TGIBlock(0, $null, $type, [uint32]0, $id)
    [void]$pkg.AddResource($key, $stream, $true)
}

try {
    foreach ($name in 'FoxSimLinkIO','FoxSimLinkIOBoot') {
        $script = [ScriptResource.ScriptResource]::new(1, [IO.Stream]$null)
        $script.Version = 2
        $script.GameVersion = '0.0.0.32'
        $script.Assembly = [IO.BinaryReader]::new([IO.MemoryStream]::new([IO.File]::ReadAllBytes($scripts[$name])))
        Add-IOResource 0x073FAA07 $name $script.Stream
    }
    Add-IOResource 0x0333406C $entryClass ([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($xml)))
    Add-IOResource 0x0166038C '' $nameMap.Stream
    $pkg.SaveAs($package)
} finally {
    foreach ($stream in $streams) { $stream.Dispose() }
    [s3pi.Package.Package]::ClosePackage(0, $pkg)
}

# Read everything back from the package. The checks below run the extracted assembly.
$pkg = [s3pi.Package.Package]::OpenPackage(0, $package, $true)
try {
    $entries = @($pkg.GetResourceList)
    if ($entries.Count -ne 4) { throw 'Expected two scripts, XML, and NameMap' }
    $maps = @($entries | Where-Object { $_.ResourceType -eq 0x0166038C -and $_.Instance -eq 0 })
    if ($maps.Count -ne 1) { throw 'Missing NameMap' }
    $map = New-Object NameMapResource.NameMapResource(1, $pkg.GetResource($maps[0]))
    foreach ($name in 'FoxSimLinkIO','FoxSimLinkIOBoot',$entryClass) {
        $id = [SimLinkIOKey]::Of($name)
        $type = if ($name -eq $entryClass) { 0x0333406C } else { 0x073FAA07 }
        $match = @($entries | Where-Object { $_.ResourceGroup -eq 0 -and $_.ResourceType -eq $type -and $_.Instance -eq $id })
        if ($match.Count -ne 1 -or $map[$id] -ne $name) { throw "TGI or name mismatch for $name" }
        $stream = $pkg.GetResource($match[0])
        try {
            if ($type -eq 0x073FAA07) {
                $reader = (New-Object ScriptResource.ScriptResource(1, $stream)).Assembly
                $bytes = $reader.ReadBytes([int]$reader.BaseStream.Length)
                $extracted = Join-Path $check "$name.dll"
                [IO.File]::WriteAllBytes($extracted, $bytes)
                if ((Get-FileHash $extracted).Hash -ne (Get-FileHash $scripts[$name]).Hash) { throw "Assembly mismatch $name" }
                if ([Reflection.AssemblyName]::GetAssemblyName($extracted).Name -ne $name) { throw "Wrong assembly name $name" }
            } elseif ([IO.StreamReader]::new($stream).ReadToEnd() -ne $xml) { throw 'Tuning mismatch' }
        } finally { $stream.Dispose() }
        Write-Output ('Verified {0} {1:X16}' -f $name,$id)
    }
} finally { [s3pi.Package.Package]::ClosePackage(0, $pkg) }

# Mods compiled against an older SDK resolve this exact identity. Never change it.
$identity = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $check 'FoxSimLinkIO.dll'))
if ($identity.Version.ToString() -ne '0.5.0.0') { throw "Assembly identity changed to $($identity.Version)" }

$consumer = Join-Path $check 'Check.exe'
& $csc /nologo /platform:x86 /codepage:65001 "/reference:$(Join-Path $check 'FoxSimLinkIO.dll')" "/out:$consumer" (Join-Path $tests 'Check.cs')
if ($LASTEXITCODE) { throw 'External consumer compile failed' }
Copy-Item -LiteralPath $consumer,(Join-Path $check 'FoxSimLinkIO.dll') -Destination $missing -Force
Push-Location $missing
try {
    & (Join-Path $missing 'Check.exe') missing
    if ($LASTEXITCODE) { throw 'Missing ASI check failed' }
} finally { Pop-Location }
Copy-Item -LiteralPath $asi -Destination $check -Force
Push-Location $check
try {
    & $consumer
    if ($LASTEXITCODE) { throw 'External consumer failed' }
    & $consumer late
    if ($LASTEXITCODE) { throw 'Late ASI check failed' }
} finally { Pop-Location }
& (Join-Path $tests 'CheckDiscovery.ps1')
& (Join-Path $tests 'CheckModData.ps1')

Copy-Item -LiteralPath $package,$asi -Destination $dist -Force
Copy-Item -LiteralPath $api -Destination $sdk -Force
Get-FileHash -LiteralPath (Join-Path $dist 'SimLinkIO.asi'),(Join-Path $dist 'SimLinkIO.package'),(Join-Path $sdk 'FoxSimLinkIO.dll') |
    ForEach-Object { Write-Output ('{0}  {1}' -f $_.Hash,(Split-Path $_.Path -Leaf)) }
