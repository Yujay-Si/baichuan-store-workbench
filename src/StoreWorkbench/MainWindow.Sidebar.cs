using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace StoreWorkbench;

public partial class MainWindow
{
    public const string ShopDragFormat = "Baichuanhui.SidebarShop";
    private readonly SidebarLayout sidebarLayout;
    private readonly Dictionary<Guid, SidebarGroupView> sidebarGroups = [];
    private readonly DispatcherTimer holdTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly SidebarDragGesture dragGesture = new(SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
    private Shop? dragCandidate;
    private bool dragArmed;
    private bool draggingShop;
    private long ignoreSidebarClickUntil;
    private long lastAutoScroll;
    private DropMark? dropMark;
    private AdornerLayer? dropLayer;
    private const string SidebarDefaultHint = "单击打开 · 长按排序 · 右键管理";

    public sealed record ShopDragToken(MainWindow Owner, Guid ShopId);
    private sealed record SidebarTarget(Guid GroupId, Guid? Peer, bool After, UIElement Visual, bool GroupHeader);

    private sealed class SidebarGroupView(Guid id, string name)
    {
        public Guid Id { get; } = id;
        public string Name { get; } = name;
        public bool IsExpanded { get; set; } = true;
    }

    private sealed class SidebarGroupDescription(Func<Shop, SidebarGroupView> resolve) : GroupDescription
    {
        public override object GroupNameFromItem(object item, int level, CultureInfo culture) => resolve((Shop)item);
    }

    private void InitializeSidebar()
    {
        holdTimer.Tick += (_, _) =>
        {
            holdTimer.Stop();
            if (dragCandidate is not null && Mouse.LeftButton == MouseButtonState.Pressed)
            {
                dragArmed = true;
                ShopList.Cursor = Cursors.SizeAll;
                SidebarHint.Text = "移动鼠标开始拖动，按 Esc 取消";
            }
        };
        if (sidebarLayout.LoadWarning is { } warning)
            Loaded += (_, _) => NoticeDialog.Show(this, warning, "百川汇 · 店铺布局", warning: true);
    }

    private void SetSidebarItems(Shop[] shown, bool filtered)
    {
        if (sidebarLayout.Groups.Count == 0)
        {
            ShopList.ItemsSource = shown;
            return;
        }
        foreach (var group in sidebarLayout.AllGroups)
        {
            if (!sidebarGroups.TryGetValue(group.Id, out var old) || old.Name != group.Name)
                sidebarGroups[group.Id] = new SidebarGroupView(group.Id, group.Name) { IsExpanded = old?.IsExpanded ?? true };
        }
        var view = new ListCollectionView(shown);
        var description = new SidebarGroupDescription(shop => sidebarGroups[sidebarLayout.GroupId(shop.Id)]);
        var visibleIds = shown.Select(shop => sidebarLayout.GroupId(shop.Id)).ToHashSet();
        var occupiedIds = registry.Shops.Select(shop => sidebarLayout.GroupId(shop.Id)).ToHashSet();
        foreach (var group in sidebarLayout.AllGroups.Where(group => !filtered || visibleIds.Contains(group.Id) || !occupiedIds.Contains(group.Id)))
            description.GroupNames.Add(sidebarGroups[group.Id]);
        view.GroupDescriptions.Add(description);
        ShopList.ItemsSource = view;
    }

    private void SidebarContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var origin = (e.CursorLeft < 0 ? Keyboard.FocusedElement : e.OriginalSource) as DependencyObject;
        var row = Ancestor<ListBoxItem>(origin);
        var shop = row?.DataContext as Shop;
        var groupItem = Ancestor<GroupItem>(origin);
        var group = (groupItem?.DataContext as CollectionViewGroup)?.Name as SidebarGroupView;
        var menu = ShopList.ContextMenu;
        menu.Items.Clear();
        if (shop is not null)
        {
            ShopList.SelectedItem = shop;
            var current = registry.Shops.FirstOrDefault(item => item.Id == shop.Id);
            if (current is null) { e.Handled = true; return; }
            BuildShopMenu(menu, current);
        }
        else
        {
            menu.Items.Add(MenuAction("新建分组", CreateSidebarGroup));
            if (group is { Id: var id } && id != Guid.Empty)
            {
                var targetId = group.Id;
                menu.Items.Add(MenuAction("重命名分组", () => RenameSidebarGroup(targetId)));
                menu.Items.Add(MenuAction("移除分组", () => RemoveSidebarGroup(targetId)));
            }
            Separator(menu);
            AddRecentlyDeleted(menu);
        }
    }

