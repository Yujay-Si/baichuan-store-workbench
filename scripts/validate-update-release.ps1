param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Tag,
    [ValidateSet('win-x64','win-arm64')][string[]]$Runtimes=@('win-x64','win-arm64'),
    [switch]$RequireLocalTag
)
$ErrorActionPreference='Stop'
if($Tag -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'){throw 'Use a stable tag such as v0.2.0.'}
$version=$Tag.Substring(1)
$Directory=(Resolve-Path -LiteralPath $Directory).Path
$lines=@()
foreach($runtime in $Runtimes) {
    $name="Baichuan-Store-Workbench-$version-$runtime-Setup.exe"
    $matches=@(Get-ChildItem -LiteralPath $Directory -File -Recurse -Filter $name)
    if($matches.Count -ne 1){throw "Expected exactly one $name; cannot publish an ambiguous or incomplete release."}
    $installer=$matches[0]
    if($installer.VersionInfo.ProductVersion.Trim() -cne $version){throw 'Installer product version does not match tag.'}
    $payload=Join-Path $installer.DirectoryName 'app'
    foreach($file in @('百川汇.exe','百川汇.dll')) {
        $app=Get-Item -LiteralPath (Join-Path $payload $file)
        if($app.VersionInfo.ProductVersion.Trim() -cne $version){throw 'Application product version does not match tag.'}
    }
    if($RequireLocalTag) {
        $manifest=Get-Content -LiteralPath (Join-Path $installer.DirectoryName 'build-result.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        if($manifest.application_dirty){throw 'Production release must be built from committed, clean application source.'}
        $commit=git rev-parse "$Tag^{commit}"
        if($LASTEXITCODE -ne 0 -or $commit -ne $manifest.application_commit){throw 'Local Git tag must point at the packaged application commit.'}
    }
    $hash=(Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $line="$hash  $name"
    $lines += $line
    $line | Set-Content -LiteralPath ($installer.FullName+'.sha256') -Encoding ascii
}
$lines | Set-Content -LiteralPath (Join-Path $Directory 'SHA256SUMS.txt') -Encoding ascii
Write-Output "Validated $Tag and $($Runtimes.Count) architecture(s). Upload these exact installers and the single root SHA256SUMS.txt."
