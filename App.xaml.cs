using System.Diagnostics;
using System.IO;
using System.Windows;

namespace ABADesk;

public partial class App : Application
{
    Mutex? single;
    EventWaitHandle? showSignal;
    Tray? tray;
    TextExpander? expander;
    ClipService? clips;
    MainWindow? window;

    static string Local => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABA Desk");
    static string Pending => Path.Combine(Local, "pending.txt");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (e.Args.Length == 3 && e.Args[0] == "--apply-update")
        {
            Shutdown(await Updates.ApplyAsync(e.Args[1], int.TryParse(e.Args[2], out var pid) ? pid : 0));
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--updatecheck") { Shutdown(await Updates.LiveTestAsync(Path.GetFullPath(e.Args[1]))); return; }
        AppDomain.CurrentDomain.UnhandledException += (_, args) => CrashLog.Write(args.ExceptionObject as Exception);
        Preload.Run();
        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            var folder = Path.GetFullPath(e.Args[1]);
            var first_ = await SelfTest.RunAsync(folder);
            var second = await ShortcutTests.RunAsync(folder);
            Shutdown(first_ != 0 ? first_ : second);
            return;
        }

        single = new Mutex(true, @"Local\ABADesk", out var first);
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ABADesk.Show");
        if (!first && TakeOverFromOldCopy(single)) first = true;
        if (!first)
        {
            // Another copy is already running (maybe in the tray): hand it the files and bring it up.
            var forward = e.Args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
            try
            {
                if (forward.Length > 0) { Directory.CreateDirectory(Local); File.AppendAllLines(Pending, forward); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            showSignal.Set();
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, args) =>
        {
            CrashLog.Write(args.Exception);
            var text = string.IsNullOrWhiteSpace(args.Exception.Message) ? args.Exception.GetType().Name : $"{args.Exception.GetType().Name}: {args.Exception.Message}";
            MessageBox.Show(text + "\n\n" + Path.Combine(Local, "error.log"), "ABA Desk", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        // Bring over what the separate converter saved, before anything reads the settings.
        var oldConvert = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABA Convert");
        bool firstRun = !File.Exists(Path.Combine(Store.Folder, "settings.json"));
        Store.BringOver(oldConvert, Store.Folder);
        var saved = Store.LoadSettings();
        var data = ShortcutStore.Load();
        if (saved.Language.Length == 0)
            saved.Language = data.Seen ? data.Language : Lang.DefaultFor(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        data.Language = saved.Language;
        Lang.Use(saved.Language);

        // The separate apps would replace every shortcut a second time and hold the screenshot key.
        if (!CloseOldApps()) { Shutdown(); return; }

        // Shortcuts must keep working after the window is closed.
        if (firstRun && data.Seen) saved.KeepInTray = true;
        if (firstRun && StartWithWindows.HasOld()) data.Startup = true;
        try { Store.SaveSettings(saved); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CrashLog.Write(ex); }
        data.Seen = true;
        ShortcutStore.Save(data);
        // Points the startup entry at this exe, and removes the entry of the old shortcut app.
        try { StartWithWindows.Set(data.Startup); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { CrashLog.Write(ex); }

        expander = new TextExpander(data);
        if (!expander.Working) MessageBox.Show(Lang.T("Windows did not allow ABA Desk to watch for shortcuts."), "ABA Desk", MessageBoxButton.OK, MessageBoxImage.Warning);
        try { clips = new ClipService(data); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { CrashLog.Write(ex); clips = null; }

        ABADesk.MainWindow.TrayEnabled = true;
        window = new MainWindow(data, clips);
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();
        tray = new Tray(Bring, () => window.Quit());
        window.LanguageChanged += () => tray.Retitle();
        window.HiddenToTray += () => tray.Balloon("ABA Desk", Lang.T("Still running in the tray. Click the icon to open it."));
        var files = e.Args.Where(File.Exists).ToArray();
        // Started with Windows: stay by the clock until asked for.
        if (!e.Args.Contains("--tray")) window.Show();
        if (files.Length > 0) { window.Show("convert"); window.AddFiles(files); }
        MemoryTrim.Soon();
        var signal = showSignal;
        new Thread(() => { while (signal.WaitOne()) Dispatcher.BeginInvoke(Bring); }) { IsBackground = true }.Start();
    }

    /// <summary>Asks, then closes ABA Convert, ABA Shortcut and ABA Zoom if they are running. False when the person says no.</summary>
    static bool CloseOldApps()
    {
        var old = new List<Process>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var product = process.Id == Environment.ProcessId || process.SessionId != Process.GetCurrentProcess().SessionId ? null : process.MainModule?.FileVersionInfo.ProductName;
                if (product is "ABA Convert" or "ABA Shortcut" or "ABA Zoom" or "ABA ZOOM") { old.Add(process); continue; }
            }
            catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or IOException) { }
            process.Dispose();
        }
        if (old.Count == 0) return true;
        if (MessageBox.Show(Lang.T("The old ABA apps are still running. Close them so that ABA Desk can take over?"), "ABA Desk", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
        foreach (var process in old)
        {
            using (process)
            {
                try { process.Kill(); process.WaitForExit(3000); }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { }
            }
        }
        return true;
    }

    /// <summary>A copy that started before this exe file was saved is out of date; when its exe was replaced while it ran it can fail
    /// in odd ways. It is closed so that the new exe simply takes over. Returns true when this copy now owns the app.</summary>
    static bool TakeOverFromOldCopy(Mutex single)
    {
        try
        {
            var exe = Environment.ProcessPath!;
            var saved = File.GetLastWriteTimeUtc(exe);
            bool closed = false;
            foreach (var other in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                using (other)
                {
                    if (other.Id == Environment.ProcessId) continue;
                    try
                    {
                        if (other.StartTime.ToUniversalTime() >= saved) continue;
                        other.Kill();
                        other.WaitForExit(3000);
                        closed = true;
                    }
                    catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { }
                }
            }
            if (!closed) return false;
            try { return single.WaitOne(3000); }
            catch (AbandonedMutexException) { return true; }   // the closed copy owned it; now this one does
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    void Bring()
    {
        if (window == null) return;
        try
        {
            if (File.Exists(Pending))
            {
                var files = File.ReadAllLines(Pending).Where(File.Exists).ToArray();
                File.Delete(Pending);
                if (files.Length > 0) window.AddFiles(files);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        clips?.Dispose();
        expander?.Dispose();
        single?.Dispose();
        base.OnExit(e);
    }
}

/// <summary>Keeps a short note of unexpected errors. It never holds anything that was typed.</summary>
static class CrashLog
{
    public static void Write(Exception? error)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABA Desk");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "error.log");
            if (File.Exists(file) && new FileInfo(file).Length > 200_000) File.Delete(file);
            File.AppendAllText(file, $"{DateTime.Now:s} {Updates.Current} {error}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
