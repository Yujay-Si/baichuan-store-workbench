param([string]$ToolsDirectory)
$ErrorActionPreference = 'Stop'
if (-not $ToolsDirectory) {
    $ToolsDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'work/windows-build-tools'
}
New-Item -ItemType Directory -Path $ToolsDirectory -Force | Out-Null
$compiler = Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $download = Join-Path $ToolsDirectory 'innosetup-6.7.4.exe'
    Invoke-WebRequest -Uri 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe' -OutFile $download -TimeoutSec 180
    $signature = Get-AuthenticodeSignature -LiteralPath $download
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Pyrsys B.V.') {
        throw 'Official Inno Setup installer signature validation failed.'
    }
    $target = Split-Path -Parent $compiler
    $process = Start-Process -FilePath $download -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CURRENTUSER',('/DIR="' + $target + '"')) -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw 'Inno Setup installation failed.' }
}
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Inno Setup compiler not found.' }
Write-Output "Inno compiler ready: $compiler"
