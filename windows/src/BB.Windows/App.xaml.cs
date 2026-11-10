using System.Windows;
using System.Windows.Threading;
using BB.Chat;
using BB.Infra;
using BB.Windows.Services;
using BB.Windows.Talk;
using BB.Windows.UI;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace BB.Windows.App;

/// <summary>
/// BB — the BrainsBalance buddy for Windows. A taskbar + tray app with one
/// main window, a cursor companion, a status pill and three system-wide
/// hold-to-talk modes (Mac: BBApp / AppDelegate).
/// </summary>
public partial class BBApplication : Application
{
    private const string SingleInstanceMutexName = "BrainsBalance.BB.SingleInstance";
    private const string ShowWindowEventName = "BrainsBalance.BB.ShowWindow";

    private Mutex? singleInstanceMutex;
    private EventWaitHandle? showWindowEvent;
    private HotkeyRouter? hotkeyRouter;
    private CompanionManager? companion;
    private UI.MainWindow? mainWindow;
    private Forms.NotifyIcon? trayIcon;

    public static void Quit()
    {
        if (Current is BBApplication application) { application.ShutdownCleanly(); }
    }

    protected override void OnStartup(StartupEventArgs eventArgs)
    {
        base.OnStartup(eventArgs);

        // One BB at a time: a second launch just shows the running one.
        singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            try { EventWaitHandle.OpenExisting(ShowWindowEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
        ThreadPool.RegisterWaitForSingleObject(showWindowEvent, (_, _) => Dispatcher.BeginInvoke(() => mainWindow?.ShowAndActivate()), null, Timeout.Infinite, false);

        DispatcherUnhandledException += (_, exceptionArgs) =>
        {
            Log.Error("Unhandled UI error", exceptionArgs.Exception);
            exceptionArgs.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exceptionArgs) => Log.Error("Unhandled error", exceptionArgs.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, exceptionArgs) =>
        {
            Log.Error("Background task error", exceptionArgs.Exception);
            exceptionArgs.SetObserved();
        };

        Paths.EnsureDirectories();
        Log.Info($"🚀 BB {typeof(BBApplication).Assembly.GetName().Version?.ToString(3)} starting on {Environment.OSVersion}");
        Theme.Initialize();
        _ = ConversationStore.Shared;
        _ = BB.Writing.SkillStore.Shared;

        hotkeyRouter = new HotkeyRouter(Dispatcher) { IsDictateShortcutEnabled = Settings.Shared.GetBool("isDictateShortcutEnabled", true) };
        Settings.Shared.Changed += key =>
        {
            if (key == "isDictateShortcutEnabled") { hotkeyRouter.IsDictateShortcutEnabled = Settings.Shared.GetBool(key, true); }
        };
        companion = new CompanionManager(Dispatcher, hotkeyRouter);
        mainWindow = new UI.MainWindow(companion);
        MainWindow = mainWindow;

        CreateTrayIcon();
        companion.OpenMainWindowRequested += (target, jobId) => Dispatcher.BeginInvoke(() =>
        {
            switch (target)
            {
                case "settings": mainWindow?.ShowSettings(BBSettingsSection.General); break;
                case "job": mainWindow?.ShowAgent(jobId); break;
                default: mainWindow?.ShowChat(); break;
            }
        });
        companion.JobFinished += ShowJobBanner;
        SystemEvents.PowerModeChanged += (_, powerArgs) =>
        {
            if (powerArgs.Mode == PowerModes.Resume) { BB.Jobs.JobStore.Shared.HandleWake(); }
        };
        hotkeyRouter.Install();
        companion.Start();

        // Load the text reader early so the first question is fast; voices load on demand.
        ScreenTextReader.Prewarm();
        LocalVoiceEngine.Shared.LoadIfInstalled();
        WhisperEngine.Shared.RefreshState();

        if (MainWindow is not null && (UI.MainWindow.NeedsSetup || !eventArgs.Args.Contains("--background")))
        {
            mainWindow.ShowAndActivate();
        }
        if (!UI.MainWindow.NeedsSetup)
        {
            // One Windows Hello check per launch unlocks the saved API keys.
            _ = UnlockKeysAsync();
        }
        StartupRegistration.RegisterIfNeeded();
        DownloadEnginesIfMissing();
        SystemEvents.SessionEnding += (_, _) => ShutdownCleanly();
    }

    /// <summary>
    /// Windows has no built-in speech recognition for Persian (or a fallback
    /// for English), so the web edition fetches the speech engine and voices
    /// in the background on first launch. The full edition already has them.
    /// </summary>
    private static void DownloadEnginesIfMissing()
    {
        if (WhisperEngine.Shared.State == EngineState.ModelMissing) { _ = WhisperEngine.Shared.DownloadModelAsync(); }
        if (LocalVoiceEngine.Shared.State == VoicePackState.NotInstalled) { _ = LocalVoiceEngine.Shared.DownloadAndInstallAsync(); }
    }

    private async Task UnlockKeysAsync()
    {
        await Task.Delay(400);
        var handle = mainWindow is null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle;
        await KeyStore.Shared.UnlockIfNeededAsync(handle);
    }

    private void CreateTrayIcon()
    {
        trayIcon = new Forms.NotifyIcon { Text = "Brains", Visible = true, Icon = TrayIconImage.Create(Theme.SystemTaskbarIsDark()) };
        trayIcon.MouseClick += (_, mouseArgs) =>
        {
            if (mouseArgs.Button == Forms.MouseButtons.Left) { Dispatcher.BeginInvoke(() => mainWindow?.ToggleVisibility()); }
        };
        SystemEvents.UserPreferenceChanged += (_, _) =>
        {
            if (trayIcon is not null) { trayIcon.Icon = TrayIconImage.Create(Theme.SystemTaskbarIsDark()); }
        };
        trayIcon.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(() => mainWindow?.ShowAgent(lastBannerJobId));
        RebuildTrayMenu();
        companion!.Changed += RebuildTrayMenu;
    }

    private Guid? lastBannerJobId;

    /// <summary>A Windows banner when a job finishes; clicking it opens the job.</summary>
    private void ShowJobBanner(BB.Jobs.Job job)
    {
        if (trayIcon is null || !Settings.Shared.GetBool("bbJobNotificationsEnabled", true)) { return; }
        lastBannerJobId = job.Id;
        var title = job.Status == BB.Jobs.JobStatus.Done ? "Job done" : "Job couldn't finish";
        trayIcon.ShowBalloonTip(5000, title, job.Title, Forms.ToolTipIcon.None);
    }

    private bool? trayMenuShowsClearArea;

    private void RebuildTrayMenu()
    {
        if (trayIcon is null || companion is null) { return; }
        var showsClearArea = companion.FocusRegion is not null;
        if (trayMenuShowsClearArea == showsClearArea && trayIcon.ContextMenuStrip is not null) { return; }
        trayMenuShowsClearArea = showsClearArea;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Brains", null, (_, _) => Dispatcher.BeginInvoke(() => mainWindow?.ShowAndActivate()));
        menu.Items.Add("New Job…", null, (_, _) => Dispatcher.BeginInvoke(() => mainWindow?.ShowAgent(null)));
        menu.Items.Add("Select an Area to Focus On  Ctrl+Win+S", null, (_, _) => Dispatcher.BeginInvoke(() => companion.BeginFocusRegionSelection()));
        if (showsClearArea) { menu.Items.Add("Look at the Whole Screen Again", null, (_, _) => Dispatcher.BeginInvoke(() => companion.ClearFocusRegion())); }
        menu.Items.Add("Settings…", null, (_, _) => Dispatcher.BeginInvoke(() => mainWindow?.ShowSettings(BBSettingsSection.General)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Talk Ctrl+Win · Dictate Right Ctrl · Write Alt+Win · Stop Esc") { Enabled = false });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit Brains", null, (_, _) => Dispatcher.BeginInvoke(ShutdownCleanly));
        var previousMenu = trayIcon.ContextMenuStrip;
        trayIcon.ContextMenuStrip = menu;
        previousMenu?.Dispose();
    }

    private bool isShuttingDown;

    private void ShutdownCleanly()
    {
        if (isShuttingDown) { return; }
        isShuttingDown = true;
        Log.Info("👋 BB quitting");
        hotkeyRouter?.Dispose();
        companion?.Shutdown();
        if (trayIcon is not null)
        {
            trayIcon.Visible = false;
            trayIcon.Dispose();
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs eventArgs)
    {
        if (!isShuttingDown)
        {
            hotkeyRouter?.Dispose();
            companion?.Shutdown();
            trayIcon?.Dispose();
        }
        singleInstanceMutex?.Dispose();
        showWindowEvent?.Dispose();
        base.OnExit(eventArgs);
    }
}

/// <summary>The brain glyph as the tray icon, white on dark taskbars and black on light ones.</summary>
public static class TrayIconImage
{
    public static Drawing.Icon Create(bool taskbarIsDark)
    {
        // A "B" badge — a solid circle with the letter cut out, like the logo on BB's shirt.
        const int size = 32;
        using var icon = new Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var tint = taskbarIsDark ? Drawing.Color.White : Drawing.Color.Black;
        using (var graphics = Drawing.Graphics.FromImage(icon))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.Clear(Drawing.Color.Transparent);
            using var circleBrush = new Drawing.SolidBrush(tint);
            graphics.FillEllipse(circleBrush, 1, 1, size - 2, size - 2);
            // Cut the letter out of the circle.
            graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            using var letterPath = new System.Drawing.Drawing2D.GraphicsPath();
            using var font = new Drawing.FontFamily("Segoe UI");
            letterPath.AddString("B", font, (int)Drawing.FontStyle.Bold, 22, new Drawing.RectangleF(0, 0, size, size),
                new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center, LineAlignment = Drawing.StringAlignment.Center });
            using var clearBrush = new Drawing.SolidBrush(Drawing.Color.Transparent);
            graphics.FillPath(clearBrush, letterPath);
        }
        return Drawing.Icon.FromHandle(icon.GetHicon());
    }
}

/// <summary>Start with Windows (HKCU Run), on by default like the Mac's login item.</summary>
public static class StartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BB";

    private static string LaunchCommand => $"\"{Environment.ProcessPath}\" --background";

    public static bool IsEnabled => Settings.Shared.GetBool("isOpenAtLoginEnabled", true);

    public static void SetEnabled(bool isEnabled)
    {
        Settings.Shared.Set("isOpenAtLoginEnabled", isEnabled);
        Apply(isEnabled);
    }

    public static void RegisterIfNeeded() => Apply(IsEnabled);

    private static void Apply(bool isEnabled)
    {
        try
        {
            using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (isEnabled) { runKey.SetValue(ValueName, LaunchCommand); }
            else if (runKey.GetValue(ValueName) is not null) { runKey.DeleteValue(ValueName); }
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't update the startup setting", exception);
        }
    }
}
