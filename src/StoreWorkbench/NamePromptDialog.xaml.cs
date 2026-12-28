using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace StoreWorkbench;

public partial class NamePromptDialog : Window
{
    private readonly Func<string, string?> validate;

    public NamePromptDialog(string heading, string initial, Func<string, string?> validate)
    {
        this.validate = validate;
        InitializeComponent();
        Title = "百川汇 · " + heading;
        Heading.Text = heading;
        NameInput.Text = initial;
        Loaded += (_, _) => { NameInput.Focus(); NameInput.SelectAll(); };
    }

    public string Value => NameInput.Text.Trim();

    private void Save(object sender, RoutedEventArgs e)
    {
        if (validate(Value) is { } error)
        {
            Validation.Text = error;
            return;
        }
        DialogResult = true;
    }

    private void ClearValidation(object sender, TextChangedEventArgs e)
    {
        if (Validation is not null)
            Validation.Text = "";
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }
}
