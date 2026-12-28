param(
    [string]$DotnetPath,
    [string]$InnoCompilerPath
)
$ErrorActionPreference = 'Stop'
$releaseRoot = Split-Path -Parent $PSScriptRoot
$releaseProject = Join-Path $releaseRoot 'src/StoreWorkbench/StoreWorkbench.csproj'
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

$releaseOutput = Join-Path $releaseRoot "artifacts/releases/v$releaseVersion"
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

& $DotnetPath publish $releaseProject -c Release -r win-x64 --self-contained true `
    -p:DebugType=None -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true `
    -o $releasePayload --source https://api.nuget.org/v3/index.json
if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }
if (Get-ChildItem -LiteralPath $releasePayload -Filter '*.pdb' -Recurse) {
    throw 'Debug symbols found in release payload. Use a fresh output directory.'
}
Copy-Item -LiteralPath (Join-Path $releaseRoot 'LICENSE') -Destination $releasePayload
Copy-Item -LiteralPath (Join-Path $releaseRoot "docs/releases/v$releaseVersion.md") -Destination (Join-Path $releasePayload 'RELEASE-NOTES.md')

& $InnoCompilerPath "/DAppVersion=$releaseVersion" "/DPublishDir=$releasePayload" `
    "/DReleaseDir=$releaseOutput" "/DWebViewBootstrapper=$webViewInstaller" `
    (Join-Path $releaseRoot 'installer/baichuan-store-workbench.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }

$releaseInstaller = Join-Path $releaseOutput "Baichuan-Store-Workbench-$releaseVersion-win-x64-Setup.exe"
$releaseChecksum = Join-Path $releaseOutput 'SHA256SUMS.txt'
$releaseHash = (Get-FileHash -LiteralPath $releaseInstaller -Algorithm SHA256).Hash.ToLowerInvariant()
"$releaseHash  $([IO.Path]::GetFileName($releaseInstaller))" | Set-Content -LiteralPath $releaseChecksum -Encoding ascii
Write-Output "Installer: $releaseInstaller"
Write-Output "SHA256: $releaseHash"
