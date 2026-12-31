using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ABADesk;

/// <summary>Run with --selftest FOLDER. Used by the build to test the app and take screenshots.</summary>
static class ShortcutTests
{
    public static async Task<int> RunAsync(string dir)
    {
        var work = Path.Combine(dir, "shortcut-work");
        var shots = Path.Combine(dir, "screenshots");
        Directory.CreateDirectory(work); Directory.CreateDirectory(shots);
        Environment.SetEnvironmentVariable("ABA_DATA_DIR", work);
        var log = new StringBuilder();
        int failures = 0;
        async Task Test(string name, Func<Task> body)
        {
            try { await body(); log.AppendLine("PASS " + name); }
            catch (Exception e) { failures++; log.AppendLine($"FAIL {name}: {e}"); }
        }
        static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
        const string signature = "Best regards,\nأحمد";
        static Data Sample() => new()
        {
            Shortcuts =
            {
                new Shortcut { Key = "hello", Text = "Hello" },
                new Shortcut { Key = "sig", Text = signature },
                new Shortcut { Key = "cur", Text = "A{cursor}B" },
                new Shortcut { Key = "fmt", Text = "Bold plain", Format = new() { new Para { Pieces = { new Piece { T = "Bold", B = true }, new Piece { T = " plain" } } } } },
                new Shortcut { Key = "thanks", Text = "Thank you for your email. I will get back to you shortly." }
            }
        };
        Lang.Use("en");

        await Test("replaces a shortcut when Space is pressed after it", () =>
        {
            var data = Sample();
            data.Shortcuts.Add(new Shortcut { Key = "pf", Text = "Please find" });
            data.Shortcuts.Add(new Shortcut { Key = "pfa", Text = "Please find attached" });
            data.Shortcuts.Add(new Shortcut { Key = "pfr", Text = "Please find the report" });
            var m = new Matcher(() => data);
            foreach (var c in "hi //hell") Check(m.Type(c.ToString()) == null, "fired early");
            Check(m.Type("O") == null, "fired without Space");
            var hit = m.Type(" ");
            Check(hit != null && hit.Shortcut.Text == "Hello" && hit.Erase == 7 && hit.Typed == "//hellO", "no hit");
            foreach (var c in "//pfa") m.Type(c.ToString());
            Check(m.Type(" ")?.Shortcut.Key == "pfa", "//pfa");
            foreach (var c in "//pfr") m.Type(c.ToString());
            Check(m.Type(" ")?.Shortcut.Key == "pfr", "//pfr");
            foreach (var c in "//pf") m.Type(c.ToString());
            Check(m.Type(" ")?.Shortcut.Key == "pf", "//pf");
            foreach (var c in "//pfx") m.Type(c.ToString());
            Check(m.Type(" ") == null, "an unknown ending fired");
            foreach (var c in "//sx") m.Type(c.ToString());
            m.Backspace(); m.Type("i"); m.Type("g");
            Check(m.Type(" ")?.Shortcut.Key == "sig", "correction with Backspace");
            foreach (var c in "//si") m.Type(c.ToString());
            m.Reset(); m.Type("g");
            Check(m.Type(" ") == null, "fired after reset");
            data.Prefix = ";;";
            foreach (var c in "//hello") m.Type(c.ToString());
            Check(m.Type(" ") == null, "old sign still works");
            foreach (var c in ";;hello") m.Type(c.ToString());
            Check(m.Type(" ") != null, "new sign");
            return Task.CompletedTask;
        });

        await Test("refuses shortcuts and signs that would clash", () =>
        {
            var have = Sample().Shortcuts;
            Check(Rules.Problem("//", "new", "x", have) == null, "good one refused");
            Check(Rules.Problem("//", "hell", "x", have) == null && Rules.Problem("//", "hello2", "x", have) == null, "a key that starts like another was refused");
            foreach (var bad in new[] { "", "has space", "HELLO" })
                Check(Rules.Problem("//", bad, "x", have) != null, "accepted " + bad);
            Check(Rules.Problem("//", "ok", " ", have) != null, "empty text accepted");
            Check(Rules.PrefixProblem(";;", have) == null, "good sign refused");
            Check(Rules.PrefixProblem("", have) != null && Rules.PrefixProblem("a b", have) != null, "bad sign accepted");
            return Task.CompletedTask;
        });

        await Test("date, time, clipboard and cursor are filled in", () =>
        {
            var ready = Rules.Prepare(new Shortcut { Text = "{date} at {time}: {cursor}[{clipboard}]" }, new DateTime(2026, 12, 5, 23, 18, 0), "abc");
            Check(ready.Plain == "5 December 2026 at 23:18: [abc]" && ready.Back == 5, $"{ready.Plain} / {ready.Back}");
            return Task.CompletedTask;
        });

        await Test("formatting survives the editor and reaches email as HTML and RTF", () =>
        {
            var paragraphs = new List<Para>
            {
                new() { Pieces = { new Piece { T = "Bold", B = true }, new Piece { T = " red", Color = "#DC2626", Size = 14 }, new Piece { T = " site", Link = "https://example.com/" } } },
                new() { List = "bullet", Pieces = { new Piece { T = "one", I = true } } },
                new() { List = "bullet", Pieces = { new Piece { T = "two", U = true } } },
                new() { Rtl = true, Pieces = { new Piece { T = "أحمد" } } }
            };
            var back = Rich.FromDocument(Rich.ToDocument(paragraphs));
            Check(back.Count == 4 && back[0].Pieces[0].B && !back[0].Pieces[1].B, "bold");
            Check(back[0].Pieces[1].Color == "#DC2626" && back[0].Pieces[1].Size == 14, "colour or size");
            Check(back[0].Pieces[2].Link == "https://example.com/" && !back[0].Pieces[2].U, "link");
            Check(back[1].List == "bullet" && back[1].Pieces[0].I && back[2].Pieces[0].U && back[3].Rtl, "list, underline or direction");
            Check(!Rich.HasFormatting(Rich.FromDocument(Rich.ToDocument(Rich.FromPlain(signature)))), "plain text counted as formatted");
            var html = Rich.Html(back);
            Check(html.Contains("<b>") && html.Contains("<ul>") && html.Contains("href=\"https://example.com/\"") && html.Contains("dir=\"rtl\""), html);
            var clip = Rich.ClipboardHtml(html);
            var bytes = Encoding.UTF8.GetBytes(clip);
            int At(string name) => int.Parse(clip.Substring(clip.IndexOf(name + ":") + name.Length + 1, 10));
            Check(Encoding.UTF8.GetString(bytes, At("StartFragment"), At("EndFragment") - At("StartFragment")) == html, "clipboard positions");
            var document = new System.Windows.Documents.FlowDocument();
            var range = new System.Windows.Documents.TextRange(document.ContentStart, document.ContentEnd);
            using (var rtf = new MemoryStream(Encoding.ASCII.GetBytes(Rich.Rtf(back)))) range.Load(rtf, DataFormats.Rtf);
            Check(range.Text.Contains("Bold red") && range.Text.Contains("أحمد"), "RTF: " + range.Text);
            return Task.CompletedTask;
        });

        await Test("shortcuts are saved, backed up and imported", () =>
        {
            Check(ShortcutStore.Load().Shortcuts.Single().Key == "hello", "first run example");
            var save = Sample(); save.Prefix = ";;"; save.Language = "ar"; save.Undo = true; save.Excluded = "notepad";
            Check(ShortcutStore.Save(save), "not saved");
            var loaded = ShortcutStore.Load();
            Check(loaded.Prefix == ";;" && loaded.Language == "ar" && loaded.Undo && loaded.Excluded == "notepad", "settings lost");
            Check(loaded.Shortcuts.Single(s => s.Key == "sig").Text == signature, "Arabic or new line lost");
            Check(loaded.Shortcuts.Single(s => s.Key == "fmt").Format![0].Pieces[0].B, "formatting lost");
            var into = new Data { Shortcuts = { new Shortcut { Key = "hello", Text = "Mine" } } };
            var (added, skipped) = MainWindow.Merge(into, Sample());
            Check(added == 4 && skipped == 1 && into.Shortcuts[0].Text == "Mine", $"import {added}/{skipped}");
            return Task.CompletedTask;
        });

        await Test("start with Windows", () =>
        {
            StartWithWindows.Set(true); Check(StartWithWindows.IsSet(), "not set");
            StartWithWindows.Set(false); Check(!StartWithWindows.IsSet(), "not removed");
            return Task.CompletedTask;
        });

        await Test("typing in a real text box", async () =>
        {
            var data = Sample();
            using var expander = new TextExpander(data) { IncludeOwnWindows = true };
            Check(expander.Working, "keyboard hook did not start");
            var box = new TextBox { AcceptsReturn = true, FontSize = 18 };
            var window = Open(box);
            await Task.Delay(800);
            async Task Expect(string typed, string result)
            {
                box.Clear(); await Key(0x1B);
                await Keys(typed);
                for (int i = 0; i < 60 && box.Text.Replace("\r\n", "\n") != result; i++) await Task.Delay(50);
                await Task.Delay(100);
                var got = box.Text.Replace("\r\n", "\n");
                Check(got == result, $"typed '{typed.Replace("\b", "<back>")}', got '{got}'");
            }

            await Expect("ab //hello ", "ab Hello");
            await Expect("//helx\blo ", "Hello");
            await Expect("//sig ", signature);
            await Expect("//hello  there", "Hello there");
            await Expect("//hello", "//hello");
            await Expect("//cur x", "AxB");
            await Expect("//hello \b", "Hell");
            data.Undo = true;
            await Expect("//hello \b", "//hello");
            data.Undo = false;
            data.Prefix = ";;";
            await Expect(";;hello ", "Hello");
            data.Prefix = "//";
            data.Enabled = false;
            await Expect("//hello ", "//hello ");
            data.Enabled = true;
            using (var self = Process.GetCurrentProcess()) data.Excluded = "other, " + self.ProcessName;
            await Expect("//hello ", "//hello ");
            data.Excluded = "";
            expander.IncludeOwnWindows = false;
            await Expect("//hello ", "//hello ");
            window.Close();
        });

        await Test("formatted text is pasted and the clipboard is given back", async () =>
        {
            using var expander = new TextExpander(Sample()) { IncludeOwnWindows = true };
            var box = new RichTextBox { FontSize = 18 };
            var window = Open(box);
            Clipboard.SetText("keep me");
            await Task.Delay(800);
            await Key(0x1B);
            await Keys("//fmt ");
            string Text() => new System.Windows.Documents.TextRange(box.Document.ContentStart, box.Document.ContentEnd).Text.Trim();
            for (int i = 0; i < 60 && Text() != "Bold plain"; i++) await Task.Delay(50);
            Check(Text() == "Bold plain", $"got '{Text()}'");
            var pieces = Rich.FromDocument(box.Document).SelectMany(p => p.Pieces).ToList();
            Check(pieces.Any(p => p.B && p.T.Contains("Bold")) && pieces.Any(p => !p.B && p.T.Contains("plain")), "formatting not pasted");
            await Task.Delay(1500);
            Check(Clipboard.GetText() == "keep me", $"clipboard is '{Clipboard.GetText()}'");
            window.Close();
        });

        await Test("update version compare", () =>
        {
            Check(Updates.Evaluate("v1.0.1", new Version(1, 0, 0)).Available, "newer not detected");
            Check(!Updates.Evaluate("v1.0.0", new Version(1, 0, 0)).Available, "same version flagged");
            return Task.CompletedTask;
        });

        await Test("reads a GitHub release", () =>
        {
            var json = "{\"tag_name\":\"v9.0.0\",\"assets\":[{\"name\":\"ABA-Desk.exe\",\"browser_download_url\":\"https://example.invalid/a.exe\"}]}";
            Check(Updates.FromRelease(json, Updates.Current).Available, "not detected");
            return Task.CompletedTask;
        });

        await Test("update replaces the old exe", async () =>
        {
            var target = Path.Combine(work, "old app.exe");
            File.WriteAllText(target, "old");
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var a in new[] { "--apply-update", target, "0" }) start.ArgumentList.Add(a);
            start.Environment["ABA_NO_RESTART"] = "1";
            using var p = Process.Start(start)!;
            await p.WaitForExitAsync(new CancellationTokenSource(60000).Token);
            Check(p.ExitCode == 0 && new FileInfo(target).Length == new FileInfo(Environment.ProcessPath!).Length, "not replaced");
        });

