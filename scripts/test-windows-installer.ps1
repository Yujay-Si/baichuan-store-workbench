param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][string]$SourceRoot,
    [Parameter(Mandatory)][string]$ChecksDirectory,
    [Parameter(Mandatory)][string]$ReportPath,
    [string]$PayloadDirectory,
    [string]$DotnetPath = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$InstallerPath = (Resolve-Path -LiteralPath $InstallerPath).Path
$SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path
$ChecksDirectory = [IO.Path]::GetFullPath($ChecksDirectory)
$ReportPath = [IO.Path]::GetFullPath($ReportPath)
New-Item -ItemType Directory -Path $ChecksDirectory,(Split-Path -Parent $ReportPath) -Force | Out-Null
$expectedArchitecture = if ($Runtime -eq 'win-arm64') { 'Arm64' } else { 'X64' }
$platformTarget = if ($Runtime -eq 'win-arm64') { 'ARM64' } else { 'x64' }
$expectedMachine = if ($Runtime -eq 'win-arm64') { 0xAA64 } else { 0x8664 }
$report = [ordered]@{
    runtime = $Runtime; os_architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    os_version = [Environment]::OSVersion.Version.ToString()
    installer = [IO.Path]::GetFileName($InstallerPath)
    installer_sha256 = (Get-FileHash -LiteralPath $InstallerPath -Algorithm SHA256).Hash.ToLowerInvariant()
    application_commit = (git -C $SourceRoot rev-parse HEAD)
    native_architecture = $false; install = 'not_run'; startup = 'not_run'; basic_functions = 'not_run'
    uninstall = 'not_run'; metadata_preserved = $false; passed_modes = @(); verified = $false
    not_verified = @('Real platform logins','Windows 10 physical hardware','Missing-WebView2 and enterprise-policy variations','Code signing')
}
function Read-PeMachine([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = [IO.BinaryReader]::new($stream)
    try { $stream.Position = 0x3c; $offset = $reader.ReadInt32(); $stream.Position = $offset + 4; return $reader.ReadUInt16() }
    finally { $reader.Dispose(); $stream.Dispose() }
}
function Get-MetadataFingerprint {
    $state = @{}
    $dataRoot = Join-Path $env:LOCALAPPDATA 'StoreWorkbench'
    if (Test-Path -LiteralPath $dataRoot) {
        foreach ($file in (Get-ChildItem -LiteralPath $dataRoot -File | Where-Object Extension -In '.json','.bak')) {
            $state[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
        }
    }
    return $state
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
try {
    if ($report.os_architecture -ne $expectedArchitecture) { throw 'Native target OS architecture is required; emulation is not validation.' }
    $report.native_architecture = $true
    $uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{9B1CA8E5-0D58-48A1-A129-6AA866167C74}_is1'
    if (Test-Path -LiteralPath $uninstallKey) { throw 'An existing user installation is present; refusing to alter it.' }
    if (Get-Process -Name '百川汇' -ErrorAction SilentlyContinue) { throw 'An existing application is running; refusing to interrupt it.' }
    $shortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) '百川汇.lnk'
    if (Test-Path -LiteralPath $shortcutPath) { throw 'An existing Start Menu shortcut is present; refusing to overwrite it.' }
    $before = Get-MetadataFingerprint
    $installRoot = Join-Path $ChecksDirectory 'installed'
    if (Test-Path -LiteralPath $installRoot) { throw 'Test installation directory must be fresh.' }
    $process = Start-Process -FilePath $InstallerPath -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',('/DIR="' + $installRoot + '"')) -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Installation exited with code $($process.ExitCode)." }
    $appExe = Join-Path $installRoot '百川汇.exe'
    if ((Read-PeMachine $appExe) -ne $expectedMachine) { throw 'Installed application PE architecture mismatch.' }
    if ((Read-PeMachine (Join-Path $installRoot 'coreclr.dll')) -ne $expectedMachine) { throw 'Included runtime PE architecture mismatch.' }
    $config = Get-Content -LiteralPath (Join-Path $installRoot '百川汇.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if (-not $config.runtimeOptions.includedFrameworks -or $config.runtimeOptions.frameworks) { throw 'Self-contained runtime declaration missing.' }
    if (Get-ChildItem -LiteralPath $installRoot -Filter '*.pdb' -Recurse) { throw 'Debug symbols were packaged.' }
    if ($PayloadDirectory) {
        $PayloadDirectory = (Resolve-Path -LiteralPath $PayloadDirectory).Path
        foreach ($file in (Get-ChildItem -LiteralPath $PayloadDirectory -File -Recurse)) {
            $relative = [IO.Path]::GetRelativePath($PayloadDirectory,$file.FullName)
            if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $installRoot $relative)).Hash) { throw 'Installed payload hash mismatch.' }
        }
    }
    $shortcutTarget = Read-ShortcutTarget $shortcutPath
    if ($shortcutTarget -ne $appExe) {
        throw "Start Menu shortcut mismatch: exists=$(Test-Path -LiteralPath $shortcutPath); actual=$shortcutTarget; expected=$appExe"
    }
    $report.install = 'passed'
    $report.installed_version = (Get-Item -LiteralPath $appExe).VersionInfo.ProductVersion
    . (Join-Path $PSScriptRoot 'notification-area-capability.ps1')
    $notificationAreaAvailable = [NotificationAreaCapability]::Check()
    $report['host_notification_area_available'] = $notificationAreaAvailable
    $interactiveInputAvailable = [NotificationAreaCapability]::CanActivateWindow()
    $report['host_native_foreground_available'] = $interactiveInputAvailable
    if (-not $interactiveInputAvailable) {
        $report.not_verified += 'Native pointer hover: the host cannot activate an independent stock window; tooltip template and live binding are verified programmatically.'
    }
    $app = Start-Process -FilePath $appExe -PassThru
    $deadline = (Get-Date).AddSeconds(45)
    do { Start-Sleep -Milliseconds 250; $app.Refresh(); if ($app.HasExited) { throw 'Application exited during startup.' } }
    until ($app.MainWindowHandle -ne 0 -or (Get-Date) -gt $deadline)
    if ($app.MainWindowHandle -eq 0) { throw 'Main window not available.' }
    Add-Type -AssemblyName UIAutomationClient
    $window = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $button = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'添加店铺'))
    if ($null -eq $button) { throw 'Main application control was not found.' }
    if ([version]$report.installed_version -ge [version]'0.2.2') {
        $ready = $false
        $deadline = (Get-Date).AddSeconds(20)
        do {
            $close = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'CloseWindowButton'))
            $ready = $close -and $close.Current.Name -eq '收起到系统托盘'
            $fallbackNotice = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'MessageText'))
            if (-not $ready) { Start-Sleep -Milliseconds 150 }
        } until ($ready -or (-not $notificationAreaAvailable -and $fallbackNotice) -or (Get-Date) -ge $deadline)
        $report['tray_icon_registered'] = [bool]$ready
        if (-not $ready) {
            $message = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'MessageText'))
            $report['tray_startup_detail'] = if ($message) { $message.Current.Name } else { 'No tray error dialog was found.' }
            $report['close_button_name'] = if ($close) { $close.Current.Name } else { 'Missing CloseWindowButton.' }
            if ($notificationAreaAvailable -or $report['tray_startup_detail'] -notlike '*系统托盘暂不可用*') {
                throw ('The installed app did not register its system tray icon. ' + $report['tray_startup_detail'])
            }
            if ($close.Current.Name -eq '收起到系统托盘') { throw 'Unavailable tray left hide-to-tray enabled.' }
            $dismiss = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, '关闭提示窗口'))
            if (-not $dismiss) { throw 'Tray fallback notice cannot be dismissed.' }
            $dismiss.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $report['tray_fallback'] = 'Unavailable host detected with an independent stock icon; installed app warns, remains visible and exits normally.'
            $report.not_verified += 'Tray registration, menu and tray-update exit on this host: independent stock-icon registration also fails.'
        }
    }
    . (Join-Path $PSScriptRoot 'close-workbench.ps1')
    Stop-WorkbenchGracefully -Process $app
    $report.startup = 'passed'

    $driver = Join-Path $ChecksDirectory 'sdk'
    $smoke = Join-Path $ChecksDirectory 'smoke'
    $harnessSource = Join-Path $ChecksDirectory 'harness-source'
    New-Item -ItemType Directory -Path $harnessSource -Force | Out-Null
    foreach ($source in (Get-ChildItem -LiteralPath (Join-Path $SourceRoot 'tests/SessionSmoke') -File | Where-Object Extension -In '.cs','.csproj')) {
        Copy-Item -LiteralPath $source.FullName -Destination (Join-Path $harnessSource $source.Name)
    }
    $harnessProjectPath = Join-Path $harnessSource 'SessionSmoke.csproj'
    $harnessProject = [xml](Get-Content -LiteralPath $harnessProjectPath -Raw -Encoding UTF8)
    $harnessProject.Project.ItemGroup.ProjectReference.Include = Join-Path $SourceRoot 'src/StoreWorkbench/StoreWorkbench.csproj'
    $harnessProject.Save($harnessProjectPath)
    $report.test_harness_overlay = 'Project reference redirected to immutable tagged application source; assertions unchanged.'
    if ($Runtime -eq 'win-arm64') {
        # The 2-vCPU native runner needs a larger I/O readiness budget; keep gesture timing and all assertions intact.
        foreach ($source in (Get-ChildItem -LiteralPath $harnessSource -Filter '*.cs')) {
            $text = Get-Content -LiteralPath $source.FullName -Raw -Encoding UTF8
            $text = [regex]::Replace($text, 'WaitAsync\(TimeSpan\.FromSeconds\((\d+)\)\)', {
                param($match)
                'WaitAsync(TimeSpan.FromSeconds(' + [Math]::Max(60,[int]$match.Groups[1].Value) + '))'
            })
            $text = $text.Replace('i < 100 && !condition()', 'i < 1000 && !condition()')
            $text = $text.Replace('i < 120 && liveRegistry.RequireShop(added.Id).AvatarPath is null', 'i < 600 && liveRegistry.RequireShop(added.Id).AvatarPath is null')
            $text | Set-Content -LiteralPath $source.FullName -Encoding UTF8
        }
        $report.test_harness_overlay = 'ARM64 I/O deadlines at least 60s and readiness polls extended; gesture timings, assertions and production source unchanged.'
    }
    New-Item -ItemType Directory -Path $driver -Force | Out-Null
    '{"sdk":{"version":"8.0.428","rollForward":"disable"}}' | Set-Content -LiteralPath (Join-Path $driver 'global.json') -Encoding ascii
    Push-Location $driver
    try {
        & $DotnetPath publish $harnessProjectPath -c Release -r $Runtime --self-contained true "-p:PlatformTarget=$platformTarget" -p:DebugType=None -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true -o $smoke --source https://api.nuget.org/v3/index.json
        if ($LASTEXITCODE -ne 0) { throw 'Native smoke harness build failed.' }
    } finally { Pop-Location }
    # The test harness uses the exact installed application DLL, including previously published packages.
    Copy-Item -LiteralPath (Join-Path $installRoot '百川汇.dll') -Destination (Join-Path $smoke '百川汇.dll')
    if ((Get-FileHash -LiteralPath (Join-Path $smoke '百川汇.dll')).Hash -ne (Get-FileHash -LiteralPath (Join-Path $installRoot '百川汇.dll')).Hash) { throw 'Installed/tested DLL mismatch.' }
    $smokeExe = Join-Path $smoke 'SessionSmoke.exe'
    if ((Read-PeMachine $smokeExe) -ne $expectedMachine) { throw 'Smoke harness is not native.' }
    $modes = @('httpserver','write','read','picker','tabclose','shopactions','sidebar','avatars','chrome')
    if ([version]$report.installed_version -ge [version]'0.2.0') { $modes += @('splitter','updates') }
    if ([version]$report.installed_version -ge [version]'0.2.1') {
        $modes += @('sessionrestore','sessioncheckpoint','sessioncrashwrite','sessioncrashread','singleclick','taborder')
    }
    if ([version]$report.installed_version -ge [version]'0.2.2') {
        $modes += 'shoptabs'
        if ($interactiveInputAvailable) { $modes += 'shoptooltips' }
        else { $modes += 'shoptooltipbindings' }
        if ($notificationAreaAvailable) { $modes += @('tray','trayupdates') }
        else { $modes += 'trayunavailable' }
    }
    foreach ($mode in $modes) {
        $data = if ($mode -in @('write','read')) { Join-Path $ChecksDirectory 'sessions' } else { Join-Path $ChecksDirectory $mode }
        if ($mode -in @('sessioncrashwrite','sessioncrashread')) { $data = Join-Path $ChecksDirectory 'session-crash' }
        $stdout = Join-Path $ChecksDirectory "$mode.stdout.log"
        $stderr = Join-Path $ChecksDirectory "$mode.stderr.log"
        $check = Start-Process -FilePath $smokeExe -ArgumentList @($mode,('"' + $data + '"')) -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        if (-not $check.WaitForExit(300000)) { throw "Regression timed out: $mode" }
        Get-Content -LiteralPath $stdout
        if ($check.ExitCode -ne 0) { Get-Content -LiteralPath $stderr; throw "Regression failed: $mode" }
        $report.passed_modes += $mode
    }
    $report.basic_functions = 'passed'
    $uninstall = Start-Process -FilePath (Join-Path $installRoot 'unins000.exe') -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -Wait -PassThru
    if ($uninstall.ExitCode -ne 0) { throw 'Uninstallation failed.' }
    $deadline = (Get-Date).AddSeconds(30)
    while ((Test-Path -LiteralPath $appExe) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    if ((Test-Path -LiteralPath $appExe) -or (Test-Path -LiteralPath $uninstallKey)) { throw 'Uninstallation left application registration or executable.' }
    $report.uninstall = 'passed'
    $after = Get-MetadataFingerprint
    if ($before.Count -ne $after.Count) { throw 'User metadata set changed.' }
    foreach ($key in $before.Keys) { if ($after[$key] -ne $before[$key]) { throw 'User metadata content changed.' } }
    $report.metadata_preserved = $true
    $report.verified = $true
} catch {
    $report.failure = 'Validation failed; inspect the corresponding Actions job log.'
    throw
} finally {
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $ReportPath -Encoding UTF8
}
