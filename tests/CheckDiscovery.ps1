# Checks which user folder is chosen for each layout of Documents/Electronic Arts.
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/..").Path
$src="$root/native"
$work="$root/build/discovery"
# rmdir removes the junctions below without following them.
if(Test-Path -LiteralPath $work){cmd /c rmdir /s /q (Resolve-Path $work).Path}
$work=New-Item -ItemType Directory -Path $work
Copy-Item -LiteralPath "$src/SimLinkIO.cpp" -Destination $work.FullName
Push-Location $work.FullName
try {
    $cmd=(Get-Content "$src/build_native.cmd" -Raw).Replace('/LD "%~dp0SimLinkIO.cpp" /link /OUT:SimLinkIO.asi','"%~dp0CheckMods.cpp" /link /OUT:CheckMods.exe')
    Set-Content CheckMods.cmd $cmd -Encoding ascii
    Set-Content CheckMods.cpp -Encoding utf8 -Value @"
// Test the same resolver without loading an ASI into the game.
#include "SimLinkIO.cpp"
int wmain(int argc, wchar_t** argv) {
    if (argc != 4) return 2;
    fs::path found;
    int status = DiscoverMods(argv[1],found);
    if (status != _wtoi(argv[2])) return 3;
    if (status == Success) return found == fs::path(argv[1])/argv[3]/L"Mods" ? 0 : 4;
    return found.empty() ? 0 : 5;
}
"@
    & ./CheckMods.cmd
    if($LASTEXITCODE){throw 'compile failed'}
    function New-TestMods([string]$Path) {
        New-Item -ItemType Directory -Path "$Path/Packages" -Force | Out-Null
        Set-Content "$Path/Resource.cfg" 'Priority 500'
    }
    function Add-TestGame([string]$Path) {
        New-Item -ItemType Directory -Path "$Path/Saves","$Path/CurrentGame.sims3" -Force | Out-Null
        Set-Content "$Path/Options.ini" '[options]'
    }
    function Test-Discovery([int]$Status,[string]$Name,[string]$Case) {
        & ./CheckMods.exe $ea $Status $Name
        if($LASTEXITCODE){throw "$Case failed $LASTEXITCODE"}
        "PASS $Case"
    }
    $ea=(New-Item -ItemType Directory -Path '玩家小明/文档/Electronic Arts' -Force).FullName
    Test-Discovery -21 '-' 'empty'
    New-TestMods "$ea/模拟人生3/Mods"
    Test-Discovery -21 '-' 'Mods alone insufficient'
    New-Item -ItemType Directory -Path "$ea/模拟人生3/CurrentGame.sims3" | Out-Null
    Test-Discovery 1 '模拟人生3' 'new game without saves or options'
    New-TestMods "$ea/The Sims 3/Mods"
    Add-TestGame "$ea/模拟人生3"
    Add-TestGame "$ea/The Sims 3"
    Test-Discovery -24 '-' 'independent locations'
    foreach($name in 'Die Sims 3','Les Sims 3','Los Sims 3','De Sims 3','玩家的自定义名称','ザ・シムズ3','심즈 3'){
        $ea=(New-Item -ItemType Directory -Path "$name/测试/Electronic Arts" -Force).FullName
        New-TestMods "$ea/$name/Mods"
        New-Item -ItemType Directory -Path "$ea/$name/Saves/城市.sims3.backup","$ea/$name/Saves/旧档.sims3.bad","$ea/$name/Saves/nested/hidden.sims3" -Force | Out-Null
        Set-Content "$ea/$name/Saves/普通文件.sims3" 'file'
        Set-Content "$ea/$name/CurrentGame.sims3" 'file'
        Test-Discovery -21 '-' 'ignore files, backups, bad saves and nested matches'
        New-Item -ItemType Directory -Path "$ea/$name/Saves/城镇.SIMS3" | Out-Null
        Test-Discovery 1 $name "save directory only in $name"
        New-TestMods "$ea/The Sims 4/Mods"
        New-Item -ItemType Directory -Path "$ea/The Sims 4/Saves" | Out-Null
        Set-Content "$ea/The Sims 4/Options.ini" '[options]'
        Test-Discovery 1 $name 'unrelated game ignored'
    }
    foreach($owner in '模擬市民3','The Sims 3'){
        $ea=(New-Item -ItemType Directory -Path "$owner/文档/Electronic Arts" -Force).FullName
        $other=if($owner -eq 'The Sims 3'){'模擬市民3'}else{'The Sims 3'}
        $target=Join-Path $work.FullName "$owner/其他位置/模组合集"
        New-TestMods $target
        foreach($name in $owner,$other){
            New-Item -ItemType Directory -Path "$ea/$name" -Force | Out-Null
            New-Item -ItemType Junction -Path "$ea/$name/Mods" -Target $target | Out-Null
        }
        Test-Discovery -21 '-' 'two aliases without game data'
        New-Item -ItemType Directory -Path "$ea/$other/TownChronicle" | Out-Null
        Set-Content "$target/Packages/SimLink.package" 'dummy'
        Test-Discovery -21 '-' 'SimLink artifacts alone never qualify'
        Add-TestGame "$ea/$owner"
        Test-Discovery 1 $owner "shared Mods owned by $owner despite unrelated artifacts"
        Set-Content "$ea/$other/Options.ini" '[options]'
        Test-Discovery -24 '-' 'partial second root'
        Add-TestGame "$ea/$other"
        Test-Discovery -24 '-' 'both have saves'
    }
} finally {Pop-Location}
