using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace StoreWorkbench;

public partial class MainWindow
{
    private const string PageDragFormat = "Baichuanhui.OpenPage";
    private TabItem? pageDragCandidate;
    private Point pageDragOrigin;
    private bool reorderingPages;
    private TabInsertionMark? tabInsertionMark;
    private AdornerLayer? tabInsertionLayer;

    private void PageTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        pageDragCandidate = null;
        // The close button keeps its own click behavior and must never begin a drag.
        if (savingExit || exitSaved || e.ClickCount != 1 || Ancestor<Button>(e.OriginalSource as DependencyObject) is not null)
            return;
        var tab = Ancestor<TabItem>(e.OriginalSource as DependencyObject);
        if (tab?.Tag is not Page page || page.Closed || tab.Visibility != Visibility.Visible
            || page.Shop.Id != ActivePage?.Shop.Id || closingShops.Contains(page.Shop.Id) || !Pages.Items.Contains(tab))
            return;
        pageDragCandidate = tab;
        pageDragOrigin = e.GetPosition(Pages);
    }

    private void PageTabMouseMove(object sender, MouseEventArgs e)
    {
        if (pageDragCandidate is not { } tab) return;
        if (e.LeftButton != MouseButtonState.Pressed || savingExit || exitSaved)
        { pageDragCandidate = null; return; }
        var point = e.GetPosition(Pages);
        if (Math.Abs(point.X - pageDragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(point.Y - pageDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        pageDragCandidate = null;
        try { DragDrop.DoDragDrop(Pages, new DataObject(PageDragFormat, tab), DragDropEffects.Move); }
        finally { ClearTabInsertion(); }
    }

    private void PageTabMouseUp(object sender, MouseButtonEventArgs e) => pageDragCandidate = null;

    private TabItem? DraggedPage(DragEventArgs e)
    {
        if (savingExit || exitSaved || (e.AllowedEffects & DragDropEffects.Move) == 0
            || !e.Data.GetDataPresent(PageDragFormat, autoConvert: false)
            || e.Data.GetData(PageDragFormat, autoConvert: false) is not TabItem tab
            || !Pages.Items.Contains(tab) || tab.Visibility != Visibility.Visible || tab.Tag is not Page page
            || page.Shop.Id != ActivePage?.Shop.Id || page.Closed || closingShops.Contains(page.Shop.Id))
            return null;
        return tab;
    }

    private (TabItem? Tab, bool After) PageDropTarget(Point point)
    {
        var tab = Ancestor<TabItem>(Pages.InputHitTest(point) as DependencyObject);
        return tab is not null && tab.Visibility == Visibility.Visible && Pages.Items.Contains(tab)
            ? (tab, Pages.TranslatePoint(point, tab).X >= tab.ActualWidth / 2)
            : (null, true);
    }

    private void PageTabDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        ClearTabInsertion();
        if (DraggedPage(e) is null) return;
        var target = PageDropTarget(e.GetPosition(Pages));
        var tab = target.Tab ?? Pages.Items.OfType<TabItem>().LastOrDefault(item => item.Visibility == Visibility.Visible);
        if (tab is null) return;
        e.Effects = DragDropEffects.Move;
        tabInsertionLayer = AdornerLayer.GetAdornerLayer(tab);
        if (tabInsertionLayer is not null)
        {
            tabInsertionMark = new TabInsertionMark(tab, target.Tab is null || target.After);
            tabInsertionLayer.Add(tabInsertionMark);
        }
    }

    private void PageTabDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        ClearTabInsertion();
        if (DraggedPage(e) is not { } source) return;
        var target = PageDropTarget(e.GetPosition(Pages));
        var from = Pages.Items.IndexOf(source);
        var lastVisible = Pages.Items.OfType<TabItem>().Last(item => item.Visibility == Visibility.Visible);
        var insert = target.Tab is null ? Pages.Items.IndexOf(lastVisible) + 1 : Pages.Items.IndexOf(target.Tab) + (target.After ? 1 : 0);
        if (from < insert) insert--;
        if (from != insert)
        {
            var selected = Pages.SelectedItem;
            reorderingPages = true;
            try
            {
                // Only reorder headers. WebView2 controls stay in BrowserHost with their original profiles and documents.
                Pages.Items.RemoveAt(from);
                Pages.Items.Insert(insert, source);
                Pages.SelectedItem = selected;
            }
            finally
            {
                reorderingPages = false;
                UpdateActivePageVisibility();
            }
        }
        e.Effects = DragDropEffects.Move;
    }

    private void PageTabDragLeave(object sender, DragEventArgs e) => ClearTabInsertion();

    private void ClearTabInsertion()
    {
        if (tabInsertionMark is not null) tabInsertionLayer?.Remove(tabInsertionMark);
        tabInsertionMark = null;
        tabInsertionLayer = null;
    }

    private sealed class TabInsertionMark : Adorner
    {
        private readonly bool after;
        public TabInsertionMark(UIElement target, bool after) : base(target)
        { this.after = after; IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext drawingContext)
        {
            var size = AdornedElement.RenderSize;
            var x = after ? Math.Max(1, size.Width - 1) : 1;
            drawingContext.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(183, 171, 255)), 3),
                new Point(x, 2), new Point(x, Math.Max(2, size.Height - 2)));
        }
    }
}
