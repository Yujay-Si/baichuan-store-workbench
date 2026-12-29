param(
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64',
    [string]$SourceRoot,
    [string]$OutputDirectory,
    [string]$DotnetPath,
    [string]$InnoCompilerPath,
    [switch]$InstallerValidation,
    [string]$ExpectedTag
)
$ErrorActionPreference = 'Stop'
$releaseRoot = Split-Path -Parent $PSScriptRoot
if (-not $SourceRoot) { $SourceRoot = $releaseRoot }
$SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path
$releaseProject = Join-Path $SourceRoot 'src/StoreWorkbench/StoreWorkbench.csproj'
$platformTarget = if ($Runtime -eq 'win-arm64') { 'ARM64' } else { 'x64' }
$releaseVersion = ([xml](Get-Content -LiteralPath $releaseProject -Raw)).Project.PropertyGroup.Version
if ($releaseVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version in project file.' }
if ($ExpectedTag -and $ExpectedTag -cne "v$releaseVersion") { throw 'Git tag and application release version must match.' }

if (-not $DotnetPath) {
    $localSdk = Join-Path $env:LOCALAPPDATA 'StoreWorkbenchBuildTools/dotnet.exe'
    if (Test-Path -LiteralPath $localSdk) { $DotnetPath = $localSdk }
    else { $DotnetPath = (Get-Command dotnet -ErrorAction Stop).Source }
}
if (-not $InnoCompilerPath) {
    $InnoCompilerPath = Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe'
}
if (-not (Test-Path -LiteralPath $InnoCompilerPath)) {
    throw 'Install Inno Setup 6 or pass -InnoCompilerPath with the path to ISCC.exe.'
}

if (-not $OutputDirectory) { $OutputDirectory = Join-Path $releaseRoot "artifacts/releases/v$releaseVersion/$Runtime" }
$releaseOutput = [IO.Path]::GetFullPath($OutputDirectory)
$releasePayload = Join-Path $releaseOutput 'app'
$releaseTools = Join-Path $releaseRoot "work/release-v$releaseVersion/tools"
New-Item -ItemType Directory -Path $releaseOutput,$releaseTools -Force | Out-Null
$webViewInstaller = Join-Path $releaseTools 'MicrosoftEdgeWebview2Setup.exe'
if (-not (Test-Path -LiteralPath $webViewInstaller)) {
    Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $webViewInstaller
}
$webViewSignature = Get-AuthenticodeSignature -LiteralPath $webViewInstaller
if ($webViewSignature.Status -ne 'Valid' -or $webViewSignature.SignerCertificate.Subject -notmatch 'Microsoft Corporation') {
    throw 'Microsoft WebView2 bootstrapper signature validation failed.'
}

# Select the pinned SDK without adding or changing files in the tagged application source.
$sdkDriver = Join-Path $releaseTools "sdk-$Runtime"
New-Item -ItemType Directory -Path $sdkDriver -Force | Out-Null
'{"sdk":{"version":"8.0.428","rollForward":"disable"}}' | Set-Content -LiteralPath (Join-Path $sdkDriver 'global.json') -Encoding ascii
Push-Location $sdkDriver
try {
    & $DotnetPath publish $releaseProject -c Release -r $Runtime --self-contained true `
        "-p:PlatformTarget=$platformTarget" -p:DebugType=None -p:DebugSymbols=false `
        -p:ContinuousIntegrationBuild=true -o $releasePayload --source https://api.nuget.org/v3/index.json
    if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }
} finally { Pop-Location }
if (Get-ChildItem -LiteralPath $releasePayload -Filter '*.pdb' -Recurse) {
    throw 'Debug symbols found in release payload. Use a fresh output directory.'
}
foreach ($file in @('百川汇.exe','百川汇.dll')) {
    if ((Get-Item -LiteralPath (Join-Path $releasePayload $file)).VersionInfo.ProductVersion.Trim() -cne $releaseVersion) {
        throw 'Published application version does not match the release version.'
    }
}
Copy-Item -LiteralPath (Join-Path $SourceRoot 'LICENSE') -Destination $releasePayload
$sourceNotes = Get-Content -LiteralPath (Join-Path $releaseRoot "docs/releases/v$releaseVersion.md") -Raw -Encoding UTF8
$features = [regex]::Match($sourceNotes, '(?ms)^## 当前功能\r?\n(.*?)(?=^## )').Groups[1].Value.Trim()
$limits = [regex]::Match($sourceNotes, '(?ms)^## 已知边界\r?\n(.*)').Groups[1].Value.Trim()
if (-not $features -or -not $limits) { throw 'Release notes must include current features and known limits.' }
$targetWindows = if ($Runtime -eq 'win-arm64') { 'Windows 11 ARM64（build 22000 及以上）' } else { 'Windows 10 1809 及以上 x64（build 17763 及以上）' }
@"
# 百川汇 v$releaseVersion · $Runtime 安装版