    private MenuItem MenuAction(string title, Action? action)
    {
        var item = new MenuItem { Header = title, Style = (Style)FindResource("BrandMenuItem") };
        if (action is not null)
            item.Click += (_, e) => { e.Handled = true; action(); };
        return item;
    }

    private void CreateSidebarGroup()
    {
        var dialog = new NamePromptDialog("新建分组", "", name => sidebarLayout.ValidateGroupName(name)) { Owner = this };
        if (dialog.ShowDialog() == true)
            ChangeSidebar(() => sidebarLayout.CreateGroup(dialog.Value));
    }

    private void RenameSidebarGroup(Guid id)
    {
        var group = sidebarLayout.Groups.FirstOrDefault(item => item.Id == id);
        if (group is null)
            return;
        var dialog = new NamePromptDialog("重命名分组", group.Name, name => sidebarLayout.ValidateGroupName(name, id)) { Owner = this };
        if (dialog.ShowDialog() == true)
            ChangeSidebar(() => sidebarLayout.RenameGroup(id, dialog.Value));
    }

    private void RemoveSidebarGroup(Guid id)
    {
        var group = sidebarLayout.Groups.FirstOrDefault(item => item.Id == id);
        if (group is not null && NoticeDialog.Confirm(this,
                $"移除分组「{group.Name}」？\n\n其中的店铺会回到“未分组”，店铺资料、已打开页面和登录状态都会保留。", "百川汇 · 移除分组"))
            ChangeSidebar(() => sidebarLayout.RemoveGroup(id));
    }

    private void ChangeSidebar(Action change, Guid? select = null)
    {
        try
        {
            change();
            RefreshShopList();
            if (select is { } id)
                ShopList.SelectedItem = ShopList.Items.OfType<Shop>().FirstOrDefault(shop => shop.Id == id);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            NoticeDialog.Show(this, $"店铺布局未保存，已保留原来的顺序和分组。\n\n{error.Message}", "百川汇 · 保存布局", warning: true);
        }
    }

    private void SidebarMouseDown(object sender, MouseButtonEventArgs e)
    {
        ResetDragCandidate();
        if (e.ClickCount != 1 || Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not Shop shop)
            return;
        if (closingShops.Contains(shop.Id)) return;
        dragCandidate = shop;
        dragGesture.Begin(e.GetPosition(ShopList), Environment.TickCount64);
        holdTimer.Start();
    }

    private void SidebarMouseMove(object sender, MouseEventArgs e)
    {
        if (dragCandidate is null || draggingShop)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        { ResetDragCandidate(); return; }
        if (!dragGesture.ShouldStart(e.GetPosition(ShopList), e.LeftButton == MouseButtonState.Pressed, Environment.TickCount64))
        {
            if (!dragGesture.Active) ResetDragCandidate();
            return;
        }
        var id = dragCandidate.Id;
        holdTimer.Stop();
        dragGesture.Reset();
        draggingShop = true;
        try
        {
            var data = new DataObject(ShopDragFormat, new ShopDragToken(this, id));
            DragDrop.DoDragDrop(ShopList, data, DragDropEffects.Move);
        }
        finally
        {
            ignoreSidebarClickUntil = Environment.TickCount64 + 350;
            draggingShop = false;
            ResetDragCandidate();
            ClearDropMark();
        }
    }

    private async void SidebarMouseUp(object sender, MouseButtonEventArgs e)
    {
        var shop = dragCandidate;
        // Open on release so a press intended for dragging or a right-click never switches the backend.
        var open = e.ChangedButton == MouseButton.Left && !draggingShop && !dragArmed && dragGesture.Active
            && Environment.TickCount64 >= ignoreSidebarClickUntil && shop is not null
            && Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is Shop released
            && released.Id == shop.Id;
        if (!draggingShop)
            ResetDragCandidate();
        if (open)
        {
            ShopList.SelectedItem = shop;
            await OpenShopAsync(shop!);
        }
    }

    private void SidebarMouseLeave(object sender, MouseEventArgs e)
    {
        if (!draggingShop && !dragArmed)
            ResetDragCandidate();
    }

