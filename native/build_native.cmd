@echo off
setlocal
set "compilerRoot="
for /f "tokens=*" %%i in ('"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath') do set "compilerRoot=%%i"
if not defined compilerRoot exit /b 1
call "%compilerRoot%\VC\Auxiliary\Build\vcvars32.bat" || exit /b 1
cl /nologo /std:c++17 /utf-8 /EHsc /O2 /MT /W4 /WX /LD "%~dp0SimLinkIO.cpp" /link /OUT:SimLinkIO.asi
exit /b %errorlevel%
