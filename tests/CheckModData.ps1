# Checks mod data folders and the session folder against a fixture Documents folder.
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/..").Path
$work="$root/build/mod_data"
# rmdir removes the junctions below without following them.
if(Test-Path -LiteralPath $work){cmd /c rmdir /s /q (Resolve-Path $work).Path}
$work=New-Item -ItemType Directory -Path $work
Copy-Item -LiteralPath "$root/native/build_native.cmd","$PSScriptRoot/CheckModData.cs","$root/build/FoxSimLinkIO.dll" -Destination $work.FullName
# Substitute only Windows Documents lookup in this throwaway build. Never deploy this ASI.
$code=Get-Content -Raw -Encoding utf8 -LiteralPath "$root/native/SimLinkIO.cpp"
$a=$code.IndexOf('std::wstring DocumentsPath()')
$b=$code.IndexOf('std::wstring TemporaryPath()')
if($a -lt 0 -or $b -le $a){throw 'Missing DocumentsPath'}
$code=$code.Substring(0,$a)+'std::wstring DocumentsPath(){return fs::absolute(L"Documents").native();}'+[Environment]::NewLine+$code.Substring($b)
Push-Location $work.FullName
try {
    Set-Content SimLinkIO.cpp $code -Encoding utf8
    $io='Documents/Electronic Arts/自定义游戏目录/SimLinkIO'
    $outside=New-Item -ItemType Directory -Path 'outside'
    Set-Content 'outside/test' 'unrelated'
    New-Item -ItemType Directory -Path "$io/Fox.天气" -Force | Out-Null
    New-Item -ItemType Junction -Path "$io/Linked" -Target $outside.FullName | Out-Null
    New-Item -ItemType Junction -Path "$io/Fox.天气/link" -Target $outside.FullName | Out-Null
    & ./build_native.cmd
    if($LASTEXITCODE){throw 'fixture build'}
    & 'C:/Windows/Microsoft.NET/Framework/v4.0.30319/csc.exe' /nologo /platform:x86 /codepage:65001 /reference:FoxSimLinkIO.dll CheckModData.cs
    if($LASTEXITCODE){throw 'consumer build'}
    & ./CheckModData.exe
    if($LASTEXITCODE){throw 'fixture tests'}
}finally{Pop-Location}