        await Test("screenshots", async () =>
        {
            var data = Sample();
            using var clips = new ClipService(data);
            clips.History.Items.Clear();
            clips.History.Add("Thanks for your email. I will reply by Thursday.", DateTime.Now.AddMinutes(-3));
            clips.History.Add("https://github.com/AbdulrahmanApps", DateTime.Now.AddMinutes(-40));
            clips.History.Add("مرحباً، شكراً لتواصلك معنا. سنرد عليك قريباً.", DateTime.Now.AddHours(-5));
            var window = new MainWindow(data, clips) { Width = 1000, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            window.Show();
            async Task Shot(string name)
            {
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(400);
                var root = window.Root;
                var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                // Drawn through a brush so that the right-to-left window is not saved mirrored.
                var drawing = new DrawingVisual();
                using (var dc = drawing.RenderOpen())
                {
                    if (window.FlowDirection == FlowDirection.RightToLeft) dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, root.ActualWidth, 0));
                    dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                }
                bmp.Render(drawing);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(Path.Combine(shots, name + ".png")); enc.Save(fs);
            }
            await Shot("s0-home");
            window.Show("shortcuts");
            await Shot("s1-shortcuts");
            window.EditShortcut(data.Shortcuts.Single(s => s.Key == "fmt"));
            Check(window.SaveShortcut(), "editing and saving failed");
            Check(data.Shortcuts.Single(s => s.Key == "fmt").Format != null, "formatting lost on save");
            window.EditShortcut(data.Shortcuts.Single(s => s.Key == "fmt"));
            await Shot("s2-edit");
            window.Show("clipboard");
            await Shot("s3-clipboard");
            window.Show("settings");
            Check(Credit.IsOn(window.SettingsStack), "credit missing");
            window.SetPrefix(";;"); Check(data.Prefix == ";;", "sign not changed");
            window.SetPrefix("//");
            await Shot("s4-settings");
            window.ArabicChip.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Shot("s5-settings-arabic");
            window.Show("shortcuts");
            await Shot("s6-shortcuts-arabic");
            Check(window.FontFamily.Source.Contains("Tajawal"), "Arabic does not use Tajawal: " + window.FontFamily.Source);
            window.Show("clipboard");
            await Shot("s7-clipboard-arabic");
            window.Show("home");
            await Shot("s8-home-arabic");
            window.EnglishChip.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(window.FontFamily.Source == "Segoe UI", "English font changed");
            window.Hide();
        });

        await Test("clipboard history keeps, dedupes, limits and expires", () =>
        {
            var h = new ClipHistory(); var now = new DateTime(2026, 12, 7, 12, 0, 0);
            Check(h.Add("one", now.AddHours(-30)) && h.Add("two", now.AddMinutes(-90)) && h.Add("three", now), "not added");
            Check(!h.Add("   ", now) && !h.Add("", now) && !h.Add(new string('x', ClipHistory.MaxChars + 1), now), "bad text accepted");
            h.Add("one", now.AddMinutes(-1));
            Check(h.Items.Select(i => i.Text).SequenceEqual(["one", "three", "two"]), "copying again moves it to the top, once");
            for (int i = 0; i < 150; i++) h.Add("item " + i, now);
            Check(h.Items.Count == ClipHistory.Max && h.Items[0].Text == "item 149", "limit");
            var g = new ClipHistory(); g.Add("old", now.AddHours(-30)); g.Add("mid", now.AddMinutes(-90)); g.Add("new", now.AddMinutes(-5));
            Check(g.Purge("never", now) == 0 && g.Items.Count == 3, "never");
            Check(g.Purge("month", now) == 0, "month");
            Check(g.Purge("day", now) == 1 && g.Items.Count == 2, "day");
            Check(g.Purge("hour", now) == 1 && g.Items.Single().Text == "new", "hour");
            var file = Path.Combine(work, "clip-test.json");
            Check(g.Save(file) && ClipHistory.Load(file).Items.Single().Text == "new", "saved list");
            File.WriteAllText(file, "not json");
            Check(ClipHistory.Load(file).Items.Count == 0, "damaged file");
            return Task.CompletedTask;
        });

        await Test("clipboard history settings are saved", () =>
        {
            var d = Sample(); d.ClipEnabled = false; d.ClipKeep = "week";
            Check(ShortcutStore.Save(d), "not saved");
            var back = ShortcutStore.Load(); Check(!back.ClipEnabled && back.ClipKeep == "week", "settings lost");
            File.WriteAllText(Path.Combine(work, "abashortcut.json"), "{\"ClipKeep\":\"forever\",\"Shortcuts\":[{\"Key\":\"a\",\"Text\":\"b\"}]}");
            back = ShortcutStore.Load(); Check(back.ClipKeep == "day" && back.ClipEnabled, "bad keep time not repaired");
            return Task.CompletedTask;
        });

        await Test("the real clipboard fills the history", async () =>
        {
            var d = Sample(); d.ClipEnabled = true; d.ClipKeep = "day";
            using var clips = new ClipService(d);
            clips.History.Items.Clear();
            Check(clips.Listening, "not listening");
            async Task Copy(string text)
            {
                for (int i = 0; i < 10; i++) { try { Clipboard.SetText(text); break; } catch (ExternalException) { await Task.Delay(50); } }
            }
            await Copy("first thing");
            for (int i = 0; i < 100 && clips.History.Items.Count == 0; i++) await Task.Delay(30);
            Check(clips.History.Items.FirstOrDefault()?.Text == "first thing", "copy not noticed");
            d.ClipEnabled = false; clips.Apply();
            Check(!clips.Listening, "still listening when off");
            await Copy("not recorded"); await Task.Delay(400);
            Check(clips.History.Items.All(i => i.Text != "not recorded"), "recorded while off");
            d.ClipEnabled = true; clips.Apply(); Check(clips.Listening, "did not start again");
        });

        await Test("the converter's settings carry over once", () =>
        {
            var from = Path.Combine(work, "old convert"); var to = Path.Combine(work, "new desk");
            Directory.CreateDirectory(from);
            File.WriteAllText(Path.Combine(from, "settings.json"), "{\"Language\":\"ar\"}");
            File.WriteAllText(Path.Combine(from, "history.json"), "[]");
            Store.BringOver(from, to);
            Check(File.ReadAllText(Path.Combine(to, "settings.json")).Contains("ar") && File.Exists(Path.Combine(to, "history.json")), "not copied");
            File.WriteAllText(Path.Combine(to, "settings.json"), "{}");
            Store.BringOver(from, to);
            Check(File.ReadAllText(Path.Combine(to, "settings.json")) == "{}", "copied over newer settings");
            Check(File.Exists(Path.Combine(from, "settings.json")), "the old files were touched");
            return Task.CompletedTask;
        });

        await Test("greeting follows the time of day", () =>
        {
            Check(MainWindow.GreetingFor(5) == "Good morning" && MainWindow.GreetingFor(13) == "Good afternoon" && MainWindow.GreetingFor(22) == "Good evening" && MainWindow.GreetingFor(2) == "Good evening", "greeting");
            return Task.CompletedTask;
        });

        log.AppendLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
        File.AppendAllText(Path.Combine(dir, "selftest.log"), log.ToString());
        return failures == 0 ? 0 : 1;
    }

    static Window Open(Control box)
    {
        var window = new Window { Content = box, Width = 500, Height = 300, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        window.Show(); window.Activate();
        Native.SetForegroundWindow(new WindowInteropHelper(window).Handle);
        box.Focus();
        return window;
    }

    static async Task Key(int vk)
    {
        var inputs = new[] { Press(vk, 0), Press(vk, 2) };
        Native.SendInput(2, inputs, Marshal.SizeOf<Native.Input>());
        await Task.Delay(vk == 0x08 ? 150 : 40);
    }

    static async Task Keys(string text)
    {
        foreach (var c in text)
        {
            await Key(c switch { '/' => 0xBF, ';' => 0xBA, ' ' => 0x20, '\b' => 0x08, _ => char.ToUpperInvariant(c) });
            // Give a replacement time to happen before typing on, as a person would.
            await Task.Delay(20);
        }
    }

    static Native.Input Press(int vk, uint flags) => new()
    {
        Type = 1,
        U = new Native.InputUnion { Key = new Native.KeyInput { Vk = (ushort)vk, Flags = flags } }
    };
}
