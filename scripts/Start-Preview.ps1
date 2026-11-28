[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$previewRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'BingLan-Preview'
$previewDirectory = Join-Path $previewRoot ([guid]::NewGuid().ToString('N'))

Push-Location -LiteralPath $repository
try {
    dotnet publish .\src\BingLan.App\BingLan.App.csproj -c Release -o $previewDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "预览构建失败（退出码 $LASTEXITCODE）。"
    }
} finally {
    Pop-Location
}

# The app also reads this marker when the staged executable is opened directly.
New-Item -ItemType File -Path (Join-Path $previewDirectory 'BingLan.preview') | Out-Null
$executable = Join-Path $previewDirectory 'BingLan.exe'
Start-Process -FilePath $executable -ArgumentList '--interactive-qa', '--replace' -PassThru
