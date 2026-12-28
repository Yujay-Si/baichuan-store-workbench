using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace StoreWorkbench;

public static class BrowserContextMenu
{
    public sealed record BrowserCommand(string Name, int Id);

    public static void Dismiss(WebView2 view)
    {
        if (((FrameworkElement)view).ContextMenu is not { } menu)
            return;
        menu.IsOpen = false;
        // Popup close animations run later; finish before the browser HWND can be disposed.
        if (menu.Tag is Action complete)
            complete();
    }

    public static void Attach(WebView2 view, FrameworkElement resourceOwner, Action<string> reportError)
    {
        view.CoreWebView2.ContextMenuRequested += (_, args) =>
        {
            CoreWebView2Deferral? deferral = null;
            ContextMenu? menu = null;
            var finished = false;
            RoutedEventHandler? unloaded = null;
            DependencyPropertyChangedEventHandler? visibilityChanged = null;
            void Complete()
            {
                if (finished)
                    return;
                finished = true;
                if (unloaded is not null)
                    view.Unloaded -= unloaded;
                if (visibilityChanged is not null)
                    view.IsVisibleChanged -= visibilityChanged;
                if (menu is not null)
                    menu.Tag = null;
                if (ReferenceEquals(((FrameworkElement)view).ContextMenu, menu))
                    ((FrameworkElement)view).ContextMenu = null;
                // Dispose completes this WebView2 deferral; calling Complete as well completes it twice.
                try { deferral?.Dispose(); }
                catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
                { reportError($"浏览器菜单已关闭。{error.Message}"); }
                finally { deferral = null; }
            }
            try
            {
                Dismiss(view);
                menu = new ContextMenu
                {
                    Style = (Style)resourceOwner.FindResource("BrandContextMenu"),
                    PlacementTarget = view,
                    Placement = PlacementMode.RelativePoint
                };
                // WebView2 reports device pixels; WPF popup offsets are device-independent units.
                var transform = PresentationSource.FromVisual(view)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                var location = transform.Transform(new Point(args.Location.X, args.Location.Y));
                menu.HorizontalOffset = location.X;
                menu.VerticalOffset = location.Y;
                foreach (var source in args.MenuItems)
                    menu.Items.Add(Build(source));
                args.Handled = true;
                if (menu.Items.Count == 0)
                    return;
                deferral = args.GetDeferral();
                menu.Closed += (_, _) => Complete();
                menu.Tag = (Action)Complete;
                unloaded = (_, _) => Dismiss(view);
                visibilityChanged = (_, _) => { if (!view.IsVisible) Dismiss(view); };
                view.Unloaded += unloaded;
                view.IsVisibleChanged += visibilityChanged;
                ((FrameworkElement)view).ContextMenu = menu;
                menu.IsOpen = true;

                object Build(CoreWebView2ContextMenuItem source)
                {
                    if (source.Kind == CoreWebView2ContextMenuItemKind.Separator)
                        return new Separator { Style = (Style)resourceOwner.FindResource("BrandMenuSeparator") };
                    var item = new MenuItem
                    {
                        Header = source.Label.Replace("_", "__").Replace("&&", "\0").Replace("&", "_").Replace("\0", "&"),
                        Style = (Style)resourceOwner.FindResource("BrandMenuItem"),
                        IsEnabled = source.IsEnabled,
                        IsCheckable = source.Kind is CoreWebView2ContextMenuItemKind.CheckBox or CoreWebView2ContextMenuItemKind.Radio,
                        IsChecked = source.IsChecked,
                        InputGestureText = source.ShortcutKeyDescription,
                        Tag = new BrowserCommand(source.Name, source.CommandId)
                    };
                    if (source.Kind == CoreWebView2ContextMenuItemKind.Submenu)
                    {
                        foreach (var child in source.Children)
                            item.Items.Add(Build(child));
                    }
                    else
                    {
                        var commandId = source.CommandId;
                        item.Click += (_, e) =>
                        {
                            if (!ReferenceEquals(e.Source, item))
                                return;
                            e.Handled = true;
                            try { args.SelectedCommandId = commandId; }
                            catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
                            { reportError($"菜单操作未完成，请重试。{error.Message}"); }
                            finally { menu.IsOpen = false; }
                        };
                    }
                    return item;
                }
            }
            catch (Exception error)
            {
                // Preserve the browser's native menu if custom presentation cannot be created.
                args.Handled = false;
                if (menu is not null)
                    menu.IsOpen = false;
                Complete();
                reportError($"暂时无法显示自定义菜单，已使用浏览器菜单。{error.Message}");
            }
        };
    }
}