## 当前功能

$features

## 本安装包的系统与依赖要求

- 目标系统：$targetWindows。
- 包含匹配架构的 .NET 8/WPF 运行时，无需单独安装 .NET。
- 需要 Microsoft Edge WebView2 Runtime；缺失时由微软引导程序联网安装。
- 安装到当前 Windows 用户目录；卸载保留本地店铺资料。
- 其他架构和操作系统不能直接使用本安装包。

## 已知边界

$limits
"@ | Set-Content -LiteralPath (Join-Path $releasePayload 'RELEASE-NOTES.md') -Encoding UTF8

$payloadBytes = (Get-ChildItem -LiteralPath $releasePayload -File -Recurse | Measure-Object Length -Sum).Sum
$innoOptions = @()
if ($InstallerValidation) { $innoOptions += '/DInstallerValidation' }
& $InnoCompilerPath "/DAppVersion=$releaseVersion" "/DRuntime=$Runtime" "/DSourceRoot=$SourceRoot" "/DPublishDir=$releasePayload" "/DPayloadBytes=$payloadBytes" `
    "/DReleaseDir=$releaseOutput" "/DWebViewBootstrapper=$webViewInstaller" `
    @innoOptions (Join-Path $releaseRoot 'installer/baichuan-store-workbench.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }

$releaseInstaller = Join-Path $releaseOutput "Baichuan-Store-Workbench-$releaseVersion-$Runtime-Setup.exe"
if ((Get-Item -LiteralPath $releaseInstaller).VersionInfo.ProductVersion.Trim() -cne $releaseVersion) { throw 'Installer product version mismatch.' }
$releaseChecksum = Join-Path $releaseOutput 'SHA256SUMS.txt'
$releaseHash = (Get-FileHash -LiteralPath $releaseInstaller -Algorithm SHA256).Hash.ToLowerInvariant()
"$releaseHash  $([IO.Path]::GetFileName($releaseInstaller))" | Set-Content -LiteralPath $releaseChecksum -Encoding ascii
"$releaseHash  $([IO.Path]::GetFileName($releaseInstaller))" | Set-Content -LiteralPath ($releaseInstaller + '.sha256') -Encoding ascii
$sourceCommit = git -C $SourceRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify application commit.' }
$definitionCommit = git -C $releaseRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify build-definition commit.' }
[ordered]@{
    version = $releaseVersion; runtime = $Runtime; platform_target = $platformTarget
    application_commit = $sourceCommit; build_definition_commit = $definitionCommit
    expected_tag = "v$releaseVersion"
    application_dirty = [bool](git -C $SourceRoot status --porcelain)
    sdk = '8.0.428'; installer = [IO.Path]::GetFileName($releaseInstaller); sha256 = $releaseHash
    self_contained = $true; code_signed = $false
    payload_bytes = (Get-ChildItem -LiteralPath $releasePayload -File -Recurse | Measure-Object Length -Sum).Sum
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $releaseOutput 'build-result.json') -Encoding UTF8
Write-Output "Installer: $releaseInstaller"
Write-Output "SHA256: $releaseHash"
