using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;

namespace ABADesk;

// The shortcuts page and its settings.
public partial class MainWindow
{
    readonly Data data;
    readonly HashSet<Paragraph> chosenDirection = new();
    Shortcut? editing;
    bool directing;

    void InitShortcuts()
    {
        EnabledSwitch.IsChecked = data.Enabled; UndoSwitch.IsChecked = data.Undo; SoundSwitch.IsChecked = data.Sound;
        Startup.IsChecked = data.Startup;
        PrefixBox.Text = data.Prefix;
        ExcludedBox.Text = data.Excluded;
        LoadEditor(null, false);
    }

    /// <summary>Redraws what the shortcut pages build in code, in the language that is on now.</summary>
    void TranslateShortcuts()
    {
        EditorTitle.Text = Texts.T(editing == null ? "new" : "edit.title");
        Problem.Text = PrefixNote.Text = BackupStatus.Text = "";
        if (IsEditorEmpty) LoadEditor(null, false);
        RefreshShortcuts();
    }

    void Persist()
    {
        if (!ShortcutStore.Save(data)) MessageBox.Show(this, Texts.T("save.failed"), "ABA Desk");
    }

    // ---------- the list ----------

    void RefreshShortcuts()
    {
        ShortcutState.Text = Texts.T(data.Enabled ? "state.on" : "state.off");
        PrefixLabel.Text = data.Prefix;
        var find = ShortcutSearch.Text.Trim();
        var shown = data.Shortcuts.Where(s => (data.Prefix + s.Key).Contains(find, StringComparison.CurrentCultureIgnoreCase) || s.Text.Contains(find, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(s => s.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        ShortcutRows.Children.Clear();
        foreach (var s in shown) ShortcutRows.Children.Add(Row(s));
        NoShortcuts.Text = shown.Count > 0 ? "" : Texts.T(data.Shortcuts.Count == 0 ? "none" : "nomatch");
        ShortcutSearchHint.Visibility = ShortcutSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    Border Row(Shortcut s)
    {
        var dock = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        void Small(string text, Action click)
        {
            var b = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
            b.Click += (_, _) => click();
            actions.Children.Add(b);
        }
        Small(Texts.T("edit"), () => EditShortcut(s));
        Small(Texts.T("copy"), () => { LoadEditor(s, true); KeyBox.Focus(); ShortcutsPage.ScrollToTop(); });
        Small(Texts.T("delete"), () => Delete(s));
        DockPanel.SetDock(actions, Dock.Right); dock.Children.Add(actions);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = data.Prefix + s.Key, FlowDirection = FlowDirection.LeftToRight, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = (Brush)FindResource("Accent") });
        if (s.Format != null) head.Children.Add(new TextBlock { Text = Texts.T("formatted"), Style = (Style)FindResource("Hint"), FontSize = 11, Margin = new Thickness(10, 2, 0, 0) });
        words.Children.Add(head);
        words.Children.Add(new TextBlock { Text = s.Text.Replace("\r", "").Replace('\n', ' '), Style = (Style)FindResource("Hint"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
        dock.Children.Add(words);
        return new Border { Child = dock, Padding = new Thickness(8), Background = Brushes.White, BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 6) };
    }

    void ShortcutSearchChanged(object sender, TextChangedEventArgs e) => RefreshShortcuts();

    // ---------- adding and editing ----------

    bool IsEditorEmpty => editing == null && KeyBox.Text.Length == 0 && new TextRange(Editor.Document.ContentStart, Editor.Document.ContentEnd).Text.Trim().Length == 0;

    /// <summary>Fills the editor from a shortcut, or empties it. A copy is saved as a new shortcut.</summary>
    void LoadEditor(Shortcut? s, bool copy)
    {
        editing = copy ? null : s;
        KeyBox.Text = copy ? "" : s?.Key ?? "";
        chosenDirection.Clear();
        var paragraphs = s == null ? new List<Para> { new() { Rtl = Lang.Arabic } } : s.Format ?? Rich.FromPlain(s.Text);
        Editor.Document = Rich.ToDocument(paragraphs);
        if (s == null) Editor.Document.Blocks.FirstBlock.FlowDirection = Lang.Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        EditorTitle.Text = Texts.T(editing == null ? "new" : "edit.title");
        Problem.Text = "";
        LinkPanel.Visibility = Visibility.Collapsed;
    }

    public void EditShortcut(Shortcut s)
    {
        LoadEditor(s, false);
        ShortcutsPage.ScrollToTop();
        KeyBox.Focus();
    }

    void ClearEditor(object sender, RoutedEventArgs e) { LoadEditor(null, false); KeyBox.Focus(); }

    void Say(string text, bool good = false)
    {
        Problem.Text = text;
        Problem.Foreground = new SolidColorBrush(good ? Color.FromRgb(0x15, 0x80, 0x3D) : Color.FromRgb(0xB9, 0x1C, 0x1C));
    }

    void SaveShortcutClicked(object sender, RoutedEventArgs e) => SaveShortcut();

    public bool SaveShortcut()
    {
        var key = KeyBox.Text.Trim();
        // Typing the sign as well is fine.
        if (key.Length > data.Prefix.Length && key.StartsWith(data.Prefix, StringComparison.Ordinal)) key = key[data.Prefix.Length..];
        var paragraphs = Rich.FromDocument(Editor.Document);
        var text = Rich.Plain(paragraphs);
        var problem = Rules.Problem(data.Prefix, key, text, data.Shortcuts.Where(s => s != editing));
        if (problem != null) { Say(problem); return false; }
        var target = editing ?? new Shortcut();
        target.Key = key; target.Text = text;
        target.Format = Rich.HasFormatting(paragraphs) ? paragraphs : null;
        if (editing == null) data.Shortcuts.Add(target);
        Persist();
        LoadEditor(null, false);
        RefreshShortcuts();
        Say(Texts.T("saved"), true);
        return true;
    }

    void Delete(Shortcut s)
    {
        if (MessageBox.Show(this, string.Format(Texts.T("delete.ask"), data.Prefix + s.Key), "ABA Shortcut", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        data.Shortcuts.Remove(s);
        if (editing == s) LoadEditor(null, false);
        Persist(); RefreshShortcuts();
    }

    // Each paragraph starts from the side its language reads from, unless the person chose otherwise.
    void TextEdited(object sender, TextChangedEventArgs e)
    {
        if (directing || Editor.CaretPosition?.Paragraph is not Paragraph p || chosenDirection.Contains(p)) return;
        var text = new TextRange(p.ContentStart, p.ContentEnd).Text;
        if (!text.Any(char.IsLetter) || text.StartsWith('{')) return;
        var wanted = Rich.IsRtl(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (p.FlowDirection == wanted) return;
        directing = true;
        p.FlowDirection = wanted;
        directing = false;
    }

    void SwitchDirection(object sender, RoutedEventArgs e)
    {
        if (Editor.CaretPosition?.Paragraph is not Paragraph p) return;
        chosenDirection.Add(p);
        p.FlowDirection = p.FlowDirection == FlowDirection.RightToLeft ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
    }

    void SizePicked(object sender, SelectionChangedEventArgs e)
    {
        if (SizeBox.SelectedItem is not ComboBoxItem item) return;
        Editor.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, double.Parse((string)item.Content, System.Globalization.CultureInfo.InvariantCulture) * 96 / 72);
        SizeBox.SelectedIndex = -1;
        Editor.Focus();
    }

    void ColorPicked(object sender, RoutedEventArgs e)
    {
        Editor.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, ((Button)sender).Background);
        Editor.Focus();
    }

    void ClearFormatting(object sender, RoutedEventArgs e)
    {
        // Rebuilding from the bare words also removes lists and links.
        var text = string.Join("\n", Rich.FromDocument(Editor.Document).Select(p => string.Concat(p.Pieces.Select(x => x.T))));
        chosenDirection.Clear();
        Editor.Document = Rich.ToDocument(Rich.FromPlain(text));
        Editor.Focus();
    }

    void ShowLink(object sender, RoutedEventArgs e)
    {
        LinkPanel.Visibility = LinkPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (LinkPanel.Visibility == Visibility.Visible) { LinkBox.Text = "https://"; LinkBox.Focus(); LinkBox.CaretIndex = LinkBox.Text.Length; }
    }

    void AddLink(object sender, RoutedEventArgs e)
    {
        var address = LinkBox.Text.Trim();
        if (Editor.Selection.IsEmpty || !Rich.SafeLink(address)) { Say(Texts.T("link.bad")); return; }
        try
        {
            _ = new Hyperlink(Editor.Selection.Start, Editor.Selection.End) { NavigateUri = new Uri(address) };
            LinkPanel.Visibility = Visibility.Collapsed;
            Say("", true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { Say(Texts.T("link.bad")); }
    }

    void InsertMark(object sender, RoutedEventArgs e)
    {
        Editor.Selection.Text = (string)((Button)sender).Tag;
        Editor.CaretPosition = Editor.Selection.End;
        Editor.Focus();
    }

    // ---------- settings ----------

    void ApplyPrefix(object sender, RoutedEventArgs e) => SetPrefix(PrefixBox.Text.Trim());
    void PresetPrefix(object sender, RoutedEventArgs e) => SetPrefix((string)((Button)sender).Tag);

    public void SetPrefix(string prefix)
    {
        var problem = Rules.PrefixProblem(prefix, data.Shortcuts);
        if (problem != null) { PrefixNote.Text = Texts.T(problem); return; }
        data.Prefix = prefix; PrefixBox.Text = prefix;
        Persist(); RefreshShortcuts();
        PrefixNote.Text = Texts.T("saved");
    }

    void SwitchChanged(object sender, RoutedEventArgs e)
    {
        data.Enabled = EnabledSwitch.IsChecked == true;
        data.Undo = UndoSwitch.IsChecked == true;
        data.Sound = SoundSwitch.IsChecked == true;
        Persist(); RefreshShortcuts();
    }

    void ExcludedTyped(object sender, TextChangedEventArgs e) => data.Excluded = ExcludedBox.Text;
    void ExcludedChanged(object sender, RoutedEventArgs e) => Persist();

    void StartupChanged(object sender, RoutedEventArgs e)
    {
        bool on = Startup.IsChecked == true;
        try { StartWithWindows.Set(on); data.Startup = on; Persist(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        { Startup.IsChecked = data.Startup; BackupStatus.Text = ex.Message; }
    }

    void Export(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { FileName = "My shortcuts.json", DefaultExt = ".json", Filter = "JSON|*.json" };
        if (d.ShowDialog(this) != true) return;
        try { ShortcutStore.Write(d.FileName, new Data { Prefix = data.Prefix, Shortcuts = data.Shortcuts }); BackupStatus.Text = string.Format(Texts.T("exported"), data.Shortcuts.Count); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { BackupStatus.Text = ex.Message; }
    }

    void Import(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "JSON|*.json|*.*|*.*" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var (added, skipped) = Merge(data, ShortcutStore.Read(d.FileName));
            Persist(); RefreshShortcuts();
            BackupStatus.Text = string.Format(Texts.T("imported"), added, skipped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { BackupStatus.Text = Texts.T("import.bad"); }
    }

    /// <summary>Adds imported shortcuts without changing any that are already there.</summary>
    public static (int Added, int Skipped) Merge(Data into, Data from)
    {
        int added = 0, skipped = 0;
        foreach (var s in from.Shortcuts)
        {
            if (Rules.Problem(into.Prefix, s.Key, s.Text, into.Shortcuts) == null) { into.Shortcuts.Add(s); added++; }
            else skipped++;
        }
        return (added, skipped);
    }
}