    private void ResetDragCandidate()
    {
        holdTimer.Stop();
        dragGesture.Reset();
        dragCandidate = null;
        dragArmed = false;
        if (ShopList is not null)
            ShopList.Cursor = null;
        if (SidebarHint is not null)
            SidebarHint.Text = SidebarDefaultHint;
    }

    private ShopDragToken? DragToken(DragEventArgs e) => e.Data.GetDataPresent(ShopDragFormat, autoConvert: false)
        && e.Data.GetData(ShopDragFormat, autoConvert: false) is ShopDragToken token
        && ReferenceEquals(token.Owner, this) && !closingShops.Contains(token.ShopId) && registry.Shops.Any(shop => shop.Id == token.ShopId) ? token : null;

    private SidebarTarget DropTarget(Point point, Guid sourceId)
    {
        var hit = ShopList.InputHitTest(point) as DependencyObject;
        if (Ancestor<ListBoxItem>(hit) is { DataContext: Shop shop } row)
            return new(sidebarLayout.GroupId(shop.Id), shop.Id, ShopList.TranslatePoint(point, row).Y >= row.ActualHeight / 2, row, false);
        if (Ancestor<GroupItem>(hit) is { DataContext: CollectionViewGroup { Name: SidebarGroupView group } } groupItem)
        {
            var header = (UIElement)groupItem.Template.FindName("GroupToggle", groupItem);
            return new(group.Id, null, false, header, true);
        }
        return new(sidebarLayout.GroupId(sourceId), null, false, ShopList, true);
    }

    private void SidebarDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (DragToken(e) is not { } token)
        { ClearDropMark(); return; }
        var point = e.GetPosition(ShopList);
        if (Environment.TickCount64 - lastAutoScroll > 65 && Descendant<ScrollViewer>(ShopList) is { } scroll)
        {
            if (point.Y < 28) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 18);
            else if (point.Y > ShopList.ActualHeight - 28) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 18);
            lastAutoScroll = Environment.TickCount64;
        }
        var target = DropTarget(point, token.ShopId);
        if (target.Peer == token.ShopId)
        { ClearDropMark(); return; }
        e.Effects = DragDropEffects.Move;
        ClearDropMark();
        if (AdornerLayer.GetAdornerLayer(target.Visual) is { } layer)
        {
            dropLayer = layer;
            dropMark = new DropMark(target.Visual, target.After, target.GroupHeader);
            layer.Add(dropMark);
        }
        var groupName = sidebarLayout.AllGroups.Single(group => group.Id == target.GroupId).Name;
        SidebarHint.Text = target.Peer is { } peer
            ? $"放在「{registry.Shops.Single(shop => shop.Id == peer).Name}」{(target.After ? "之后" : "之前")}"
            : $"移至「{groupName}」末尾";
    }

    private void SidebarDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DragToken(e) is not { } token)
        { e.Effects = DragDropEffects.None; return; }
        var target = DropTarget(e.GetPosition(ShopList), token.ShopId);
        ClearDropMark();
        if (sidebarGroups.TryGetValue(target.GroupId, out var group))
            group.IsExpanded = true;
        ChangeSidebar(() => sidebarLayout.MoveShop(token.ShopId, target.GroupId, target.Peer, target.After), token.ShopId);
        SidebarHint.Text = SidebarDefaultHint;
        e.Effects = DragDropEffects.Move;
    }

    private void SidebarDragLeave(object sender, DragEventArgs e)
    {
        ClearDropMark();
        SidebarHint.Text = SidebarDefaultHint;
    }

    private void ClearDropMark()
    {
        if (dropMark is not null)
            dropLayer?.Remove(dropMark);
        dropMark = null;
        dropLayer = null;
    }

    private static T? Ancestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T value)
                return value;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result) return result;
            if (Descendant<T>(child) is { } found) return found;
        }
        return null;
    }

    private sealed class DropMark(UIElement target, bool after, bool box) : Adorner(target)
    {
        protected override void OnRender(DrawingContext drawingContext)
        {
            IsHitTestVisible = false;
            var size = AdornedElement.RenderSize;
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(91, 75, 204)), 2.5);
            if (box)
                drawingContext.DrawRoundedRectangle(null, pen, new Rect(1, 1, Math.Max(1, size.Width - 2), Math.Max(1, size.Height - 2)), 7, 7);
            else
                drawingContext.DrawLine(pen, new Point(2, after ? size.Height : 0), new Point(Math.Max(2, size.Width - 2), after ? size.Height : 0));
        }
    }
}
