param(
    [Parameter(Mandatory = $true)][string]$IntermediateDir,
    [Parameter(Mandatory = $true)][string]$OriginalFilename,
    [Parameter(Mandatory = $true)][string]$FileDescription,
    [switch]$IsExe,
    [string]$RcPath = '',
    [string]$Version = ''
)
$ErrorActionPreference = 'Stop'
$IntermediateDir = [IO.Path]::GetFullPath($IntermediateDir)
New-Item -ItemType Directory -Path $IntermediateDir -Force | Out-Null

$rawVersion = if (![string]::IsNullOrWhiteSpace($Version)) { $Version.Trim() } else { '' }
if ([string]::IsNullOrWhiteSpace($rawVersion)) {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $propsPath = Join-Path $repoRoot 'Directory.Build.props'
    if (!(Test-Path -LiteralPath $propsPath)) {
        throw "Directory.Build.props not found at $propsPath"
    }

    [xml]$propsXml = Get-Content -LiteralPath $propsPath -Raw
    $versionNode = Select-Xml -Xml $propsXml -XPath '//PropertyGroup/Version' | Select-Object -First 1 -ExpandProperty Node
    $rawVersion = if ($versionNode) { $versionNode.InnerText.Trim() } else { '' }
}
if ([string]::IsNullOrWhiteSpace($rawVersion)) {
    $rawVersion = '1.0.0'
}
$cleanVersion = ($rawVersion -split '[-+]')[0]
$parts = $cleanVersion.Split('.')
$major = if ($parts.Count -ge 1) { [int]$parts[0] } else { 1 }
$minor = if ($parts.Count -ge 2) { [int]$parts[1] } else { 0 }
$patch = if ($parts.Count -ge 3) { [int]$parts[2] } else { 0 }
$verStr = "$major.$minor.$patch.0"
$fileType = if ($IsExe) { 'VFT_APP' } else { 'VFT_DLL' }

$headerPath = Join-Path $IntermediateDir 'BingLanGeneratedVersion.h'
$headerContent = @(
    '#pragma once',
    "#define BINGLAN_VER_MAJOR $major",
    "#define BINGLAN_VER_MINOR $minor",
    "#define BINGLAN_VER_PATCH $patch",
    "#define BINGLAN_VER_STR `"$verStr`"",
    "#define BINGLAN_VER_ORIGINALFILENAME `"$OriginalFilename`"",
    "#define BINGLAN_VER_FILEDESCRIPTION `"$FileDescription`"",
    "#define BINGLAN_VER_FILETYPE $fileType"
) -join "`r`n"
Set-Content -LiteralPath $headerPath -Value $headerContent -Encoding Ascii

$resolvedRc = $RcPath
if ([string]::IsNullOrWhiteSpace($resolvedRc) -or !(Test-Path -LiteralPath $resolvedRc)) {
    $resolvedRc = (Get-Command rc.exe -ErrorAction SilentlyContinue)?.Source
}
if ([string]::IsNullOrWhiteSpace($resolvedRc) -or !(Test-Path -LiteralPath $resolvedRc)) {
    $sdkBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path -LiteralPath $sdkBin) {
        $resolvedRc = Get-ChildItem -LiteralPath $sdkBin -Directory |
            Where-Object { $_.Name -match '^\d+\.' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'x64\rc.exe')) } |
            Sort-Object { [version]$_.Name } -Descending |
            Select-Object -First 1 |
            ForEach-Object { Join-Path $_.FullName 'x64\rc.exe' }
    }
}
if ([string]::IsNullOrWhiteSpace($resolvedRc) -or !(Test-Path -LiteralPath $resolvedRc)) {
    throw 'Windows SDK rc.exe was not found.'
}

$rcSource = Join-Path $PSScriptRoot 'NativeVersion.rc'
$resOutput = Join-Path $IntermediateDir "$OriginalFilename.res"
$rcOutput = & $resolvedRc /nologo "/I$IntermediateDir" "/fo$resOutput" $rcSource 2>&1
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $resOutput)) {
    $detail = ($rcOutput | ForEach-Object { $_.ToString() }) -join ' '
    throw "rc.exe failed for $OriginalFilename ($LASTEXITCODE): $detail"
}

Write-Output $resOutput
