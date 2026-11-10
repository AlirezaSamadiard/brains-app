using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using BB.Infra;
using BB.Jobs;
using BB.Windows.Native;
using BB.Windows.Services;
using BB.Windows.UI;
using Drawing = System.Drawing;

namespace BB.Windows.Overlays;

/// <summary>
/// BB's home at the top of the screen (Mac: NotchIslandController). A black
/// capsule at the top center that shows what BB is doing — Listening,
/// Thinking, Speaking (with optional captions), running jobs — or a short
/// status like "Typed into Notepad", with an always-available Stop button.
/// When BB is idle a small notch tab sits at the top edge of the main
/// monitor; pointing at it opens the quick peek (Talk, Chat, New job and
/// recent jobs).
/// </summary>
public sealed class StatusIsland : OverlayWindow
{
    protected override bool IsClickThrough => false;

    public enum IslandContent { Hidden, Listening, Working, Speaking, Status, Caption, Job }

    private const double HandleWidth = 132;
    private const double HandleHeight = 7;
    private const double PeekWidth = 420;

    private readonly Border pill;
    private readonly Border handle;
    private readonly Border peekPanel;
    private readonly StackPanel peekJobList = new();
    private readonly TextBlock peekGreeting;
    private readonly MascotView mascot = new(16);
    private readonly TextBlock label;
    private readonly TextBlock subLabel;
    private readonly StackPanel waveform = new() { Orientation = Orientation.Horizontal, Height = 16, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly List<Rectangle> waveformBars = new();
    private readonly TextBlock keyHint;
    private readonly Button stopButton;
    private readonly DispatcherTimer waveformTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer peekOpenTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer peekCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private double audioLevel;
    private IslandContent currentContent = IslandContent.Hidden;
    private bool isPeekOpen;

    public Action? StopRequested { get; set; }
    public Action? TalkRequested { get; set; }
    public Action? ChatRequested { get; set; }
    public Action? SettingsRequested { get; set; }
    /// <summary>Opens the Agent tab on a job (null = New job).</summary>
    public Action<Guid?>? JobRequested { get; set; }

    public static bool IsQuickPeekEnabled
    {
        get => Settings.Shared.GetBool("bbNotchQuickPeek", true);
        set => Settings.Shared.Set("bbNotchQuickPeek", value);
    }

    public StatusIsland()
    {
        Height = 34;
        Width = 300;
        label = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = Ui.LatinFont, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        subLabel = new TextBlock { FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromArgb(153, 255, 255, 255)), FontFamily = Ui.LatinFont, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
        keyHint = new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), FontFamily = Ui.LatinFont, VerticalAlignment = VerticalAlignment.Center };

