using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using StoreWorkbench;

internal static partial class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private static async Task VerifyShopTooltipsAsync(string directory, bool nativeHover = true)
    {
        var registry = new StoreRegistry(directory);
        var empty = registry.Add("无备注店铺", Platform.All[0]);
        var noted = registry.Add("有备注店铺", Platform.All[1]);
        var stored = new ShopMetadata(registry);
        stored.Set(noted.Id, "负责人：测试\n主营：厨具", "常用");
        var window = new MainWindow(registry, new ShopBrowserSessions(directory)) { Width = 1000, Height = 700 };
        window.Show();
        window.Activate();
        if (nativeHover) await PrepareForegroundInput(window);
        try
        {
            var list = (ListBox)window.FindName("ShopList");
            var metadata = (ShopMetadata)typeof(MainWindow).GetField("shopMetadata", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            foreach (var shop in new[] { empty, noted })
            {
                window.UpdateLayout();
                var row = Visuals<ListBoxItem>(list).Single(item => item.DataContext is Shop entry && entry.Id == shop.Id);
                var target = Visuals<StackPanel>(row).Single(panel => panel.ToolTip is not null);
                ToolTipService.SetInitialShowDelay(target, 100);
                if (nativeHover) SetCursorPos(5, 5);
                await Task.Delay(180);
                var point = target.PointToScreen(new Point(Math.Min(25, target.ActualWidth / 2), target.ActualHeight / 2));
                ToolTip? tip = null;
                if (!nativeHover)
                {
                    tip = (ToolTip)target.ToolTip;
                    tip.PlacementTarget = target;
                    tip.IsOpen = true;
                    await Until(() => tip.IsOpen && tip.IsVisible);
                }
                else
                {
                    if (!SetCursorPos((int)point.X, (int)point.Y)) throw new InvalidOperationException("Could not hover shop label.");
                    await Until(() =>
                    {
                        tip = PresentationSource.CurrentSources.OfType<PresentationSource>()
                            .Where(source => source.RootVisual is not null)
                            .SelectMany(source => Visuals<ToolTip>(source.RootVisual)).FirstOrDefault(candidate => candidate.IsOpen);
                        return tip is not null;
                    });
                }
                var text = Visuals<TextBlock>(tip!).FirstOrDefault(block => block.IsVisible && block.Text.Length > 0);
                if (text?.Text != metadata.Get(shop.Id).Hint)
                {
                    Screenshot(window, Path.Combine(directory, "empty-tooltip-repro.png"));
                    throw new InvalidOperationException($"Shop tooltip has no expected text: expected [{metadata.Get(shop.Id).Hint}], got [{text?.Text}].");
                }
                if (shop.Id == noted.Id)
                {
                    metadata.Set(shop.Id, "更新后的备注", "常用");
                    await Until(() => text.Text == "更新后的备注");
                    Screenshot(tip!, Path.Combine(directory, "shop-tooltip-fixed.png"));
                }
                tip!.IsOpen = false;
                Console.WriteLine($"PASS {(nativeHover ? "native hover" : "programmatic template")} tooltip: {shop.Name}, visible nonempty text and correct shop binding");
            }
            Console.WriteLine("PASS live note update while tooltip open, no login/browser data required");
        }
        finally
        {
            if (nativeHover) SetCursorPos(5, 5);
            if (window.IsLoaded)
            {
                var closed = new TaskCompletionSource();
                window.Closed += (_, _) => closed.TrySetResult();
                window.Close();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }
}
