using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Launcher;

/// <summary>Asks for a web address (and a name) to add as a tile.</summary>
public partial class WebsiteDialog : Window
{
    bool nameEdited;

    public WebsiteDialog()
    {
        InitializeComponent();
        NameBox.TextChanged += (_, _) => nameEdited = NameBox.IsKeyboardFocusWithin || nameEdited;
        Loaded += (_, _) => UrlBox.Focus();
    }

    public string Url { get; private set; } = "";
    public string SiteName { get; private set; } = "";

    internal static Uri? Parse(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://")) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Contains('.') ? uri : null;
    }

    /// <summary>Suggests a name from the address: "youtube.com" becomes "YouTube"-ish "Youtube".</summary>
    internal static string NameFor(Uri uri)
    {
        var host = uri.Host.StartsWith("www.") ? uri.Host[4..] : uri.Host;
        var main = host.Split('.')[0];
        return main.Length == 0 ? host : CultureInfo.CurrentCulture.TextInfo.ToTitleCase(main);
    }

    void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        if (!nameEdited && Parse(UrlBox.Text) is { } uri) NameBox.Text = NameFor(uri);
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        if (Parse(UrlBox.Text) is not { } uri)
        {
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Url = uri.ToString();
        SiteName = NameBox.Text.Trim().Length > 0 ? NameBox.Text.Trim() : NameFor(uri);
        DialogResult = true;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not TextBox) DragMove();
    }
}
