param(
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64',
    [string]$SourceRoot,
    [string]$OutputDirectory,
    [string]$DotnetPath,
    [string]$InnoCompilerPath
)
$ErrorActionPreference = 'Stop'
$releaseRoot = Split-Path -Parent $PSScriptRoot
if (-not $SourceRoot) { $SourceRoot = $releaseRoot }
$SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path
$releaseProject = Join-Path $SourceRoot 'src/StoreWorkbench/StoreWorkbench.csproj'
$platformTarget = if ($Runtime -eq 'win-arm64') { 'ARM64' } else { 'x64' }
$releaseVersion = ([xml](Get-Content -LiteralPath $releaseProject -Raw)).Project.PropertyGroup.Version
if ($releaseVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version in project file.' }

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
Copy-Item -LiteralPath (Join-Path $SourceRoot 'LICENSE') -Destination $releasePayload
Copy-Item -LiteralPath (Join-Path $releaseRoot "docs/releases/v$releaseVersion.md") -Destination (Join-Path $releasePayload 'RELEASE-NOTES.md')

& $InnoCompilerPath "/DAppVersion=$releaseVersion" "/DRuntime=$Runtime" "/DSourceRoot=$SourceRoot" "/DPublishDir=$releasePayload" `
    "/DReleaseDir=$releaseOutput" "/DWebViewBootstrapper=$webViewInstaller" `
    (Join-Path $releaseRoot 'installer/baichuan-store-workbench.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }

$releaseInstaller = Join-Path $releaseOutput "Baichuan-Store-Workbench-$releaseVersion-$Runtime-Setup.exe"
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
    sdk = '8.0.428'; installer = [IO.Path]::GetFileName($releaseInstaller); sha256 = $releaseHash
    self_contained = $true; code_signed = $false
    payload_bytes = (Get-ChildItem -LiteralPath $releasePayload -File -Recurse | Measure-Object Length -Sum).Sum
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $releaseOutput 'build-result.json') -Encoding UTF8
Write-Output "Installer: $releaseInstaller"
Write-Output "SHA256: $releaseHash"
