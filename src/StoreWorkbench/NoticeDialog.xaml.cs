using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace StoreWorkbench;

public partial class NoticeDialog : Window
{
    private readonly bool confirming;

    public NoticeDialog(string message, string title, bool warning = false, bool canCancel = false)
    {
        confirming = canCancel;
        InitializeComponent();
        if (canCancel)
        {
            CancelButton.Visibility = Visibility.Visible;
            ConfirmButton.IsCancel = false;
            ConfirmButton.Content = "确认移除";
        }
        Title = title;
        Heading.Text = title.Replace("百川汇 · ", "");
        MessageText.Text = message;
        KindLabel.Text = warning ? "操作提示" : title.Contains("说明") ? "使用指南" : "产品信息";
        if (warning)
        {
            KindSurface.Background = new SolidColorBrush(Color.FromRgb(255, 240, 217));
            KindLabel.Foreground = new SolidColorBrush(Color.FromRgb(144, 91, 28));
        }
        // Bound long error messages to the current desktop and keep confirmation accessible.
        Width = Math.Min(640, Math.Max(320, SystemParameters.WorkArea.Width - 40));
        MaxHeight = Math.Max(280, SystemParameters.WorkArea.Height - 40);
        MessageScroll.MaxHeight = Math.Max(90, MaxHeight - 290);
        Loaded += (_, _) => ConfirmButton.Focus();
    }

    public static void Show(Window? owner, string message, string title, bool warning = false)
    {
        var dialog = new NoticeDialog(message, title, warning);
        if (owner is not null)
            dialog.Owner = owner;
        else
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowDialog();
    }

    public static bool Confirm(Window owner, string message, string title, string confirmText = "确认移除")
    {
        var dialog = new NoticeDialog(message, title, warning: true, canCancel: true) { Owner = owner };
        dialog.ConfirmButton.Content = confirmText;
        System.Windows.Automation.AutomationProperties.SetName(dialog.ConfirmButton, confirmText);
        return dialog.ShowDialog() == true;
    }

    private void Dismiss(object sender, RoutedEventArgs e)
    {
        if (confirming && ReferenceEquals(sender, ConfirmButton))
            DialogResult = true;
        else
            Close();
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }
}
