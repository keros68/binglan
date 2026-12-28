param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\..\bin\Release\net10.0-windows'),
    [string]$Version = ''
)
$ErrorActionPreference = 'Stop'
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$intermediate = Join-Path $OutputDirectory 'native-obj'
New-Item -ItemType Directory -Path $intermediate -Force | Out-Null

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio C++ Build Tools are required for BingLan.TaskbarGuard.' }
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$installation) { throw 'The x64 C++ toolchain is unavailable.' }
$vc = Get-ChildItem -LiteralPath (Join-Path $installation 'VC\Tools\MSVC') -Directory |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$sdkVersion = Get-ChildItem -LiteralPath (Join-Path $sdk 'Include') -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'um\shlobj_core.h') } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
if (!$sdkVersion) { throw 'A Windows SDK with shlobj_core.h is required.' }

$originalInclude = $env:INCLUDE
$originalLib = $env:LIB
try {
    $env:INCLUDE = "$vc\include;$sdk\Include\$sdkVersion\ucrt;$sdk\Include\$sdkVersion\shared;$sdk\Include\$sdkVersion\um"
    $env:LIB = "$vc\lib\x64;$sdk\Lib\$sdkVersion\ucrt\x64;$sdk\Lib\$sdkVersion\um\x64"
    $compiler = Join-Path $vc 'bin\Hostx64\x64\cl.exe'
    $rcExe = Join-Path $sdk "bin\$sdkVersion\x64\rc.exe"
    $versionRes = & (Join-Path $PSScriptRoot '..\..\..\Build-NativeVersionRes.ps1') -IntermediateDir $intermediate -OriginalFilename 'BingLan.TaskbarGuard.exe' -FileDescription 'BingLan Taskbar Recovery Guard' -IsExe -RcPath $rcExe -Version $Version
    $source = Join-Path $PSScriptRoot 'TaskbarGuard.cpp'
    $object = Join-Path $intermediate 'TaskbarGuard.obj'
    $exe = Join-Path $OutputDirectory 'BingLan.TaskbarGuard.exe'
    & $compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MT /Brepro /guard:cf /DUNICODE /D_UNICODE $source "/Fo$object" /link /Brepro /GUARD:CF /CETCOMPAT /DYNAMICBASE /HIGHENTROPYVA /NXCOMPAT /SUBSYSTEM:WINDOWS "/OUT:$exe" $versionRes kernel32.lib shell32.lib ole32.lib
    if ($LASTEXITCODE -ne 0) { throw "Native taskbar guard compilation failed ($LASTEXITCODE)." }
    Write-Output "Built x64 native taskbar guard: $exe"
}
finally {
    $env:INCLUDE = $originalInclude
    $env:LIB = $originalLib
}
