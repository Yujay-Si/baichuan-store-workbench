param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][string]$LegacyInstallerPath,
    [Parameter(Mandatory)][string]$FailureInstallerPath,
    [Parameter(Mandatory)][string]$ChecksDirectory
)
$ErrorActionPreference = 'Stop'
# Uses the real AppId and current-user shell folders. Never run against a user's desktop.
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This destructive install/uninstall matrix requires an ephemeral GitHub-hosted Windows runner.'
}
$ChecksDirectory = [IO.Path]::GetFullPath($ChecksDirectory)
New-Item -ItemType Directory -Path $ChecksDirectory -Force | Out-Null
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{9B1CA8E5-0D58-48A1-A129-6AA866167C74}_is1'
$data = Join-Path $env:LOCALAPPDATA 'StoreWorkbench'
$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) '百川汇.lnk'
$startLink = Join-Path ([Environment]::GetFolderPath('Programs')) '百川汇.lnk'
foreach ($path in @($key,$data,$desktopLink,$startLink)) {
    if (Test-Path -LiteralPath $path) { throw "Refusing to change pre-existing state: $path" }
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
using System.Collections.Generic;
public static class InstallerUi {
    private delegate bool Callback(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string text);
    [DllImport("user32.dll", EntryPoint="SendMessageW")] public static extern IntPtr SendMessageValue(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder text, int count);
    [DllImport("user32.dll", EntryPoint="SendMessageW", CharSet=CharSet.Unicode)] private static extern IntPtr ReadText(IntPtr h, uint m, IntPtr capacity, StringBuilder text);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern uint GetLongPathName(string path, StringBuilder result, int size);
    public static string LongPath(string path) { var text=new StringBuilder(32768); if(GetLongPathName(path,text,text.Capacity)==0) throw new System.ComponentModel.Win32Exception(); return text.ToString(); }
    public static string Text(IntPtr h) { var text=new StringBuilder(32768); ReadText(h,0xD,(IntPtr)text.Capacity,text); return text.ToString(); }
    public static IntPtr[] Windows(int process) {
        var windows=new List<IntPtr>();
        EnumWindows((h,l)=>{uint p; GetWindowThreadProcessId(h,out p); if(p==process && IsWindowVisible(h)) windows.Add(h); return true;},IntPtr.Zero);
        return windows.ToArray();
    }
}
'@
function ClickWizardControl($Control) {
    # Inno's TNewButton is exposed as a UIA Pane; use its native button message asynchronously.
    Assert ([InstallerUi]::PostMessage([IntPtr]$Control.Current.NativeWindowHandle,0xF5,[IntPtr]::Zero,[IntPtr]::Zero)) 'Cannot click wizard control'
}
function FindWizardWindows([int]$ProcessId) {
    foreach($handle in [InstallerUi]::Windows($ProcessId)) { [Windows.Automation.AutomationElement]::FromHandle($handle) }
}
$report = [ordered]@{ verified = $false; cases = @(); os = [Environment]::OSVersion.Version.ToString(); not_verified = @('Power loss','Disconnected network drives','Real merchant logins') }
function Assert($Condition,[string]$Message) { if (-not $Condition) { throw $Message } }
function Record([string]$Name) { $report.cases += $Name; Write-Output "PASS $Name" }
function Fingerprint([string]$Root) {
    $result=@{}
    if (Test-Path -LiteralPath $Root) {
        Get-ChildItem -LiteralPath $Root -Recurse -File | ForEach-Object {
            $result[[IO.Path]::GetRelativePath($Root,$_.FullName)] = (Get-FileHash -LiteralPath $_.FullName).Hash
        }
    }
    return $result
}
function EqualState($Before,$After,[string]$Name) {
    Assert ($Before.Count -eq $After.Count) "$Name file set changed"
    foreach ($entry in $Before.Keys) { Assert ($Before[$entry] -eq $After[$entry]) "$Name content changed: $entry" }
}
function AssertData { EqualState $script:dataBefore (Fingerprint $data) 'user data' }
function RunSetup([string]$Setup,[string]$Name,[string[]]$Extra=@(),[bool]$Success=$true) {
    $log=Join-Path $ChecksDirectory "$Name.log"
    $arguments=@('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',('/LOG="'+$log+'"'))+$Extra
    $p=Start-Process -FilePath $Setup -ArgumentList $arguments -WindowStyle Hidden -PassThru
    if(-not $p.WaitForExit(120000)) { throw "Installer timed out ($Name); leave process and evidence intact." }
    if($Success) { Assert ($p.ExitCode -eq 0) "Installer failed: $Name, exit=$($p.ExitCode)" }
    else { Assert ($p.ExitCode -ne 0) "Expected installer failure: $Name" }
    AssertData
    return $log
}
function Read-ShortcutTarget([string]$Path) {
    # Read the actual Shell Link through IPersistFile/IShellLinkW instead of WSH's late-bound adapter.
    if (-not ('Baichuan.Release.ShortcutInspector' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
namespace Baichuan.Release {
    public static class ShortcutInspector {
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
        }
        public static string Read(string path) {
            object link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
            try {
                ((IPersistFile)link).Load(path, 0);
                var target = new StringBuilder(32768);
                ((IShellLinkW)link).GetPath(target, target.Capacity, IntPtr.Zero, 4);
                return target.ToString();
            } finally { Marshal.FinalReleaseComObject(link); }
        }
    }
}
'@
    }
    return [Baichuan.Release.ShortcutInspector]::Read($Path)
}
function GetRegisteredUninstaller {
    $command=(Get-ItemProperty -LiteralPath $key).UninstallString
    if($command -match '^"([^"]+\.exe)"') { $path=$Matches[1] }
    elseif($command -match '^(.+?\.exe)(?:\s|$)') { $path=$Matches[1] }
    else { throw "Cannot parse registered uninstaller: $command" }
    Assert (Test-Path -LiteralPath $path) "Registered uninstaller does not exist: $path"
    return [InstallerUi]::LongPath($path)
}
function CheckRegistration([string]$Root,[bool]$Desktop=$true) {
    $entry=Get-ItemProperty -LiteralPath $key
    Assert ($entry.'Inno Setup: App Path'.TrimEnd('\') -eq $Root.TrimEnd('\')) 'Registered install location mismatch'
    $uninstaller=GetRegisteredUninstaller
    Assert ([IO.Path]::GetDirectoryName($uninstaller).TrimEnd('\') -eq $Root.TrimEnd('\')) "Uninstall directory mismatch: actual=$uninstaller expected=$Root"
    Assert ([IO.Path]::GetFileName($uninstaller) -match '^unins\d+\.exe$') "Unexpected uninstall filename: $uninstaller"
    $shell=New-Object -ComObject WScript.Shell
    foreach($link in @($startLink)+$(if($Desktop){@($desktopLink)}else{@()})) {
        Assert (Test-Path -LiteralPath $link) "Missing shortcut $link"
        $target=Read-ShortcutTarget $link
        Assert ($target -eq (Join-Path $Root '百川汇.exe')) 'Shortcut target mismatch'
    }
    if(-not $Desktop) { Assert (-not (Test-Path -LiteralPath $desktopLink)) 'Unrequested desktop shortcut created' }
}
function StartAndClose([string]$Root) {
    $p=Start-Process -FilePath (Join-Path $Root '百川汇.exe') -PassThru
    $deadline=(Get-Date).AddSeconds(45)
    do { Start-Sleep -Milliseconds 250; $p.Refresh(); Assert (-not $p.HasExited) 'Installed app exited during startup' }
    until($p.MainWindowHandle -ne 0 -or (Get-Date) -gt $deadline)
    Assert ($p.MainWindowHandle -ne 0) 'Installed app main window missing'
    $ui=[Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
    $button=$ui.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'添加店铺'))
    Assert ($null -ne $button) 'Installed app main control missing'
    Assert ($p.CloseMainWindow() -and $p.WaitForExit(30000)) 'Installed app did not close normally'
    AssertData
}
function Uninstall([string]$Root,[string]$Name) {
    $uninstaller=GetRegisteredUninstaller
    $null=RunSetup $uninstaller $Name
    $deadline=(Get-Date).AddSeconds(30)
    while(((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $uninstaller)) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    Assert (-not (Test-Path -LiteralPath $key)) 'Uninstall registration left behind'
    Assert (-not (Test-Path -LiteralPath (Join-Path $Root '百川汇.exe'))) 'Application left after uninstall'
    Assert (-not (Test-Path -LiteralPath $uninstaller)) 'Uninstaller did not finish removing itself'
    Assert (-not (Test-Path -LiteralPath $desktopLink)) 'Desktop shortcut left after uninstall'
    Assert (-not (Test-Path -LiteralPath $startLink)) 'Start menu shortcut left after uninstall'
    AssertData
}
function WizardDirectory([string]$ExpectedDefault,[string]$Choose) {
    $p=Start-Process -FilePath $InstallerPath -ArgumentList @('/SP-','/NORESTART',('/LOG="'+(Join-Path $ChecksDirectory 'wizard.log')+'"')) -PassThru
    $deadline=(Get-Date).AddSeconds(60)
    $visited=$false
    $licenseVerified=$false
    do {
        Start-Sleep -Milliseconds 200; $p.Refresh()
        if($p.HasExited) { break }
        $uiProcess=$p
        if($uiProcess.MainWindowHandle -eq 0) {
            $uiProcess=Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" | ForEach-Object { Get-Process -Id $_.ProcessId } | Where-Object MainWindowHandle -NE 0 | Select-Object -First 1
        }
        if(-not $uiProcess -or $uiProcess.MainWindowHandle -eq 0) { continue }
        $root=[Windows.Automation.AutomationElement]::FromHandle($uiProcess.MainWindowHandle)
        $controls=$root.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)
        $buttons=@($controls | Where-Object { $_.Current.ClassName -match 'Button$' -and -not $_.Current.IsOffscreen })
        $browse=@($buttons | Where-Object { $_.Current.Name -match '浏览|Browse' })
        if($browse.Count -gt 0 -and -not $browse[0].Current.IsEnabled) { continue }
        if($browse.Count -gt 0 -and -not $visited) {
            $edit=@($controls | Where-Object { $_.Current.ClassName -match 'Edit$' -and -not $_.Current.IsOffscreen })[0]
            Assert ([InstallerUi]::Text([IntPtr]$edit.Current.NativeWindowHandle).TrimEnd('\') -eq $ExpectedDefault.TrimEnd('\')) 'Wizard default directory changed'
            Assert ($browse[0].Current.IsEnabled) 'Browse control disabled for fresh installation'
            [InstallerUi]::SendMessage([IntPtr]$edit.Current.NativeWindowHandle,0xC,[IntPtr]::Zero,$ChecksDirectory) | Out-Null
            ClickWizardControl $browse[0]
            Start-Sleep -Milliseconds 500
            $dialogs=@(FindWizardWindows $uiProcess.Id)
            $browseClosed=$false
            foreach($dialog in $dialogs) {
                if($dialog.Current.NativeWindowHandle -eq $root.Current.NativeWindowHandle) { continue }
                $folderControls=$dialog.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)
                $newFolder=$folderControls | Where-Object { $_.Current.ClassName -match 'Button$' -and $_.Current.Name -match '新建文件夹|New folder|Make New Folder' -and -not $_.Current.IsOffscreen } | Select-Object -First 1
                if(-not $newFolder) { continue }
                Assert $newFolder.Current.IsEnabled 'New folder button disabled for selected directory'
                ClickWizardControl $newFolder
                Start-Sleep -Milliseconds 300
                $browseEdit=$folderControls | Where-Object { $_.Current.ClassName -match 'PathEdit$' } | Select-Object -First 1
                $tree=$folderControls | Where-Object { $_.Current.ClassName -match 'FolderTreeView' } | Select-Object -First 1
                if($tree) {
                    # Commit the native tree's inline folder-name editor (TVM_ENDEDITLABELNOW).
                    [InstallerUi]::SendMessageValue([IntPtr]$tree.Current.NativeWindowHandle,0x1116,[IntPtr]::Zero,[IntPtr]::Zero) | Out-Null
                    Start-Sleep -Milliseconds 200
                }
                $created=[InstallerUi]::Text([IntPtr]$browseEdit.Current.NativeWindowHandle)
                Assert ([IO.Path]::GetDirectoryName($created).TrimEnd('\') -eq $ChecksDirectory.TrimEnd('\')) "New folder was not proposed under the selected parent directory: $created"
                $ok=$folderControls | Where-Object { $_.Current.ClassName -match 'Button$' -and $_.Current.Name -match '确定|OK' -and $_.Current.IsEnabled } | Select-Object -First 1
                Assert ($null -ne $ok) 'Folder selection confirmation button missing'
                ClickWizardControl $ok
                $selectionDeadline=(Get-Date).AddSeconds(5)
                do {
                    Start-Sleep -Milliseconds 100
                    $selected=[InstallerUi]::Text([IntPtr]$edit.Current.NativeWindowHandle)
                } until($selected.TrimEnd('\') -eq $created.TrimEnd('\') -or (Get-Date) -gt $selectionDeadline)
                Assert (Test-Path -LiteralPath $created -PathType Container) 'New folder was not created under the selected directory after confirmation'
                Assert ($selected.TrimEnd('\') -eq $created.TrimEnd('\')) "Created folder was not selected as install location: actual=$selected expected=$created"
                $browseClosed=$true
                Record 'browse: create a folder in selected directory and use it as the install location'
                break
            }
            Assert $browseClosed 'Browse folder dialog did not open and cancel normally'
            if($Choose) {
                [InstallerUi]::SendMessage([IntPtr]$edit.Current.NativeWindowHandle,0xC,[IntPtr]::Zero,$Choose) | Out-Null
                Assert ([InstallerUi]::Text([IntPtr]$edit.Current.NativeWindowHandle) -eq $Choose) 'Manual directory input was not accepted'
            }
            $visited=$true
        }
        $accept=@($controls | Where-Object { $_.Current.ClassName -match 'RadioButton$' -and $_.Current.Name -match '我接受|我同意|I accept' -and -not $_.Current.IsOffscreen })
        foreach($radio in $accept) {
            if(-not $licenseVerified) {
                Assert ([InstallerUi]::SendMessageValue([IntPtr]$radio.Current.NativeWindowHandle,0xF0,[IntPtr]::Zero,[IntPtr]::Zero).ToInt64() -eq 1) 'Agreement is not selected by default'
                $disagree=$controls | Where-Object { $_.Current.ClassName -match 'RadioButton$' -and $_.Current.Name -match '我不同意|I do not accept' -and -not $_.Current.IsOffscreen } | Select-Object -First 1
                Assert ($null -ne $disagree) 'Disagree option missing'
                ClickWizardControl $disagree
                Start-Sleep -Milliseconds 100
                $nextLicense=$buttons | Where-Object { $_.Current.Name -match '下一步|Next' } | Select-Object -First 1
                Assert (-not $nextLicense.Current.IsEnabled) 'Disagree must prevent proceeding'
                ClickWizardControl $radio
                Start-Sleep -Milliseconds 100
                Assert $nextLicense.Current.IsEnabled 'Agreement must enable Next'
                $licenseVerified=$true
                Record 'license: agreement selected by default; disagreement still prevents proceeding'
            }
            ClickWizardControl $radio
        }
        # Do not install from this UI probe; silent matrix below runs the complete payload.
        if($visited) {
            $cancel=@($buttons | Where-Object { $_.Current.Name -match '^取消|Cancel' })[0]
            ClickWizardControl $cancel
            Start-Sleep -Milliseconds 200
            $dialogs=@(FindWizardWindows $uiProcess.Id)
            foreach($dialog in $dialogs) {
                $yes=$dialog.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.ClassName -match 'Button$' -and $_.Current.Name -match '是|Yes' -and $_.Current.IsEnabled } | Select-Object -First 1
                if($yes) { ClickWizardControl $yes; break }
            }
            break
        }
        $next=$buttons | Where-Object { $_.Current.Name -match '下一步|Next' -and $_.Current.IsEnabled } | Select-Object -First 1
        if($next) { ClickWizardControl $next }
    } until((Get-Date) -gt $deadline)
    Assert $visited 'Select destination page with editable path and Browse button was not shown'
    Assert ($p.WaitForExit(10000)) 'Wizard probe did not cancel normally'
    Record 'wizard: editable default/custom path and enabled Browse control'
}
try {
    # Synthetic metadata and nested session files in a clean disposable Windows profile.
    New-Item -ItemType Directory -Path $data,(Join-Path $data 'Profiles/11111111111111111111111111111111/Default'),(Join-Path $data 'Avatars') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $data 'shops.json'),'[]')
    [IO.File]::WriteAllText((Join-Path $data 'sidebar-layout.json'),'{"Version":1,"Groups":[],"Order":[],"Membership":{}}')
    [IO.File]::WriteAllText((Join-Path $data 'shop-details.json'),'{"11111111-1111-1111-1111-111111111111":{"Notes":"保留备注","Mark":"常用"}}')
    [IO.File]::WriteAllText((Join-Path $data 'Profiles/11111111111111111111111111111111/Default/Cookies'),'synthetic cookie database sentinel')
    [IO.File]::WriteAllText((Join-Path $data 'Profiles/11111111111111111111111111111111/session-cookies.bin'),'synthetic encrypted session sentinel')
    [IO.File]::WriteAllText((Join-Path $data 'Avatars/sentinel.png'),'avatar sentinel')
    [IO.File]::WriteAllText((Join-Path $data 'workspace.lock'),'')
    $dataBefore=Fingerprint $data
    $default=Join-Path $env:LOCALAPPDATA 'Programs/BaichuanStoreWorkbench'
    WizardDirectory $default (Join-Path $ChecksDirectory '界面输入 空格/百川汇')
    $null=RunSetup $InstallerPath 'default-install' @('/TASKS=startmenuicon')
    CheckRegistration $default $false; StartAndClose $default; Record 'fresh default directory: install, startup, shortcut and uninstall registration'
    $null=RunSetup $InstallerPath 'default-reinstall'
    CheckRegistration $default $false; Record 'upgrade preserves previously disabled desktop shortcut'
    Uninstall $default 'default-uninstall'; Record 'default uninstall preserves all metadata, avatars and nested sessions'

    $custom=Join-Path $ChecksDirectory '自定义安装 目录/百川汇 App'
    $null=RunSetup $InstallerPath 'custom-install' @(('/DIR="'+$custom+'"'),'/TASKS=startmenuicon,desktopicon')
    CheckRegistration $custom; StartAndClose $custom; Record 'fresh Chinese/space path: install and startup'
    Uninstall $custom 'custom-uninstall'; Record 'Chinese/space path: uninstall and data preservation'

    # Install the unchanged published v0.1.0 in a custom path, then upgrade with a conflicting /DIR.
    $null=RunSetup $LegacyInstallerPath 'legacy-install' @(('/DIR="'+$custom+'"'),'/TASKS=desktopicon')
    CheckRegistration $custom; StartAndClose $custom
    $legacyUninstaller=GetRegisteredUninstaller
    $wrong=Join-Path $ChecksDirectory 'must-not-create-second-install'
    $null=RunSetup $InstallerPath 'upgrade' @(('/DIR="'+$wrong+'"'))
    Assert (-not (Test-Path -LiteralPath (Join-Path $wrong '百川汇.exe'))) 'Upgrade created a second application'
    CheckRegistration $custom
    Assert ((GetRegisteredUninstaller) -eq $legacyUninstaller) 'Upgrade replaced the existing uninstall entry with a second uninstaller'
    StartAndClose $custom; Record 'published v0.1.0 custom-dir upgrade retains original directory, both shortcuts and uninstall entry'
    $beforeFiles=Fingerprint $custom
    $beforeRegistry=Get-ItemProperty -LiteralPath $key | Select-Object * -ExcludeProperty PSPath,PSParentPath,PSChildName,PSDrive,PSProvider | ConvertTo-Json -Compress
    $beforeDesktop=(Get-FileHash -LiteralPath $desktopLink).Hash; $beforeStart=(Get-FileHash -LiteralPath $startLink).Hash
    $failureLog=RunSetup $FailureInstallerPath 'failed-upgrade' @() $false
    Assert ((Get-Content -LiteralPath $failureLog -Raw) -match 'Injected failure after replacing application DLL') 'The file replacement failure was not exercised'
    Assert ((Get-Content -LiteralPath $failureLog -Raw) -match 'Previous installation restored after failed upgrade') 'Rollback restoration did not run'
    EqualState $beforeFiles (Fingerprint $custom) 'old installation after failed upgrade'
    $afterRegistry=Get-ItemProperty -LiteralPath $key | Select-Object * -ExcludeProperty PSPath,PSParentPath,PSChildName,PSDrive,PSProvider | ConvertTo-Json -Compress
    Assert ($beforeRegistry -eq $afterRegistry) 'Uninstall registration changed after failed upgrade'
    Assert ($beforeDesktop -eq (Get-FileHash -LiteralPath $desktopLink).Hash -and $beforeStart -eq (Get-FileHash -LiteralPath $startLink).Hash) 'Shortcuts changed after failed upgrade'
    CheckRegistration $custom; StartAndClose $custom; Record 'injected file-copy failure restores old files, shortcuts, registry and startup'
    Uninstall $custom 'upgrade-uninstall'; Record 'upgraded app uninstall remains valid and preserves all user data'

    $blocked=Join-Path $ChecksDirectory 'blocked'; New-Item -ItemType Directory -Path $blocked -Force | Out-Null
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $acl=Get-Acl -LiteralPath $blocked
    $deny=[Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'Write,Delete','ContainerInherit,ObjectInherit','None','Deny')
    $acl.AddAccessRule($deny); Set-Acl -LiteralPath $blocked -AclObject $acl
    try { $null=RunSetup $InstallerPath 'permission-denied' @(('/DIR="'+$blocked+'\App"')) $false }
    finally { $acl.RemoveAccessRuleSpecific($deny); Set-Acl -LiteralPath $blocked -AclObject $acl }
    Assert (-not (Test-Path -LiteralPath $key)) 'Failed first install left registration'
    Record 'non-writable directory rejected before installation'
    foreach($invalid in @($data,(Join-Path $data 'child'),$env:LOCALAPPDATA,($env:SystemDrive+'\'),(Join-Path $ChecksDirectory 'bad|name'))) {
        $null=RunSetup $InstallerPath ('invalid-'+[Guid]::NewGuid().ToString('N')) @(('/DIR="'+$invalid+'"')) $false
    }
    Record 'invalid/root/data-overlap paths rejected without deleting data'
    # Create a small isolated volume; the normal payload cannot fit.
    $vhd=Join-Path $ChecksDirectory 'small.vhd'; $diskScript=Join-Path $ChecksDirectory 'diskpart.txt'
    @(('create vdisk file="'+$vhd+'" maximum=64 type=expandable'),('select vdisk file="'+$vhd+'"'),'attach vdisk','create partition primary','format fs=ntfs quick','assign letter=Z') | Set-Content -LiteralPath $diskScript -Encoding ascii
    $disk=Start-Process diskpart.exe -ArgumentList @('/s',('"'+$diskScript+'"')) -WindowStyle Hidden -Wait -PassThru
    Assert (Test-Path Z:\) 'Small test volume not mounted'
    try { $null=RunSetup $InstallerPath 'disk-space' @('/DIR="Z:\Baichuan"') $false }
    finally {
        @(('select vdisk file="'+$vhd+'"'),'detach vdisk') | Set-Content -LiteralPath $diskScript -Encoding ascii
        Start-Process diskpart.exe -ArgumentList @('/s',('"'+$diskScript+'"')) -WindowStyle Hidden -Wait | Out-Null
    }
    Record 'insufficient disk space rejected before installation'
    AssertData; $report.verified=$true
} catch { $report.failure=$_.Exception.Message; throw }
finally { $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $ChecksDirectory 'verification.json') -Encoding UTF8 }
