param([Parameter(Mandatory)][string]$JobFile)
$ErrorActionPreference = 'Stop'
$jobDirectory = Split-Path -Parent ([IO.Path]::GetFullPath($JobFile))
$resultFile = Join-Path $jobDirectory 'result.json'
$registryPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{9B1CA8E5-0D58-48A1-A129-6AA866167C74}_is1'
$repository = 'Yujay-Si/baichuan-store-workbench'
$committed = $false
$mutex = $null
$ownsMutex = $false
$lock = $null
function Result([string]$Code) {
    @{ Code=$Code; Time=[DateTime]::UtcNow.ToString('O') } | ConvertTo-Json | Set-Content -LiteralPath $resultFile -Encoding UTF8
    # Fixed codes only. No exception text, cookies, shop IDs or signed download URLs.
    Add-Content -LiteralPath (Join-Path $jobDirectory 'host.log') -Value $Code -Encoding UTF8
}
function Fail([string]$Code) { Result $Code; throw $Code }
function SameDirectory([string]$Left,[string]$Right) {
    return [IO.Path]::GetFullPath($Left).TrimEnd('\').Equals([IO.Path]::GetFullPath($Right).TrimEnd('\'),[StringComparison]::OrdinalIgnoreCase)
}
function FileSha256([string]$Path) {
    # Use framework crypto directly: Get-FileHash is a script module that may be
    # unavailable when Windows PowerShell inherits a PowerShell 7 module path.
    $algorithm=[Security.Cryptography.SHA256]::Create()
    $stream=[IO.File]::OpenRead($Path)
    try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
    finally {$stream.Dispose();$algorithm.Dispose()}
}
function OfferRecovery([bool]$CanReopen) {
    Add-Type -AssemblyName System.Windows.Forms
    if($CanReopen) {
        if([Windows.Forms.MessageBox]::Show('安装已取消或未完成。店铺资料仍然保留。是否重新打开原目录中的百川汇？','百川汇更新','YesNo','Information') -eq 'Yes') {
            Start-Process -FilePath (Join-Path $job.InstallDirectory '百川汇.exe')
        }
    } else {
        [Windows.Forms.MessageBox]::Show('更新未能启动或完成。请从原快捷方式重新打开百川汇，或前往官方 Release 页面手动下载。店铺资料未被删除。','百川汇更新','OK','Warning') | Out-Null
    }
}
function CheckJob {
    if($job.Schema -ne 1 -or $job.Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(\+[0-9A-Za-z.-]+)?$' -or $job.Tag -cne ('v'+$job.Version)) { Fail 'job.invalid' }
    $runtime=if([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -eq 'Arm64') {'win-arm64'} elseif([Environment]::Is64BitOperatingSystem) {'win-x64'} else {Fail 'platform.unsupported'}
    $expectedName='Baichuan-Store-Workbench-'+$job.Version+'-'+$runtime+'-Setup.exe'
    if([IO.Path]::GetFileName($job.Installer) -cne $expectedName -or -not (SameDirectory (Split-Path -Parent $job.Installer) $jobDirectory)) { Fail 'installer.path' }
    $uri=[Uri]$job.AssetUrl
    if($uri.Scheme -ne 'https' -or $uri.Host -ne 'github.com' -or -not $uri.IsDefaultPort -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or
        [Uri]::UnescapeDataString($uri.AbsolutePath) -cne ('/'+$repository+'/releases/download/'+$job.Tag+'/'+$expectedName)) { Fail 'asset.source' }
    if($job.Sha256 -notmatch '^[a-fA-F0-9]{64}$' -or (FileSha256 $job.Installer) -ine $job.Sha256) { Fail 'checksum.changed' }
    if((Get-Item -LiteralPath $job.Installer).VersionInfo.ProductVersion.Trim() -cne $job.Version) { Fail 'installer.version' }
    $hive=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser,[Microsoft.Win32.RegistryView]::Registry64)
    try {
        $entry=$hive.OpenSubKey($registryPath)
        if($null -eq $entry){ Fail 'install.missing' }
        try {
            $path=[string]$entry.GetValue('Inno Setup: App Path')
            if(-not $path){$path=[string]$entry.GetValue('InstallLocation')}
            if(-not (SameDirectory $path $job.InstallDirectory) -or [string]$entry.GetValue('UninstallString') -cne $job.OriginalUninstallCommand){ Fail 'install.changed' }
        } finally {$entry.Dispose()}
    } finally {$hive.Dispose()}
    $app=Join-Path $job.InstallDirectory '百川汇.exe'
    if(-not (Test-Path -LiteralPath $app)){Fail 'install.app_missing'}
    if((Get-Item -LiteralPath $app).VersionInfo.ProductVersion.Trim() -cne $job.PreviousVersion){Fail 'install.version_changed'}
    $next=($job.Version -split '\+')[0].Split('.')
    $previous=($job.PreviousVersion -split '[+-]')[0].Split('.')
    $greater=$false
    for($i=0;$i -lt 3;$i++) {
        if([bigint]$next[$i] -gt [bigint]$previous[$i]){$greater=$true;break}
        if([bigint]$next[$i] -lt [bigint]$previous[$i]){Fail 'version.downgrade'}
    }
    if(-not $greater -and $job.PreviousVersion -notmatch '-'){Fail 'version.not_newer'}
}
try {
    $lock=[IO.File]::Open((Join-Path $jobDirectory 'host.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $job=Get-Content -LiteralPath $JobFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $mutex=New-Object Threading.Mutex($false,('Local\BaichuanStoreWorkbench.Update.'+$sid))
    if(-not $mutex.WaitOne(0)){Fail 'host.busy'}
    $ownsMutex=$true
    CheckJob
    $parent=Get-Process -Id ([int]$job.ParentProcessId) -ErrorAction Stop
    if($parent.StartTime.ToUniversalTime().Ticks -ne [long]$job.ParentStartTicks){Fail 'parent.changed'}
    [IO.File]::WriteAllText((Join-Path $jobDirectory 'ready'),'ready')
    $deadline=[DateTime]::UtcNow.AddMinutes(10)
    while(-not $parent.HasExited) {
        if(Test-Path -LiteralPath (Join-Path $jobDirectory 'cancel')){Result 'update.cancelled';exit 0}
        if([DateTime]::UtcNow -gt $deadline){Fail 'parent.timeout'}
        Start-Sleep -Milliseconds 150
        $parent.Refresh()
    }
    if(-not (Test-Path -LiteralPath (Join-Path $jobDirectory 'go')) -or (Test-Path -LiteralPath (Join-Path $jobDirectory 'cancel'))) {
        Result 'update.not_committed'; exit 0
    }
    if([IO.File]::ReadAllText((Join-Path $jobDirectory 'go')) -cne 'saved-and-closing'){Fail 'job.not_committed'}
    $committed=$true
    # Recheck bytes and installation registration after the app is completely gone.
    CheckJob
    $installerProcess=Start-Process -FilePath $job.Installer -ArgumentList @(('/DIR="'+$job.InstallDirectory+'"'),'/NORESTART','/SP-') -PassThru -Wait
    if($installerProcess.ExitCode -eq 0){Result 'install.completed'}
    else {
        Result 'install.cancelled_or_failed'
        OfferRecovery $true
    }
} catch {
    if(-not (Test-Path -LiteralPath $resultFile)){Result 'host.failed'}
    if($committed) { OfferRecovery $false }
    exit 1
} finally {
    if($mutex){if($ownsMutex){$mutex.ReleaseMutex()};$mutex.Dispose()}
    if($lock){$lock.Dispose()}
}
