param([Parameter(Mandatory)][string]$ChecksDirectory,[switch]$SkipBuild,[switch]$ResetFixture)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$ChecksDirectory=[IO.Path]::GetFullPath($ChecksDirectory)
if(-not $ChecksDirectory.StartsWith(([IO.Path]::GetFullPath((Join-Path $root 'work'))+[IO.Path]::DirectorySeparatorChar),[StringComparison]::OrdinalIgnoreCase)){throw 'Local validation must stay inside this workspace work directory.'}
New-Item -ItemType Directory -Path $ChecksDirectory -Force | Out-Null
$identity='{73344542-862B-4599-8E94-1A1933FE504C}'
$registry='Software\Microsoft\Windows\CurrentVersion\Uninstall\'+$identity+'_is1'
$key='HKCU:\'+$registry
$caption='百川汇-本地更新验证'
$desktop=Join-Path ([Environment]::GetFolderPath('Desktop')) ($caption+'.lnk')
$startMenu=Join-Path ([Environment]::GetFolderPath('Programs')) ($caption+'.lnk')
$target=Join-Path $ChecksDirectory '自定义 安装目录/百川汇'
$data=Join-Path $ChecksDirectory ('虚构店铺资料-'+[Guid]::NewGuid().ToString('N'))
$dotnet=Join-Path $env:LOCALAPPDATA 'StoreWorkbenchBuildTools/dotnet.exe'
$compiler=Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe'
$bootstrap=Join-Path $root 'work/release-v0.1.0/tools/MicrosoftEdgeWebview2Setup.exe'
$report=[ordered]@{verified=$false;cases=@();os=[Environment]::OSVersion.Version.ToString();test_identity=$identity;production_identity_unchanged=$false}
function Assert($condition,[string]$message){if(-not $condition){throw $message}}
function Pass([string]$message){$report.cases+=$message;Write-Output "PASS $message"}
function WaitUntil([scriptblock]$condition,[int]$seconds=30){$deadline=(Get-Date).AddSeconds($seconds);while(-not (& $condition)){if((Get-Date) -gt $deadline){throw 'Readiness timeout'};Start-Sleep -Milliseconds 100}}
function Hashes([string]$directory){$map=@{};if(Test-Path -LiteralPath $directory){Get-ChildItem -LiteralPath $directory -Recurse -File | ForEach-Object {$map[[IO.Path]::GetRelativePath($directory,$_.FullName)]=(Get-FileHash -LiteralPath $_.FullName).Hash}};return $map}
function SameHashes($before,$after){Assert ($before.Count -eq $after.Count) 'File set changed';foreach($name in $before.Keys){Assert ($before[$name] -eq $after[$name]) "File changed: $name"}}
function MetadataHashes {
    $map=@{};if(Test-Path -LiteralPath $data){Get-ChildItem -LiteralPath $data -Recurse -File | Where-Object {$_.Extension -eq '.json' -and $_.DirectoryName -eq $data -or $_.Name -eq 'session-cookies.bin' -or $_.FullName.Contains('\Avatars\')} | ForEach-Object {$map[[IO.Path]::GetRelativePath($data,$_.FullName)]=(Get-FileHash -LiteralPath $_.FullName).Hash}}
    return $map
}
function UninstallPath {
    $command=(Get-ItemProperty -LiteralPath $key).UninstallString
    if($command -match '^"([^"]+\.exe)"'){$path=$Matches[1]}elseif($command -match '^(.+?\.exe)(?:\s|$)'){$path=$Matches[1]}else{throw 'Unexpected uninstall registration'}
    Assert (Test-Path -LiteralPath $path) 'Registered uninstaller missing';return $path
}
function Registration {
    $entry=Get-ItemProperty -LiteralPath $key
    Assert ($entry.'Inno Setup: App Path'.TrimEnd('\') -eq $target.TrimEnd('\')) 'Install path changed'
    foreach($file in @($desktop,$startMenu)){Assert (Test-Path -LiteralPath $file) 'Expected test shortcut missing'}
    return (UninstallPath)
}
function Smoke([string]$name,[string]$mode) {
    $destination=Join-Path $ChecksDirectory ('harness-'+$name)
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Copy-Item -Path (Join-Path $root 'tests/SessionSmoke/bin/Release/net8.0-windows10.0.17763.0/*') -Destination $destination -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $target '百川汇.dll') -Destination (Join-Path $destination '百川汇.dll') -Force
    $output=Join-Path $ChecksDirectory ($name+'.stdout.log');$errors=Join-Path $ChecksDirectory ($name+'.stderr.log')
    $p=Start-Process -FilePath $dotnet -ArgumentList @(('"'+(Join-Path $destination 'SessionSmoke.dll')+'"'),$mode,('"'+$data+'"')) -WindowStyle Hidden -RedirectStandardOutput $output -RedirectStandardError $errors -PassThru
    Assert ($p.WaitForExit(90000)) 'Installed-DLL session harness did not finish'
    if($p.ExitCode -ne 0){Get-Content -LiteralPath $errors;throw 'Installed-DLL session check failed'}
    Get-Content -LiteralPath $output
    # Never kill browser processes. Allow this fixture's own WebView2 processes to flush and exit.
    WaitUntil { @(Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'" | Where-Object {$_.CommandLine -and $_.CommandLine.Contains($data)}).Count -eq 0 } 30
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
public static class UpdaterInstallerUi {
 private delegate bool Callback(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] private static extern bool EnumWindows(Callback cb,IntPtr l);
 [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
 public static IntPtr[] Windows(int id){var a=new List<IntPtr>();EnumWindows((h,l)=>{uint p;GetWindowThreadProcessId(h,out p);if(p==id&&IsWindowVisible(h))a.Add(h);return true;},IntPtr.Zero);return a.ToArray();}
}
'@
function Click($control){Assert ([UpdaterInstallerUi]::PostMessage([IntPtr]$control.Current.NativeWindowHandle,0xF5,[IntPtr]::Zero,[IntPtr]::Zero)) 'Cannot click installer button'}
function DriveInstaller([bool]$cancel) {
    $deadline=(Get-Date).AddSeconds(90);$acted=$false;$finished=$false
    do {
        $setup=Get-Process | Where-Object {$_.ProcessName -like 'Baichuan-Store-Workbench-0.2.1-win-x64-Setup.tmp' -and $_.MainWindowHandle -ne 0} | Select-Object -First 1
        if(-not $setup){Start-Sleep -Milliseconds 100;continue}
        foreach($handle in [UpdaterInstallerUi]::Windows($setup.Id)) {
            $dialog=[Windows.Automation.AutomationElement]::FromHandle($handle)
            $buttons=@($dialog.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) | Where-Object {$_.Current.ClassName -match 'Button$' -and $_.Current.IsEnabled -and -not $_.Current.IsOffscreen})
            $yes=$buttons | Where-Object {$_.Current.Name -match '^是|Yes'} | Select-Object -First 1
            if($yes){Click $yes;continue}
            $install=$buttons | Where-Object {$_.Current.Name -match '^安装\(|^安装$|^Install'} | Select-Object -First 1
            if($cancel -and $install){$button=$buttons | Where-Object {$_.Current.Name -match '^取消|Cancel'} | Select-Object -First 1;Click $button;$acted=$true;continue}
            $finish=$buttons | Where-Object {$_.Current.Name -match '^完成|Finish'} | Select-Object -First 1
            if($finish){Click $finish;$finished=$true;break}
            if(-not $cancel -and $install){Click $install;$acted=$true;continue}
            $next=$buttons | Where-Object {$_.Current.Name -match '^下一步|Next'} | Select-Object -First 1
            if($next){Click $next}
        }
        if($cancel -and $acted){Start-Sleep -Milliseconds 200;if($setup.HasExited){$finished=$true}}
        Start-Sleep -Milliseconds 150
    } until($finished -or (Get-Date) -gt $deadline)
    Assert $finished 'Interactive test installer did not complete/cancel'
}
function Handoff([string]$name,[bool]$commit,[bool]$cancelInstaller=$false,[bool]$tamper=$false) {
    $controller=Join-Path $ChecksDirectory ($name+'-'+[Guid]::NewGuid().ToString('N'));New-Item -ItemType Directory -Path $controller -Force | Out-Null
    $inputFile=Join-Path $controller 'input.json'
    @{Installer=$script:nextInstaller;InstallDirectory=$target;RegistryPath=$registry;HostOverlay=$script:overlay;ControllerDirectory=$controller;Commit=$commit} | ConvertTo-Json | Set-Content -LiteralPath $inputFile -Encoding utf8
    $p=Start-Process -FilePath $dotnet -ArgumentList @(('"'+(Join-Path $root 'tests/UpdaterChecks/bin/Release/net8.0-windows10.0.17763.0/UpdaterChecks.dll')+'"'),'handoff',('"'+$inputFile+'"')) -WindowStyle Hidden -RedirectStandardOutput (Join-Path $controller 'parent.stdout.log') -RedirectStandardError (Join-Path $controller 'parent.stderr.log') -PassThru
    WaitUntil { (Test-Path -LiteralPath (Join-Path $controller 'parent-ready.json')) -or $p.HasExited } 30
    if($p.HasExited){Get-Content (Join-Path $controller 'parent.stderr.log');throw 'Handoff parent exited before helper ready'}
    $ready=Get-Content (Join-Path $controller 'parent-ready.json') -Raw | ConvertFrom-Json
    Start-Sleep -Milliseconds 400
    Assert ((Get-Item -LiteralPath (Join-Path $target '百川汇.exe')).VersionInfo.ProductVersion -eq '0.2.0') 'Installer started before parent exited'
    Assert (@(Get-Process | Where-Object {$_.ProcessName -like 'Baichuan-Store-Workbench-0.2.1-win-x64-Setup*'}).Count -eq 0) 'Installer appeared while parent process was alive'
    if($tamper) {
        $job=Get-Content -LiteralPath (Join-Path $ready.jobDirectory 'job.json') -Raw -Encoding utf8 | ConvertFrom-Json
        $stream=[IO.File]::Open($job.Installer,[IO.FileMode]::Open,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try {$stream.WriteByte(0)}finally{$stream.Dispose()}
    }
    [IO.File]::WriteAllText((Join-Path $controller 'parent-stop'),'stop')
    Assert ($p.WaitForExit(15000) -and $p.ExitCode -eq 0) 'Handoff parent failed to exit normally'
    if($commit -and -not $tamper){DriveInstaller $cancelInstaller}
    $result=Join-Path $ready.jobDirectory 'result.json'
    WaitUntil { Test-Path -LiteralPath $result } 60
    $status=Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
    if($tamper){Assert ($status.Code -eq 'checksum.changed') 'Post-exit installer rehash did not stop a modified package'}
    elseif(-not $commit){Assert ($status.Code -in @('update.cancelled','update.not_committed')) 'Uncommitted handoff started an installer'}
    elseif($cancelInstaller){Assert ($status.Code -eq 'install.cancelled_or_failed') 'Cancelled installer was not reported'}
    else{Assert ($status.Code -eq 'install.completed') "Upgrade helper failed: $($status.Code)"}
    $hostProcess=Get-Process -Id $ready.hostProcessId -ErrorAction SilentlyContinue
    if($hostProcess -and -not $hostProcess.HasExited){Assert ($hostProcess.WaitForExit(10000)) 'Test helper did not exit'}
}
try {
    if($ResetFixture -and (Test-Path -LiteralPath $key)) {
        $existing=(Get-ItemProperty -LiteralPath $key).'Inno Setup: App Path'
        Assert ([IO.Path]::GetFullPath($existing).TrimEnd('\') -eq [IO.Path]::GetFullPath($target).TrimEnd('\')) 'Refusing to reset a test identity installed outside this exact fixture directory'
        $oldUninstall=UninstallPath
        $reset=Start-Process -FilePath $oldUninstall -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -Wait -PassThru
        Assert ($reset.ExitCode -eq 0) 'Could not reset the prior test fixture'
        WaitUntil { -not (Test-Path -LiteralPath $key) -and -not (Test-Path -LiteralPath $oldUninstall) } 30
        if(Test-Path -LiteralPath $target){Assert (@(Get-ChildItem -LiteralPath $target -Force).Count -eq 0) 'Test fixture directory contains unexpected files';Remove-Item -LiteralPath $target}
    }
    foreach($path in @($key,$desktop,$startMenu,$target)){Assert (-not (Test-Path -LiteralPath $path)) "A test installation already exists; preserve it and inspect: $path"}
    $productionKey='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{9B1CA8E5-0D58-48A1-A129-6AA866167C74}_is1'
    $beforeProduction=if(Test-Path -LiteralPath $productionKey){Get-ItemProperty -LiteralPath $productionKey | ConvertTo-Json -Compress}else{'absent'}
    if(-not $SkipBuild) {
        $stage=Join-Path $ChecksDirectory 'source';New-Item -ItemType Directory -Path $stage -Force | Out-Null
        & robocopy (Join-Path $root 'src/StoreWorkbench') $stage /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
        if($LASTEXITCODE -gt 7){throw 'Source staging failed'}
        $sourceProject=Join-Path $stage 'StoreWorkbench.csproj'
        foreach($version in @('0.2.0','0.2.1')) {
            $output=Join-Path $ChecksDirectory $version;$payload=Join-Path $output 'app'
            & $dotnet publish $sourceProject -c Release -r win-x64 --self-contained true "-p:Version=$version" "-p:InformationalVersion=$version" -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=None -p:DebugSymbols=false -o $payload --ignore-failed-sources
            Assert ($LASTEXITCODE -eq 0) 'Fixture publish failed'
            $bytes=(Get-ChildItem -LiteralPath $payload -Recurse -File | Measure-Object Length -Sum).Sum
            & $compiler /Qp /DInstallerValidation /DLocalUpdaterValidation "/DAppVersion=$version" /DRuntime=win-x64 "/DSourceRoot=$root" "/DPublishDir=$payload" "/DReleaseDir=$output" "/DWebViewBootstrapper=$bootstrap" "/DPayloadBytes=$bytes" (Join-Path $root 'installer/baichuan-store-workbench.iss')
            Assert ($LASTEXITCODE -eq 0) 'Fixture installer compilation failed'
            Assert ((Get-Item -LiteralPath (Join-Path $payload '百川汇.exe')).VersionInfo.ProductVersion -ceq $version) 'Fixture app version mismatch'
        }
    }
    $baseInstaller=Join-Path $ChecksDirectory '0.2.0/Baichuan-Store-Workbench-0.2.0-win-x64-Setup.exe'
    $nextInstaller=Join-Path $ChecksDirectory '0.2.1/Baichuan-Store-Workbench-0.2.1-win-x64-Setup.exe'
    $scriptText=Get-Content -LiteralPath (Join-Path $root 'src/StoreWorkbench/Updates/UpdateHost.ps1') -Raw -Encoding utf8
    $scriptText=$scriptText.Replace('{9B1CA8E5-0D58-48A1-A129-6AA866167C74}',$identity)
    $tokens=$null;$errors=$null;$ast=[Management.Automation.Language.Parser]::ParseInput($scriptText,[ref]$tokens,[ref]$errors)
    Assert ($errors.Count -eq 0) 'Host script parser failed'
    $prompt=$ast.Find({param($n)$n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'OfferRecovery'},$true)
    Assert ($null -ne $prompt) 'Recovery prompt fixture seam missing'
    # Only isolate registry identity and suppress the optional recovery UI; keep all
    # hash/version/path/parent-wait/launch logic exactly as in the production host.
    $scriptText=$scriptText.Remove($prompt.Extent.StartOffset,$prompt.Extent.EndOffset-$prompt.Extent.StartOffset).Insert($prompt.Extent.StartOffset,'function OfferRecovery([bool]$CanReopen) { }')
    $overlay=Join-Path $ChecksDirectory 'TestUpdateHost.ps1';[IO.File]::WriteAllText($overlay,$scriptText,[Text.UTF8Encoding]::new($true))
    $p=Start-Process -FilePath $baseInstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',('/DIR="'+$target+'"'),'/TASKS=startmenuicon,desktopicon') -WindowStyle Hidden -Wait -PassThru
    Assert ($p.ExitCode -eq 0) 'Isolated base install failed'
    $originalUninstall=Registration
    Smoke 'before-upgrade' 'write'
    $shops=Get-Content -LiteralPath (Join-Path $data 'shops.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $details=@{};foreach($shop in $shops){$details[$shop.Id]=@{Notes='升级保留备注';Mark='常用'}}
    $details | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $data 'shop-details.json') -Encoding utf8
    New-Item -ItemType Directory -Path (Join-Path $data 'Avatars') -Force | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $data 'Avatars/sentinel.bin'),[byte[]](1,2,3,4,5))
    $beforeMetadata=MetadataHashes
    Pass 'isolated custom-directory old version installed; real WebView2 sessions and fixed shop IDs written'
    $beforeFiles=Hashes $target
    Handoff 'no-commit' $false
    SameHashes $beforeFiles (Hashes $target);SameHashes $beforeMetadata (MetadataHashes)
    Pass 'helper waits for parent; no commit/cancelled preparation cannot start installer'
    Handoff 'post-ready-tamper' $true $false $true
    SameHashes $beforeFiles (Hashes $target);SameHashes $beforeMetadata (MetadataHashes)
    Pass 'helper rehash after parent exit rejects a package modified after readiness without touching old installation'
    Handoff 'cancel-install' $true $true
    SameHashes $beforeFiles (Hashes $target);SameHashes $beforeMetadata (MetadataHashes)
    Smoke 'after-cancel' 'read'
    Pass 'cancel installation keeps original files and old session restore usable'
    Handoff 'successful-upgrade' $true
    Assert ((Get-Item -LiteralPath (Join-Path $target '百川汇.exe')).VersionInfo.ProductVersion -ceq '0.2.1') 'Upgrade did not replace app with the new version'
    Assert ((Registration) -ceq $originalUninstall) 'Upgrade changed the uninstall entry'
    SameHashes $beforeMetadata (MetadataHashes)
    Smoke 'after-upgrade' 'read'
    Pass 'real helper launches installer only after normal exit; custom path/shortcuts/uninstall retained; sessions restore across 0.2.0 to 0.2.1'
    $uninstaller=UninstallPath
    $p=Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -Wait -PassThru
    Assert ($p.ExitCode -eq 0) 'Test uninstall failed'
    WaitUntil { -not (Test-Path -LiteralPath $key) -and -not (Test-Path -LiteralPath $uninstaller) } 30
    SameHashes $beforeMetadata (MetadataHashes)
    Assert (-not (Test-Path -LiteralPath $desktop) -and -not (Test-Path -LiteralPath $startMenu)) 'Test shortcuts remained after uninstall'
    Pass 'upgraded uninstaller works and retains all fixture shop metadata, avatars and saved session files'
    $afterProduction=if(Test-Path -LiteralPath $productionKey){Get-ItemProperty -LiteralPath $productionKey | ConvertTo-Json -Compress}else{'absent'}
    Assert ($beforeProduction -ceq $afterProduction) 'Production installation registration changed'
    $report.production_identity_unchanged=$true;$report.verified=$true
} catch {$report.failure=$_.Exception.ToString();throw}
finally {$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $ChecksDirectory 'verification.json') -Encoding utf8}
