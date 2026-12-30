# Isolated CI diagnostic: only creates/removes its own temporary stock tray icon.
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NotificationAreaProbe {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Data {
        public uint Size; public IntPtr Window; public uint Id, Flags, Callback; public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Title;
        public uint InfoFlags; public Guid Guid; public IntPtr Balloon;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string c,string t);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p,IntPtr a,string c,string t);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex,string c,string t,uint style,int x,int y,int w,int h,IntPtr p,IntPtr m,IntPtr i,IntPtr v);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr LoadIcon(IntPtr i,IntPtr name);
    [DllImport("shell32.dll",EntryPoint="Shell_NotifyIconW",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool Notify(uint action,ref Data data);
    public static void Run() {
        var shell=FindWindow("Shell_TrayWnd",null);
        Console.WriteLine("architecture="+RuntimeInformation.ProcessArchitecture+" shell="+shell+" notify="+FindWindowEx(shell,IntPtr.Zero,"TrayNotifyWnd",null));
        var window=CreateWindowEx(0,"STATIC","Isolated notification area diagnostic",0,0,0,20,20,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        try {
            foreach(var guid in new[]{false,true}) {
                var data=new Data {Size=(uint)Marshal.SizeOf<Data>(),Window=window,Id=71,Flags=7u|(guid?0x20u:0),Callback=0x8047,Icon=LoadIcon(IntPtr.Zero,(IntPtr)32512),Tip="Isolated tray diagnostic",Info="",Title="",Guid=Guid.NewGuid()};
                var added=Notify(0,ref data); var error=Marshal.GetLastWin32Error();
                Console.WriteLine("GUID="+guid+" size="+data.Size+" hwnd="+window+" icon="+data.Icon+" add="+added+" lastError="+error);
                if(added) {data.Version=4;Console.WriteLine("setVersion="+Notify(4,ref data));Notify(2,ref data);}
            }
        } finally {DestroyWindow(window);}
    }
}
'@
Get-Process explorer -ErrorAction SilentlyContinue | Select-Object Id,SessionId,Path | Format-List
if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) {
    Start-Process (Join-Path $env:WINDIR 'explorer.exe') -WindowStyle Hidden
}
foreach ($attempt in 1..3) {
    [NotificationAreaProbe]::Run()
    if ($attempt -lt 3) { Start-Sleep -Seconds 5 }
}
if ($env:GITHUB_ACTIONS -eq 'true') {
    # Hosted images can contain a stale Explorer notification host. Only reset this
    # disposable CI session, never a developer's or user's live desktop.
    $session = (Get-Process -Id $PID).SessionId
    Write-Output "CI process session=$session; restarting only its Explorer for recovery probe"
    Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session | Stop-Process -Force
    Start-Process (Join-Path $env:WINDIR 'explorer.exe') -WindowStyle Hidden
    Start-Sleep -Seconds 10
    [NotificationAreaProbe]::Run()
}
