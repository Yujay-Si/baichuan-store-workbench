# Probe the host using a temporary stock icon, independently of the application.
if (-not ('NotificationAreaCapability' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NotificationAreaCapability {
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
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex,string c,string t,uint style,int x,int y,int w,int h,IntPtr p,IntPtr m,IntPtr i,IntPtr v);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr LoadIcon(IntPtr i,IntPtr name);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    [DllImport("shell32.dll",EntryPoint="Shell_NotifyIconW",CharSet=CharSet.Unicode)] static extern bool Notify(uint action,ref Data data);
    public static bool Check() {
        var window=CreateWindowEx(0,"STATIC","Isolated notification capability probe",0,0,0,20,20,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if(window==IntPtr.Zero) throw new InvalidOperationException("Cannot create the notification capability probe window.");
        var data=new Data {Size=(uint)Marshal.SizeOf<Data>(),Window=window,Id=73,Flags=7,Callback=0x8047,Icon=LoadIcon(IntPtr.Zero,(IntPtr)32512),Tip="Notification capability probe",Info="",Title=""};
        bool added=false;
        try {added=Notify(0,ref data);if(!added)return false;data.Version=4;return Notify(4,ref data);}
        finally {if(added)Notify(2,ref data);DestroyWindow(window);}
    }
    public static bool CanActivateWindow() {
        var window=CreateWindowEx(0,"STATIC","Isolated native input capability probe",0xCF0000,20,20,120,80,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if(window==IntPtr.Zero) throw new InvalidOperationException("Cannot create the native input capability probe window.");
        try {
            ShowWindow(window,5);
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true") {keybd_event(0x12,0,0,UIntPtr.Zero);keybd_event(0x12,0,2,UIntPtr.Zero);}
            SetForegroundWindow(window);
            return GetForegroundWindow()==window;
        } finally {DestroyWindow(window);}
    }
}
'@
}
