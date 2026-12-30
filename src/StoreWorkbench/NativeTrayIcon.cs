using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

namespace StoreWorkbench;

// Native Shell registration avoids adding a second UI framework or a third-party tray package.
internal sealed class NativeTrayIcon : IDisposable
{
    internal const int CallbackMessage = 0x8000 + 71;
    private const uint OpenCommand = 0xB001, ExitCommand = 0xB002;
    // Windows binds unsigned GUID icons to their executable path. Keep a stable identity per
    // install location so moving/reinstalling a portable copy cannot block its tray registration.
    private static readonly Guid ApplicationIconId = new(SHA256.HashData(Encoding.UTF8.GetBytes(
        "BaichuanStoreWorkbench.Tray|" + Path.GetFullPath(Environment.ProcessPath!).ToUpperInvariant()))[..16]);
    private readonly HwndSource source;
    private readonly Window owner;
    private readonly Action restore, exit;
    private readonly Action<Exception> reportFailure;
    private readonly DispatcherTimer retry;
    private readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private NotifyIconData data;
    private IntPtr icon;
    private bool registered, disposed;
    private ContextMenu? contextMenu;
    private Window? menuAnchor;
    private int retryCount;
    internal bool IsRegistered => registered && !disposed;

    internal NativeTrayIcon(Window owner, Action restore, Action exit, Action<Exception> reportFailure, Guid? iconId = null)
    {
        this.owner = owner; this.restore = restore; this.exit = exit; this.reportFailure = reportFailure;
        var handle = new WindowInteropHelper(owner).Handle;
        source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("窗口尚未准备好，无法创建托盘图标。");
        retry = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => RetryRegistration(), owner.Dispatcher);
        retry.Stop();
        try
        {
            icon = LoadBrandIcon();
            data = new NotifyIconData
            {
                Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = handle, Id = 1,
                Flags = 1 | 2 | 4 | 0x20 | 0x80, Callback = CallbackMessage, Icon = icon,
                Tip = "百川汇 · 多平台多店铺管理", Info = "", InfoTitle = "", Guid = iconId ?? ApplicationIconId,
            };
            source.AddHook(Hook);
            if (!Register()) throw new InvalidOperationException(
                $"无法向 Windows 注册百川汇托盘图标（{RuntimeInformation.ProcessArchitecture}，结构大小 {data.Size}）。");
        }
        catch { Dispose(); throw; }
    }

    private bool Register()
    {
        if (disposed) return false;
        if (!ShellNotifyIcon(0, ref data))
        {
            // Some Shell installations reject GUID registration for unsigned executables.
            // The standard window/id identity remains unique for the lifetime of this window.
            if ((data.Flags & 0x20) == 0) return false;
            data.Flags &= ~0x20u;
            if (!ShellNotifyIcon(0, ref data)) { data.Flags |= 0x20; return false; }
        }
        registered = true;
        data.Version = 4;
        if (!ShellNotifyIcon(4, ref data))
        {
            ShellNotifyIcon(2, ref data); registered = false;
            return false;
        }
        return true;
    }

    private void RetryRegistration()
    {
        if (disposed || Register()) { retry.Stop(); return; }
        if (++retryCount >= 5)
        {
            retry.Stop();
            reportFailure(new InvalidOperationException("Windows 通知区域暂时不可用，已重新打开主窗口，可从“文件”菜单完全退出。"));
        }
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (disposed) return IntPtr.Zero;
        if (message == taskbarCreated)
        {
            // Explorer has discarded its old icon table; recreate the same identity without restarting any pages.
            registered = false; retryCount = 0;
            if (!Register()) retry.Start();
        }
        else if (message == 0x111 && lParam == IntPtr.Zero
            && (unchecked((uint)wParam.ToInt64()) & 0xFFFF) is OpenCommand or ExitCommand)
        {
            // Keep standard menu commands available to Windows accessibility clients.
            handled = true;
            ExecuteCommand(unchecked((uint)wParam.ToInt64()) & 0xFFFF);
        }
        else if (message == CallbackMessage)
        {
            handled = true;
            var notification = unchecked((int)lParam.ToInt64()) & 0xFFFF;
            if (notification is 0x202 or 0x203 or 0x400 or 0x401) Queue(restore);
            else if (notification is 0x7B or 0x205) Queue(ShowMenu);
        }
        return IntPtr.Zero;
    }

    private void Queue(Action action) => source.Dispatcher.BeginInvoke(new Action(() =>
    {
        if (disposed) return;
        try { action(); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        { reportFailure(error); }
    }));

    private void ShowMenu()
    {
        if (disposed || contextMenu is { IsOpen: true }) return;
        // A modeless WPF popup keeps the UI dispatcher alive while the main window is hidden.
        // In particular activation, close and accessibility commands must not wait in a native menu loop.
        // A hidden main HWND cannot reliably own foreground/mouse capture. Use a tiny
        // transparent off-screen anchor for the menu's lifetime; the business window stays hidden.
        var anchor = new Window
        {
            Width = 1, Height = 1, Left = -32000, Top = -32000, Opacity = 0,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = true,
        };
        var menu = new ContextMenu
        {
            Style = (Style)owner.FindResource("BrandContextMenu"), Placement = PlacementMode.MousePoint,
            PlacementTarget = anchor,
        };
        var open = new MenuItem { Header = "打开百川汇", FontWeight = FontWeights.SemiBold };
        var quit = new MenuItem { Header = "完全退出" };
        open.Click += (_, _) => ExecuteCommand(OpenCommand);
        quit.Click += (_, _) => ExecuteCommand(ExitCommand);
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(quit);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(contextMenu, menu)) contextMenu = null;
            if (ReferenceEquals(menuAnchor, anchor)) menuAnchor = null;
            anchor.Close();
        };
        anchor.Closed += (_, _) => { if (menu.IsOpen) menu.IsOpen = false; };
        anchor.ContextMenu = menu;
        contextMenu = menu;
        menuAnchor = anchor;
        try
        {
            anchor.Show();
            SetForegroundWindow(new WindowInteropHelper(anchor).Handle);
            menu.IsOpen = true;
            menu.Focus();
        }
        catch { CloseMenu(); anchor.Close(); throw; }
    }

    internal void CloseMenu()
    {
        if (contextMenu is { } menu) menu.IsOpen = false;
        if (menuAnchor is { } anchor) { menuAnchor = null; anchor.Close(); }
    }

    private void ExecuteCommand(uint command)
    {
        CloseMenu();
        if (command == OpenCommand) Queue(restore);
        else if (command == ExitCommand) Queue(exit);
    }

    private static IntPtr LoadBrandIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/百川汇;component/Assets/Brand/StoreWorkbench.ico"))
            ?? throw new InvalidDataException("无法读取百川汇托盘图标。");
        using var stream = resource.Stream;
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1) throw new InvalidDataException("托盘图标格式不正确。");
        var count = reader.ReadUInt16();
        if (count is 0 or > 100) throw new InvalidDataException("托盘图标尺寸目录无效。");
        var entries = new List<(int Size, uint Length, uint Offset)>();
        for (var i = 0; i < count; i++)
        {
            var width = reader.ReadByte(); reader.ReadBytes(7);
            entries.Add((width == 0 ? 256 : width, reader.ReadUInt32(), reader.ReadUInt32()));
        }
        var entry = entries.OrderBy(candidate => Math.Abs(candidate.Size - 32)).First();
        if (entry.Offset > stream.Length || entry.Length == 0 || entry.Length > stream.Length - entry.Offset)
            throw new InvalidDataException("托盘图标内容无效。");
        stream.Position = entry.Offset;
        var bytes = reader.ReadBytes(checked((int)entry.Length));
        var handle = CreateIconFromResourceEx(bytes, (uint)bytes.Length, true, 0x30000, 32, 32, 0);
        return handle != IntPtr.Zero ? handle : throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建托盘图标。");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CloseMenu();
        retry.Stop();
        if (registered) { ShellNotifyIcon(2, ref data); registered = false; }
        source.RemoveHook(Hook);
        if (icon != IntPtr.Zero) { DestroyIcon(icon); icon = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        internal uint Size;
        internal IntPtr Window;
        internal uint Id, Flags, Callback;
        internal IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Tip;
        internal uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Info;
        internal uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string InfoTitle;
        internal uint InfoFlags;
        internal Guid Guid;
        internal IntPtr BalloonIcon;
    }
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateIconFromResourceEx(byte[] bytes, uint size, [MarshalAs(UnmanagedType.Bool)] bool icon, uint version, int width, int height, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr window);
}