        for (var index = 0; index < 5; index++)
        {
            var bar = new Rectangle
            {
                Width = 2.5,
                Height = 3,
                RadiusX = 1.25,
                RadiusY = 1.25,
                Margin = new Thickness(index == 0 ? 0 : 2, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new LinearGradientBrush(Theme.Hex("#B9A8FF"), Theme.Hex("#4C8DFF"), 90),
            };
            waveformBars.Add(bar);
            waveform.Children.Add(bar);
        }
        waveformTimer.Tick += (_, _) =>
        {
            var time = Environment.TickCount64 / 1000.0;
            for (var index = 0; index < waveformBars.Count; index++)
            {
                var wobble = 0.55 + 0.45 * Math.Abs(Math.Sin(time * 8 + index * 1.1));
                waveformBars[index].Height = 3 + Math.Min(1, audioLevel * 3) * 13 * wobble;
            }
        };

        var stopFill = new Border { CornerRadius = new CornerRadius(11), Height = 22, Padding = new Thickness(9, 0, 9, 0), Background = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)) };
        stopFill.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Rectangle { Width = 7, Height = 7, RadiusX = 1.5, RadiusY = 1.5, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "Stop", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(5, 0, 0, 0), FontFamily = Ui.LatinFont, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        stopFill.MouseEnter += (_, _) => stopFill.Background = new SolidColorBrush(Color.FromArgb(77, 255, 255, 255));
        stopFill.MouseLeave += (_, _) => stopFill.Background = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
        stopButton = Ui.Clickable(stopFill, () => StopRequested?.Invoke());

        var grid = new Grid { Margin = new Thickness(16, 0, 12, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var mascotHolder = new Grid { Width = 24, Height = 24, Children = { mascot }, VerticalAlignment = VerticalAlignment.Center };
        var labelRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, waveform } };
        var middle = new StackPanel { Margin = new Thickness(10, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Children = { labelRow, subLabel } };
        var trailing = new Grid { Children = { keyHint, stopButton }, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(trailing, 2);
        grid.Children.Add(mascotHolder);
        grid.Children.Add(middle);
        grid.Children.Add(trailing);

        pill = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(17), Child = grid, Height = 34 };
        pill.MouseLeftButtonUp += (_, _) =>
        {
            if (currentContent == IslandContent.Job) { JobRequested?.Invoke(JobStore.Shared.ActiveJobs.FirstOrDefault()?.Id); }
        };

        // The small notch tab shown while BB is idle.
        handle = new Border
        {
            Background = Brushes.Black,
            CornerRadius = new CornerRadius(0, 0, 6, 6),
            Width = HandleWidth,
            Height = HandleHeight,
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand,
        };

        peekGreeting = new TextBlock { FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brushes.White, FontFamily = Ui.LatinFont };
        peekPanel = BuildPeekPanel();

        peekOpenTimer.Tick += (_, _) =>
        {
            peekOpenTimer.Stop();
            if (currentContent == IslandContent.Hidden) { OpenPeek(); }
        };
        peekCloseTimer.Tick += (_, _) =>
        {
            peekCloseTimer.Stop();
            ClosePeek();
        };
        MouseEnter += (_, _) =>
        {
            peekCloseTimer.Stop();
            if (!isPeekOpen && currentContent == IslandContent.Hidden && IsQuickPeekEnabled) { peekOpenTimer.Start(); }
        };
        MouseLeave += (_, _) =>
        {
            peekOpenTimer.Stop();
            if (isPeekOpen) { peekCloseTimer.Start(); }
        };
        handle.MouseLeftButtonUp += (_, _) =>
        {
            ClosePeek();
            ChatRequested?.Invoke();
        };

        base.Content = pill;
        JobStore.Shared.Changed += () => Dispatcher.BeginInvoke(() => { if (isPeekOpen) { RefreshPeekJobs(); } });
    }

    public void SetAudioLevel(double level) => audioLevel = level;

    public void Update(IslandContent content, string text, string keyHintText = "", string subText = "")
    {
        currentContent = content;
        if (content == IslandContent.Hidden)
        {
            waveformTimer.Stop();
            mascot.Mood = MascotMood.Idle;
            if (!isPeekOpen) { ShowHandleOrHide(); }
            return;
        }

        if (isPeekOpen) { isPeekOpen = false; }
        base.Content = pill;
        label.Text = text;
        label.TextWrapping = content == IslandContent.Caption ? TextWrapping.Wrap : TextWrapping.NoWrap;
        label.MaxHeight = content == IslandContent.Caption ? 38 : double.PositiveInfinity;
        label.FontFamily = Ui.IsPersianCharacter(text.FirstOrDefault(char.IsLetter)) ? Ui.PersianFont : Ui.LatinFont;
        label.FontSize = content == IslandContent.Caption ? 13 : 12;
        label.FontWeight = content == IslandContent.Caption ? FontWeights.Medium : FontWeights.SemiBold;
        label.Foreground = new SolidColorBrush(content is IslandContent.Working or IslandContent.Speaking ? Color.FromArgb(230, 255, 255, 255) : Colors.White);
        subLabel.Text = subText;
        subLabel.Visibility = content == IslandContent.Job ? Visibility.Visible : Visibility.Collapsed;
        waveform.Visibility = content == IslandContent.Listening ? Visibility.Visible : Visibility.Collapsed;
        if (content == IslandContent.Listening) { waveformTimer.Start(); } else { waveformTimer.Stop(); }
        keyHint.Text = keyHintText;
        keyHint.Visibility = content == IslandContent.Listening ? Visibility.Visible : Visibility.Collapsed;
        stopButton.Visibility = content is IslandContent.Working or IslandContent.Speaking or IslandContent.Caption ? Visibility.Visible : Visibility.Collapsed;
        pill.Cursor = content == IslandContent.Job ? Cursors.Hand : null;
        mascot.Mood = content switch
        {
            IslandContent.Listening => MascotMood.Listening,
            IslandContent.Working or IslandContent.Job => MascotMood.Thinking,
            IslandContent.Speaking or IslandContent.Caption => MascotMood.Talking,
            _ => MascotMood.Idle,
        };

        var (targetWidth, targetHeight) = content switch
        {
            IslandContent.Status => (Math.Min(460, Math.Max(240, text.Length * 7.4 + 80)), 34.0),
            IslandContent.Caption => (540.0, text.Length > 60 ? 56.0 : 38.0),
            IslandContent.Job => (420.0, 44.0),
            _ => (300.0, 34.0),
        };
        pill.Height = targetHeight;
        pill.CornerRadius = new CornerRadius(Math.Min(17, targetHeight / 2));
        PlaceOnActiveMonitor(targetWidth, targetHeight, topMargin: 8);
        if (!IsVisible)
        {
            ShowWithoutActivating();
            pill.Opacity = 0;
            pill.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        }
    }

    /// <summary>Re-applies the idle look (after the quick-peek setting changes).</summary>
    public void RefreshIdle()
    {
        if (currentContent == IslandContent.Hidden && !isPeekOpen) { ShowHandleOrHide(); }
    }

    private void ShowHandleOrHide()
    {
        if (!IsQuickPeekEnabled)
        {
            if (IsVisible) { Hide(); }
            return;
        }
        base.Content = handle;
        PlaceOnPrimaryMonitor(HandleWidth, HandleHeight);
        if (!IsVisible) { ShowWithoutActivating(); }
    }

    // MARK: Quick peek

    private Border BuildPeekPanel()
    {
        var settingsButton = Ui.Clickable(
            new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
                Child = new TextBlock { Text = "", FontFamily = Ui.IconFont, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            },
            () => { ClosePeek(); SettingsRequested?.Invoke(); }, "Settings");

        var header = new Grid { Height = 34 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var peekMascot = new Grid { Width = 28, Height = 28, Children = { new MascotView(18) }, VerticalAlignment = VerticalAlignment.Center };
        var headerText = new StackPanel
        {
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                peekGreeting,
                new TextBlock { Text = "Hold Ctrl + Win to talk · say “Brains agent, …” for a job", FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), FontFamily = Ui.LatinFont },
            },
        };
        Grid.SetColumn(headerText, 1);
        Grid.SetColumn(settingsButton, 2);
        header.Children.Add(peekMascot);
        header.Children.Add(headerText);
        header.Children.Add(settingsButton);

        var actions = new UniformGrid { Columns = 3, Height = 32, Margin = new Thickness(0, 10, 0, 10) };
        actions.Children.Add(PeekAction("", "Talk", () => { ClosePeek(); TalkRequested?.Invoke(); }));
        actions.Children.Add(PeekAction("", "Chat", () => { ClosePeek(); ChatRequested?.Invoke(); }));
        actions.Children.Add(PeekAction("", "New job", () => { ClosePeek(); JobRequested?.Invoke(null); }));

        return new Border
        {
            Background = Brushes.Black,
            CornerRadius = new CornerRadius(0, 0, 22, 22),
            Padding = new Thickness(22, 12, 22, 14),
            Width = PeekWidth,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Children = { header, actions, peekJobList } },
        };
    }

    private static FrameworkElement PeekAction(string glyph, string title, Action onClick)
    {
        var fill = new Border
        {
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(4, 0, 4, 0),
            Background = new SolidColorBrush(Color.FromArgb(33, 255, 255, 255)),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 11, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = Ui.LatinFont, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        fill.MouseEnter += (_, _) => fill.Background = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255));
        fill.MouseLeave += (_, _) => fill.Background = new SolidColorBrush(Color.FromArgb(33, 255, 255, 255));
        return Ui.Clickable(fill, onClick);
    }

    private void RefreshPeekJobs()
    {
        peekJobList.Children.Clear();
        var jobs = JobStore.Shared.Jobs.Take(3).ToList();
        if (jobs.Count == 0)
        {
            peekJobList.Children.Add(new TextBlock
            {
                Text = "No jobs yet. Brains can research, write files and run routines for you.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(128, 255, 255, 255)),
                FontFamily = Ui.LatinFont,
                Margin = new Thickness(4, 4, 0, 4),
            });
            return;
        }
        foreach (var job in jobs)
        {
            var row = new Grid { Height = 34 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(JobColors.Status(job.Status)), VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = job.Title,
                FontSize = 12,
                FontWeight = job.IsUnread && !job.IsActive ? FontWeights.Bold : FontWeights.Medium,
                Foreground = Brushes.White,
                FontFamily = Ui.IsPersianCharacter(job.Title.FirstOrDefault(char.IsLetter)) ? Ui.PersianFont : Ui.LatinFont,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 6, 0),
            };
            var when = new TextBlock
            {
                Text = job.IsActive ? "working" : RelativeTime.Short(job.UpdatedAt),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255)),
                FontFamily = Ui.LatinFont,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(title, 1);
            Grid.SetColumn(when, 2);
            row.Children.Add(dot);
            row.Children.Add(title);
            row.Children.Add(when);
            var fill = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 0, 4),
                Background = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
                Child = row,
            };
            var jobId = job.Id;
            peekJobList.Children.Add(Ui.Clickable(fill, () => { ClosePeek(); JobRequested?.Invoke(jobId); }));
        }
    }

    private void OpenPeek()
    {
        isPeekOpen = true;
        peekGreeting.Text = $"{Greeting()}, {FirstName()}";
        RefreshPeekJobs();
        base.Content = peekPanel;
        var height = 12 + 34 + 52 + Math.Max(1, Math.Min(3, JobStore.Shared.Jobs.Count)) * 38 + 14;
        PlaceOnPrimaryMonitor(PeekWidth, height);
        peekPanel.Opacity = 0;
        peekPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        if (!IsVisible) { ShowWithoutActivating(); }
    }

    private void ClosePeek()
    {
        if (!isPeekOpen) { return; }
        isPeekOpen = false;
        if (currentContent == IslandContent.Hidden) { ShowHandleOrHide(); }
    }

    private static string Greeting() => DateTime.Now.Hour switch
    {
        >= 5 and < 12 => "Morning",
        >= 12 and < 17 => "Afternoon",
        >= 17 and < 22 => "Evening",
        _ => "Late night",
    };

    private static string FirstName()
    {
        var name = Environment.UserName;
        return name.Length == 0 ? "there" : char.ToUpperInvariant(name[0]) + name[1..];
    }

    // MARK: Placement

    private void PlaceOnActiveMonitor(double widthInPoints, double heightInPoints, double topMargin)
    {
        Win32.GetCursorPos(out var cursor);
        var monitor = ScreenCapture.MonitorBounds().FirstOrDefault(bounds => bounds.Contains(cursor.X, cursor.Y));
        if (monitor.IsEmpty) { monitor = ScreenCapture.MonitorBounds().First(); }
        Place(monitor, widthInPoints, heightInPoints, topMargin);
    }

    private void PlaceOnPrimaryMonitor(double widthInPoints, double heightInPoints)
    {
        var monitor = ScreenCapture.MonitorBounds().FirstOrDefault(bounds => bounds.Left == 0 && bounds.Top == 0);
        if (monitor.IsEmpty) { monitor = ScreenCapture.MonitorBounds().First(); }
        Place(monitor, widthInPoints, heightInPoints, topMargin: 0);
    }

    private void Place(Drawing.Rectangle monitor, double widthInPoints, double heightInPoints, double topMargin)
    {
        var scale = Win32.ScaleAt(monitor.Left + monitor.Width / 2, monitor.Top + 10);
        Width = widthInPoints;
        Height = heightInPoints;
        var physicalWidth = (int)(widthInPoints * scale);
        var physicalHeight = (int)(heightInPoints * scale);
        PlacePhysical(new Drawing.Rectangle(monitor.Left + (monitor.Width - physicalWidth) / 2, monitor.Top + (int)(topMargin * scale), physicalWidth, physicalHeight));
    }
}

/// <summary>Status dot colors shared by the island and the Agent tab.</summary>
public static class JobColors
{
    public static Color Status(JobStatus status) => status switch
    {
        JobStatus.Running => Theme.Hex("#FFB224"),
        JobStatus.Done => Theme.Hex("#34D399"),
        JobStatus.Failed => Theme.Hex("#E5484D"),
        _ => Theme.Hex("#8A8A96"),
    };
}

/// <summary>"Now", "5m", "2h", "3d" — like the Mac's RelativeTimeFormatter.</summary>
public static class RelativeTime
{
    public static string Short(DateTime date)
    {
        var elapsed = DateTime.Now - date;
        if (elapsed.TotalMinutes < 1) { return "Now"; }
        if (elapsed.TotalHours < 1) { return $"{(int)elapsed.TotalMinutes}m"; }
        if (elapsed.TotalDays < 1) { return $"{(int)elapsed.TotalHours}h"; }
        return $"{(int)elapsed.TotalDays}d";
    }
}
