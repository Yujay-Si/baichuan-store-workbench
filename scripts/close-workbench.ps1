# Window.Close now means hide-to-tray. Deployment and installer checks must request a real exit.
function Stop-WorkbenchGracefully {
    param([Parameter(Mandatory)][System.Diagnostics.Process]$Process, [int]$TimeoutSeconds = 30)
    $ErrorActionPreference = 'Stop'
    $Process.Refresh()
    if ($Process.HasExited) { return }
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    if (-not ('WorkbenchExitNative' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WorkbenchExitNative {
    [DllImport("user32.dll", SetLastError=true)]
    public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
'@
    }
    # A native tray menu runs a modal message loop. Dismiss only this process's menu before
    # asking its existing activation listener to restore the main window.
    $menus = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty, '#32768'))
    foreach ($menu in $menus) {
        if ($menu.Current.ProcessId -eq $Process.Id) {
            [WorkbenchExitNative]::PostMessage([IntPtr]$menu.Current.NativeWindowHandle, 0x100, [IntPtr]27, [IntPtr]::Zero) | Out-Null
            [WorkbenchExitNative]::PostMessage([IntPtr]$menu.Current.NativeWindowHandle, 0x101, [IntPtr]27, [IntPtr]::Zero) | Out-Null
        }
    }
    $activationName = 'Local\BaichuanStoreWorkbench.Activate.' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $activation = $null
    try {
        if ([Threading.EventWaitHandle]::TryOpenExisting($activationName, [ref]$activation)) { $activation.Set() | Out-Null }
    } finally { if ($activation) { $activation.Dispose() } }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $window = $null
    do {
        $Process.Refresh()
        if ($Process.HasExited) { return }
        $candidates = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $Process.Id))
        foreach ($candidate in $candidates) {
            $mainMenu = $candidate.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'MainMenu'))
            if ($mainMenu -and -not $candidate.Current.IsOffscreen) { $window = $candidate; break }
        }
        if ($window) { break }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    if (-not $window) { throw 'Cannot restore the workbench window; no forced termination attempted.' }
    if (-not $window.Current.IsEnabled) { throw 'The workbench has an open dialog; close it before requesting a full exit.' }
    $menu = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.AndCondition]::new(
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::MenuItem),
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, '文件')))
    if (-not $menu) { throw 'The workbench File menu is unavailable.' }
    ([Windows.Automation.ExpandCollapsePattern]$menu.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
    $exit = $null
    foreach ($label in @('完全退出百川汇', '退出百川汇')) {
        $exit = $menu.FindFirst([Windows.Automation.TreeScope]::Descendants,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $label))
        if ($exit) { break }
    }
    if (-not $exit) { throw 'The workbench full-exit command is unavailable.' }
    ([Windows.Automation.InvokePattern]$exit.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
    if (-not $Process.WaitForExit($TimeoutSeconds * 1000)) { throw 'The workbench did not finish saving and exiting; no forced termination attempted.' }
}
