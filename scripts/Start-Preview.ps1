[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$previewRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'BingLan-Preview'
$previewDirectory = Join-Path $previewRoot ([guid]::NewGuid().ToString('N'))

Push-Location -LiteralPath $repository
try {
    dotnet publish .\src\BingLan.App\BingLan.App.csproj -c Release -r win-x64 --self-contained false -o $previewDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "预览构建失败（退出码 $LASTEXITCODE）。"
    }
} finally {
    Pop-Location
}

# The app also reads this marker when the staged executable is opened directly.
New-Item -ItemType File -Path (Join-Path $previewDirectory 'BingLan.preview') | Out-Null
$executable = Join-Path $previewDirectory 'BingLan.exe'
$preview = Start-Process -FilePath $executable -ArgumentList '--interactive-qa', '--replace' -PassThru
$preview

# Each preview is a full build; remove earlier ones once the replaced instance has exited.
Start-Sleep -Seconds 5
$running = @(Get-Process -Name BingLan -ErrorAction SilentlyContinue | ForEach-Object Path)
Get-ChildItem -LiteralPath $previewRoot -Directory |
    Where-Object { $_.FullName -ne $previewDirectory -and $_.Name -match '^[0-9a-f]{32}$' } |
    Where-Object { $prefix = $_.FullName + '\'; -not ($running | Where-Object { $_ -and $_.StartsWith($prefix) }) } |
    ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
