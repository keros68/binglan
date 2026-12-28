param(
    [string]$OutputDirectory = "$PSScriptRoot\bin\Release",
    [string]$Version = ''
)
$ErrorActionPreference = 'Stop'
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio C++ x64 build tools and Windows SDK are required.' }
Import-Module "$vs\Common7\Tools\Microsoft.VisualStudio.DevShell.dll"
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64' | Out-Null
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$resolvedOutput = (Resolve-Path -LiteralPath $OutputDirectory).Path
$staleObj = Join-Path $resolvedOutput 'SmtcBridge.obj'
if (Test-Path -LiteralPath $staleObj) { Remove-Item -LiteralPath $staleObj -Force }
$intermediate = Join-Path $resolvedOutput 'native-obj'
$versionRes = & "$PSScriptRoot\..\Build-NativeVersionRes.ps1" -IntermediateDir $intermediate -OriginalFilename 'BingLan.Composition.dll' -FileDescription 'BingLan Windows Composition & Radio Bridge' -Version $Version
Push-Location $resolvedOutput
try {
    & cl.exe /nologo /std:c++20 /EHsc /W4 /WX /O2 /MT /Brepro /guard:cf /DUNICODE /D_UNICODE /LD "$PSScriptRoot\BackdropComposition.cpp" "$PSScriptRoot\RadioBridge.cpp" /link /WX /Brepro /GUARD:CF /CETCOMPAT /DYNAMICBASE /HIGHENTROPYVA /NXCOMPAT /OUT:BingLan.Composition.dll $versionRes CoreMessaging.lib windowsapp.lib ole32.lib user32.lib
    if ($LASTEXITCODE -ne 0) { throw 'Composition backdrop component build failed.' }
} finally { Pop-Location }
