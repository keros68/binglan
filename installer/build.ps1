# Builds the self-contained installer and portable archive, the framework-dependent archive,
# or (-Online) the small installer that installs the .NET 10 Desktop Runtime when it is missing.
param(
    [string]$Version = "1.7.5",
    [switch]$FrameworkDependentPortable,
    [switch]$Online
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$guide = Join-Path $root "docs\USER-GUIDE.md"
$fontLicenses = @(Get-ChildItem -Path (Join-Path $root "src\BingLan.App\Assets\Fonts\LICENSE-*.txt") -File)
if ($FrameworkDependentPortable -and $Online) { throw "-FrameworkDependentPortable 与 -Online 只能选一个。" }
$selfContained = -not ($FrameworkDependentPortable -or $Online)
$variant = if ($selfContained) { "" } elseif ($Online) { "-online" } else { "-framework-dependent" }
$buildsInstaller = $selfContained -or $Online
if ($buildsInstaller) {
    $iscc = @(
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue)?.Source,
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $iscc) { throw "未找到 Inno Setup。可运行 winget install JRSoftware.InnoSetup --scope user 安装。" }
}

$publish = Join-Path $PSScriptRoot "obj\publish$variant"
if (Test-Path -LiteralPath $publish) { Remove-Item -Recurse -Force -LiteralPath $publish }
dotnet publish (Join-Path $root "src\BingLan.App\BingLan.App.csproj") -c Release -r win-x64 `
    --self-contained $selfContained.ToString().ToLowerInvariant() -p:SatelliteResourceLanguages="zh-Hans%3Ben" -p:Version=$Version -o $publish
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
foreach ($fileName in @("BingLan.exe", "en\BingLan.resources.dll", "BingLan.Composition.dll", "BingLan.Taskbar.Xaml.dll", "BingLan.TrayContextNative.dll", "BingLan.TaskbarGuard.exe", "BingLan.ElevatedWindowHelper.exe")) {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $fileName) -PathType Leaf)) {
        throw "发布目录缺少 $fileName。"
    }
}
$isccArgs = @("/DAppVersion=$Version", "/DPublishDir=obj\publish$variant")
if ($Online) {
    # Pin the exact Windows Desktop Runtime the setup may install: the URL comes from Microsoft's
    # release metadata, the download is checked against its SHA-512, and Setup gets the SHA-256.
    $metadata = Invoke-RestMethod "https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json"
    $release = @($metadata.releases | Where-Object { $_.'release-version' -eq $metadata.'latest-release' })[0]
    $runtime = @($release.windowsdesktop.files | Where-Object { $_.name -eq "windowsdesktop-runtime-win-x64.exe" })[0]
    if (-not $runtime -or $runtime.url -notmatch '\Ahttps://builds\.dotnet\.microsoft\.com/') {
        throw "未在 .NET 10 发布元数据中找到 Windows Desktop Runtime x64 安装程序。"
    }
    $runtimeVersion = $release.windowsdesktop.version
    $runtimeFile = Join-Path $PSScriptRoot "obj\windowsdesktop-runtime-$runtimeVersion-win-x64.exe"
    if (-not (Test-Path -LiteralPath $runtimeFile) -or
        (Get-FileHash -LiteralPath $runtimeFile -Algorithm SHA512).Hash -ne $runtime.hash) {
        New-Item -ItemType Directory -Path (Split-Path $runtimeFile) -Force | Out-Null
        Invoke-WebRequest -Uri $runtime.url -OutFile $runtimeFile
        if ((Get-FileHash -LiteralPath $runtimeFile -Algorithm SHA512).Hash -ne $runtime.hash) {
            Remove-Item -LiteralPath $runtimeFile
            throw "下载的 .NET Desktop Runtime 与微软发布元数据的 SHA-512 不一致。"
        }
    }
    $runtimeSha256 = (Get-FileHash -LiteralPath $runtimeFile -Algorithm SHA256).Hash.ToLowerInvariant()
    $isccArgs += "/DOnline=1", "/DRuntimeVersion=$runtimeVersion", "/DRuntimeUrl=$($runtime.url)", "/DRuntimeSha256=$runtimeSha256"
}
if ($buildsInstaller) {
    # The online installer can replace a self-contained build. Only the SDK's runtime
    # assets at their published names and exact hashes may be retired during that switch.
    $runtimeFiles = @()
    if ($Online) {
        $reference = Join-Path $PSScriptRoot ("obj\runtime-" + [guid]::NewGuid().ToString("N"))
        try {
            dotnet publish (Join-Path $root "src\BingLan.App\BingLan.App.csproj") -c Release -r win-x64 --self-contained true -p:SatelliteResourceLanguages="zh-Hans%3Ben" -p:Version=$Version -o $reference
            if ($LASTEXITCODE -ne 0) { throw "无法生成完整包的运行库清单。" }
            $deps = Get-Content -LiteralPath (Join-Path $reference "BingLan.deps.json") -Raw | ConvertFrom-Json -AsHashtable
            $runtimeFiles = @(foreach ($library in $deps.targets[$deps.runtimeTarget.name].GetEnumerator()) {
                if ($library.Key -notmatch '^runtimepack\.Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.win-x64/') { continue }
                foreach ($type in "native", "runtime") {
                    foreach ($name in $library.Value[$type].Keys) {
                        if ($name -notmatch '^[A-Za-z0-9_.-]+\.(dll|exe)$' -or (Test-Path -LiteralPath (Join-Path $publish $name))) { continue }
                        $sha = (Get-FileHash -LiteralPath (Join-Path $reference $name) -Algorithm SHA256).Hash
                        "$sha  $name"
                    }
                }
            })
            if (-not ($runtimeFiles -match '  hostfxr\.dll$')) { throw "运行库清单缺少 hostfxr.dll。" }
        } finally {
            if ((Test-Path -LiteralPath $reference) -and (Resolve-Path -LiteralPath $reference).Path -eq $reference) {
                Remove-Item -Recurse -Force -LiteralPath $reference
            }
        }
    }
    $packageHashes = & {
        foreach ($file in (Get-ChildItem -LiteralPath $publish -File -Recurse)) {
            $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            $name = [IO.Path]::GetRelativePath($publish, $file.FullName)
            "$hash  $name"
        }
        foreach ($file in $fontLicenses) {
            "$((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)  字体许可\$($file.Name)"
        }
        "$((Get-FileHash -LiteralPath $guide -Algorithm SHA256).Hash)  使用说明.md"
    }
    # The list is compiled into Setup, so no text file is read or converted at run time.
    $manifest = @("procedure FillPackageFiles();", "begin",
        "  SetArrayLength(PackageFiles, $($packageHashes.Count));")
    $manifest += for ($i = 0; $i -lt $packageHashes.Count; $i++) {
        "  PackageFiles[$i] := '$($packageHashes[$i].Replace("'", "''"))';"
    }
    $manifest += "  SetArrayLength(BundledRuntimeFiles, $($runtimeFiles.Count));"
    $manifest += for ($i = 0; $i -lt $runtimeFiles.Count; $i++) {
        "  BundledRuntimeFiles[$i] := '$($runtimeFiles[$i])';"
    }
    $manifest += "end;"
    $manifest | Set-Content -LiteralPath (Join-Path $PSScriptRoot "obj\package-manifest.iss") -Encoding utf8BOM

    & $iscc @isccArgs (Join-Path $PSScriptRoot "BingLan.iss")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if ($Online) {
    Write-Host "已生成 installer\bin\BingLan-OnlineSetup-$Version.exe（缺少时安装 .NET Desktop Runtime $runtimeVersion）"
    exit 0
}

# Keep the publish output and the additional documentation under a single BingLan root.
$portable = Join-Path $PSScriptRoot "obj\portable$variant"
$stage = Join-Path $portable "BingLan"
if (Test-Path -LiteralPath $portable) { Remove-Item -Recurse -Force -LiteralPath $portable }
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item -Path (Join-Path $publish "*") -Destination $stage -Recurse
if ($FrameworkDependentPortable) {
    Get-ChildItem -LiteralPath $stage -File -Recurse -Filter "*.pdb" | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName
    }
}
Copy-Item -LiteralPath $guide -Destination (Join-Path $stage "使用说明.md")
New-Item -ItemType Directory -Path (Join-Path $stage "字体许可") | Out-Null
Copy-Item -LiteralPath $fontLicenses.FullName -Destination (Join-Path $stage "字体许可")
$outputFolder = Join-Path $PSScriptRoot "bin"
New-Item -ItemType Directory -Path $outputFolder -Force | Out-Null
$zipName = "BingLan-$Version-portable$variant.zip"
$zip = Join-Path $outputFolder $zipName
$temporaryZip = Join-Path $outputFolder ([guid]::NewGuid().ToString() + ".tmp")
try {
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stage, $temporaryZip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    Move-Item -Force -LiteralPath $temporaryZip -Destination $zip
} finally {
    if (Test-Path -LiteralPath $temporaryZip) { Remove-Item -LiteralPath $temporaryZip }
    Remove-Item -Recurse -Force -LiteralPath $portable
}
if ($selfContained) {
    Write-Host "已生成 installer\bin\BingLan-Setup-$Version.exe 和 installer\bin\$zipName"
} else {
    Write-Host "已生成 installer\bin\$zipName（需要 .NET 10 Windows Desktop Runtime x64）"
}
