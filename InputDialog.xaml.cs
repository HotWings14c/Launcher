using System.Windows;
using System.Windows.Input;

namespace Launcher;

/// <summary>A small styled prompt that asks for one line of text.</summary>
public partial class InputDialog : Window
{
    InputDialog(string title, string label, string initial)
    {
        InitializeComponent();
        TitleText.Text = title;
        LabelText.Text = label;
        InputBox.Text = initial;
        Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
    }

    /// <summary>Shows the prompt and returns the text, or null if cancelled.</summary>
    public static string? Ask(Window owner, string title, string label, string initial)
    {
        var dlg = new InputDialog(title, label, initial) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.InputBox.Text : null;
    }

    void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not System.Windows.Controls.TextBox) DragMove();
    }

    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
