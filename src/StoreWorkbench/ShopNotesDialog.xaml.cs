using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace StoreWorkbench;

public partial class ShopNotesDialog : Window
{
    private readonly Action<string> save;
    public ShopNotesDialog(Shop shop, string notes, Action<string> save)
    {
        this.save = save;
        InitializeComponent();
        Heading.Text = "店铺备注";
        ShopLabel.Text = shop.DisplayName;
        NotesInput.Text = notes;
        Loaded += (_, _) => NotesInput.Focus();
    }
    private void Save(object sender, RoutedEventArgs e)
    {
        try { save(NotesInput.Text.Trim()); DialogResult = true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        { Validation.Text = $"备注未保存：{error.Message}"; }
    }
    private void ClearValidation(object sender, TextChangedEventArgs e) { if (Validation is not null) Validation.Text = ""; }
    private void DragHeader(object sender, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
}
