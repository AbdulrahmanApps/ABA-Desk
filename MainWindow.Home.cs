using System.Windows;
using System.Windows.Controls;

namespace ABADesk;

// The first page: a greeting, what is on, and the things done most.
public partial class MainWindow
{
    public static string GreetingFor(int hour) => hour is >= 4 and < 12 ? "Good morning" : hour is >= 12 and < 17 ? "Good afternoon" : "Good evening";

    void RefreshHome()
    {
        var hello = Lang.T(GreetingFor(DateTime.Now.Hour));
        Greeting.Text = string.IsNullOrEmpty(settings.Name) ? hello : Lang.F("{0}, {1}", hello, settings.Name);
        NameCard.Visibility = settings.Name == null ? Visibility.Visible : Visibility.Collapsed;
        SettingsName.Text = settings.Name ?? "";
        HomeStatus.Children.Clear();
        void Line(string text) => HomeStatus.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap });
        Line(Lang.F(data.Enabled ? "{0} shortcuts, on" : "{0} shortcuts, paused", data.Shortcuts.Count));
        if (clips != null) Line(data.ClipEnabled ? Lang.F("Clipboard history: {0} items", clips.History.Items.Count) : Lang.T("Clipboard history is off"));
        Line(settings.ScreenshotsEnabled ? Lang.F("Screenshot key: {0}", "\u200E" + ShotKeyBox.Text) : Lang.T("Screenshot key is off"));
        Line(Lang.T(settings.CopyDownloadedPdfs ? "New PDF files are copied" : "New PDF files are not copied"));
    }

    void SetName(string name)
    {
        settings.Name = name.Trim();
        SaveSettings();
        RefreshHome();
    }

    void SaveName(object sender, RoutedEventArgs e) { if (NameBox.Text.Trim().Length > 0) SetName(NameBox.Text); }
    void SkipName(object sender, RoutedEventArgs e) => SetName("");
    void SettingsNameChanged(object sender, RoutedEventArgs e) => SetName(SettingsName.Text);
    void HomeConvert(object sender, RoutedEventArgs e) => Show("convert");
    void HomeShortcut(object sender, RoutedEventArgs e) => Show("shortcuts");
    void HomeClipboard(object sender, RoutedEventArgs e) => Show("clipboard");
}
