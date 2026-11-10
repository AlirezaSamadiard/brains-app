using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BB.Agents;
using BB.Chat;
using BB.Jobs;
using BB.Windows.Overlays;

namespace BB.Windows.UI;

/// <summary>
/// The Agent side of the main window (Mac: AgentJobsView): give BB a job,
/// watch its steps live, read the result, open its files, follow up, and
/// manage routines.
/// </summary>
public sealed class AgentJobsView : Grid
{
    private readonly StackPanel jobList = new();
    private readonly Border detailHost = new();
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Guid? shownDetailJobId;
    private string shownDetailSignature = "";
    private List<string> pendingAttachments = new();

    public AgentJobsView()
    {
        Margin = new Thickness(0, 44, 0, 0);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Children.Add(BuildListColumn());
        var divider = new Border();
        divider.SetResourceReference(Border.BackgroundProperty, "Hairline");
        SetColumn(divider, 1);
        Children.Add(divider);
        SetColumn(detailHost, 2);
        Children.Add(detailHost);

        refreshTimer.Tick += (_, _) =>
        {
            refreshTimer.Stop();
            Refresh();
        };
        void OnStoreChanged() => Dispatcher.BeginInvoke(() => { if (!refreshTimer.IsEnabled) { refreshTimer.Start(); } });
        void OnLiveAnswerChanged(Guid _) => OnStoreChanged();
        JobStore.Shared.Changed += OnStoreChanged;
        JobRunner.Shared.LiveAnswerChanged += OnLiveAnswerChanged;
        Unloaded += (_, _) =>
        {
            JobStore.Shared.Changed -= OnStoreChanged;
            JobRunner.Shared.LiveAnswerChanged -= OnLiveAnswerChanged;
        };
        Refresh();
    }

    public void ShowJob(Guid? jobId)
    {
        JobStore.Shared.SelectedJobId = jobId;
        if (jobId is { } id) { JobStore.Shared.MarkRead(id); }
        Refresh();
    }

    private void Refresh()
    {
        RefreshList();
        var selectedJob = JobStore.Shared.SelectedJobId is { } selectedId ? JobStore.Shared.Get(selectedId) : null;
        if (selectedJob is null)
        {
            if (shownDetailJobId is not null || detailHost.Child is null)
            {
                shownDetailJobId = null;
                detailHost.Child = BuildNewJobView();
            }
            return;
        }
        var signature = $"{selectedJob.Status}|{selectedJob.Steps.Count}|{selectedJob.Result.Length}|{selectedJob.CreatedFiles.Count}|{JobRunner.Shared.LiveAnswer(selectedJob.Id)?.Length}";
        if (shownDetailJobId == selectedJob.Id && signature == shownDetailSignature) { return; }
        shownDetailJobId = selectedJob.Id;
        shownDetailSignature = signature;
        detailHost.Child = BuildDetailView(selectedJob);
    }

    // ——— List ———

    private UIElement BuildListColumn()
    {
        var newJobLabel = Ui.Text("New job", 13, FontWeights.SemiBold, "ButtonLabel");
        newJobLabel.VerticalAlignment = VerticalAlignment.Center;
        var newJobBox = Ui.Box(Ui.Row(8, Ui.Icon(Glyph.Add, 12, "ButtonLabel"), newJobLabel), "PillBottom", 12);
        newJobBox.Height = 36;
        newJobBox.Padding = new Thickness(14, 0, 14, 0);
        var newJobButton = Ui.Clickable(newJobBox, () => ShowJob(null));
        newJobButton.Margin = new Thickness(12, 0, 12, 10);
        DockPanel.SetDock(newJobButton, Dock.Top);

        var clear = Ui.Clickable(Ui.Text("Clear finished jobs", 11, FontWeights.Medium, "TextTertiary"), () => JobStore.Shared.ClearFinishedJobs());
        clear.Margin = new Thickness(12);
        clear.HorizontalAlignment = HorizontalAlignment.Left;
        DockPanel.SetDock(clear, Dock.Bottom);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = jobList, Padding = new Thickness(8, 0, 8, 0) };
        return new DockPanel { LastChildFill = true, Children = { newJobButton, clear, scroll } };
    }

    private void RefreshList()
    {
        jobList.Children.Clear();
        var routines = JobStore.Shared.Routines;
        if (routines.Count > 0)
        {
            jobList.Children.Add(SectionLabel("ROUTINES"));
            foreach (var routine in routines) { jobList.Children.Add(RoutineRow(routine)); }
        }
        var jobs = JobStore.Shared.Jobs;
        jobList.Children.Add(SectionLabel(jobs.Count == 0 ? "NO JOBS YET" : "JOBS"));
        foreach (var job in jobs) { jobList.Children.Add(JobRow(job, job.Id == JobStore.Shared.SelectedJobId)); }
    }

    private static TextBlock SectionLabel(string text)
    {
        var label = Ui.Text(text, 10, FontWeights.Bold, "TextTertiary");
        label.Margin = new Thickness(8, 10, 0, 4);
        return label;
    }

    private FrameworkElement JobRow(Job job, bool isSelected)
    {
        var title = Ui.Text("", 13, job.IsUnread && !job.IsActive ? FontWeights.Bold : FontWeights.Medium, "TextPrimary");
        Ui.SetMixedText(title, job.Title);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var subtitle = Ui.Text(Subtitle(job), 11, FontWeights.Normal, "TextTertiary");
        subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        var dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(JobColors.Status(job.Status)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

        var titleRow = new Grid();
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.Children.Add(title);
        SetColumn(dot, 1);
        titleRow.Children.Add(dot);

        var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0), Children = { titleRow, subtitle } };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(AgentAvatar.Create(job.Agent, 26));
        SetColumn(text, 1);
        row.Children.Add(text);

        var box = Ui.Box(row, isSelected ? "RowSelected" : "Transparent", 10);
        box.Padding = new Thickness(8);
        if (!isSelected) { Ui.HoverFill(box, "Transparent", "RowHover"); }
        var jobId = job.Id;
        return Ui.Clickable(box, () => ShowJob(jobId));
    }

    private static string Subtitle(Job job) => job.Status switch
    {
        JobStatus.Queued => "Waiting…",
        JobStatus.Running => job.Steps.LastOrDefault()?.Text ?? "Starting…",
        JobStatus.Done => (job.CreatedFiles.Count == 0 ? "" : $"{job.CreatedFiles.Count} file{(job.CreatedFiles.Count == 1 ? "" : "s")} · ") + RelativeTime.Short(job.UpdatedAt),
        JobStatus.Failed => "Couldn't finish · " + RelativeTime.Short(job.UpdatedAt),
        _ => "Stopped · " + RelativeTime.Short(job.UpdatedAt),
    };

    private FrameworkElement RoutineRow(Routine routine)
    {
        var icon = Ui.Box(Ui.Icon("", 11, "TextSecondary"), "SubtleFill", 13);
        icon.Width = 26;
        icon.Height = 26;
        var title = Ui.Text(routine.Title, 13, FontWeights.Medium, "TextPrimary");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var subtitle = Ui.Text(routine.IsPaused ? "Paused" : routine.ScheduleText, 11, FontWeights.Normal, "TextTertiary");
        var more = Ui.Clickable(Ui.Icon("", 12, "TextTertiary"), () => { }, "Routine options");
        var menu = new ContextMenu();
        var pause = new MenuItem { Header = routine.IsPaused ? "Resume" : "Pause" };
        pause.Click += (_, _) => JobStore.Shared.SetRoutinePaused(routine.Id, !routine.IsPaused);
        var runNow = new MenuItem { Header = "Run now" };
        runNow.Click += (_, _) => JobStore.Shared.RunRoutineNow(routine.Id);
        var delete = new MenuItem { Header = "Delete" };
        delete.Click += (_, _) => JobStore.Shared.DeleteRoutine(routine.Id);
        menu.Items.Add(pause);
        menu.Items.Add(runNow);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.IsOpen = true; };

        var row = new Grid { Margin = new Thickness(8, 6, 8, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0), Children = { title, subtitle } };
        SetColumn(text, 1);
        SetColumn(more, 2);
        row.Children.Add(icon);
        row.Children.Add(text);
        row.Children.Add(more);
        return row;
    }

    // ——— New job ———

    private UIElement BuildNewJobView()
    {
        var agent = ConversationStore.Shared.ActiveAgent;
        var center = new StackPanel { MaxWidth = 620, Margin = new Thickness(28, 24, 28, 30) };
        center.Children.Add(new Grid { Width = 140, Height = 130, Children = { new MascotView(90) }, HorizontalAlignment = HorizontalAlignment.Center });
        var title = Ui.Text(agent == BBAgent.BB ? "Give Brains a job" : $"Give {BBAgentInfo.Details(agent).DisplayName} a job", 26, FontWeights.Bold, "TextPrimary");
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 6, 0, 0);
        center.Children.Add(title);
        var subtitle = Ui.Text("It works in the background: searches the web, reads pages and your files, writes reports and tables, and sets up routines. You'll get a ping when it's done.", 13, FontWeights.Normal, "TextSecondary", wrap: true);
        subtitle.TextAlignment = TextAlignment.Center;
        subtitle.MaxWidth = 480;
        subtitle.Margin = new Thickness(0, 6, 0, 22);
        center.Children.Add(subtitle);

        var textBox = NewTextBox();
        var placeholder = Ui.Text("", 14, FontWeights.Normal, "TextTertiary");
        Ui.SetMixedText(placeholder, "Describe the job… · کاری که باید انجام بشه رو بنویس");
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        textBox.TextChanged += (_, _) => placeholder.Visibility = textBox.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;

        var attachmentsRow = new WrapPanel { Margin = new Thickness(8, 0, 0, 6) };
        void RefreshAttachments()
        {
            attachmentsRow.Children.Clear();
            foreach (var file in pendingAttachments)
            {
                var chipText = Ui.Text(System.IO.Path.GetFileName(file), 11, FontWeights.Medium, "TextSecondary");
                var remove = Ui.Clickable(Ui.Icon(Glyph.Cancel, 8, "TextSecondary"), () => { pendingAttachments.Remove(file); RefreshAttachments(); });
                remove.Margin = new Thickness(5, 0, 0, 0);
                var chip = Ui.Box(Ui.Row(4, chipText, remove), "SubtleFill", 11);
                chip.Height = 22;
                chip.Padding = new Thickness(8, 0, 8, 0);
                chip.Margin = new Thickness(0, 0, 6, 0);
                attachmentsRow.Children.Add(chip);
            }
            attachmentsRow.Visibility = pendingAttachments.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        RefreshAttachments();

        void Start()
        {
            var prompt = textBox.Text.Trim();
            if (prompt.Length == 0) { return; }
            var jobId = JobRunner.Shared.StartJob(prompt, ConversationStore.Shared.ActiveAgent, attachedFiles: pendingAttachments.ToList());
            pendingAttachments = new();
            ShowJob(jobId);
        }
        textBox.PreviewKeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { eventArgs.Handled = true; Start(); }
        };

        var attach = Ui.Clickable(new Border { Width = 30, Height = 30, Background = Brushes.Transparent, Child = Ui.Icon("", 13, "TextSecondary") }, () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Attach files" };
            if (dialog.ShowDialog() == true)
            {
                foreach (var file in dialog.FileNames.Where(file => !pendingAttachments.Contains(file))) { pendingAttachments.Add(file); }
                RefreshAttachments();
            }
        }, "Attach files (PDF, text, Word, CSV…)");
        attach.VerticalAlignment = VerticalAlignment.Bottom;

        var startLabel = Ui.Text("Start", 13, FontWeights.SemiBold, "ButtonLabel");
        startLabel.VerticalAlignment = VerticalAlignment.Center;
        var startBox = Ui.Box(Ui.Row(5, Ui.Icon(Glyph.Sparkles, 11, "ButtonLabel"), startLabel), "PillBottom", 15);
        startBox.Height = 30;
        startBox.Padding = new Thickness(12, 0, 12, 0);
        var startButton = Ui.Clickable(startBox, Start);
        startButton.VerticalAlignment = VerticalAlignment.Bottom;

        var editor = new Grid { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Children = { placeholder, textBox } };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(attach);
        SetColumn(editor, 1);
        SetColumn(startButton, 2);
        row.Children.Add(editor);
        row.Children.Add(startButton);
        var composer = Ui.Box(new StackPanel { Children = { attachmentsRow, row } }, "CardBackground", 18, "Hairline");
        composer.Padding = new Thickness(8);
        composer.AllowDrop = true;
        composer.Drop += (_, eventArgs) =>
        {
            if (eventArgs.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var file in files.Where(file => !pendingAttachments.Contains(file))) { pendingAttachments.Add(file); }
                RefreshAttachments();
            }
        };
        center.Children.Add(composer);

        var tip = Ui.Text("Tip: hold Ctrl + Win and say “Brains agent, …” to start a job by voice.", 11, FontWeights.Normal, "TextTertiary");
        tip.HorizontalAlignment = HorizontalAlignment.Center;
        tip.Margin = new Thickness(0, 8, 0, 22);
        center.Children.Add(tip);

        foreach (var (glyph, example) in new[]
        {
            (Glyph.Search, "Research the top 5 AI screen assistants and compare their prices in a table"),
            ("", "Write a one-page launch plan for Brains and save it as a file"),
            (Glyph.Sun, "Every morning at 8:30, brief me on the weather in Tehran and the top tech news"),
            ("", "یه برنامه سفر سه روزه برای اصفهان بنویس و ذخیره‌ش کن"),
        })
        {
            var exampleText = Ui.Text("", 13, FontWeights.Normal, "TextPrimary", wrap: true);
            Ui.SetMixedText(exampleText, example);
            var exampleRow = new Grid();
            exampleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            exampleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            exampleRow.Children.Add(Ui.Icon(glyph, 12, "TextSecondary"));
            SetColumn(exampleText, 1);
            exampleRow.Children.Add(exampleText);
            var exampleBox = Ui.Box(exampleRow, "SubtleFill", 12);
            exampleBox.Padding = new Thickness(14, 10, 14, 10);
            exampleBox.Margin = new Thickness(0, 0, 0, 8);
            Ui.HoverFill(exampleBox, "SubtleFill", "SubtleFillStrong");
            center.Children.Add(Ui.Clickable(exampleBox, () => { textBox.Text = example; textBox.CaretIndex = example.Length; textBox.Focus(); }));
        }

        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = center };
    }

    private static TextBox NewTextBox()
    {
        var textBox = new TextBox
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = Ui.LatinFont,
            FontSize = 14,
            Padding = new Thickness(0),
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
            MinHeight = 22,
            MaxHeight = 120,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Center,
            FocusVisualStyle = null,
        };
        textBox.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        textBox.SetResourceReference(TextBoxBase.CaretBrushProperty, "TextPrimary");
        textBox.TextChanged += (_, _) =>
        {
            var firstLetter = textBox.Text.FirstOrDefault(char.IsLetter);
            var isPersian = Ui.IsPersianCharacter(firstLetter);
            textBox.FontFamily = isPersian ? Ui.PersianFont : Ui.LatinFont;
            textBox.FlowDirection = isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        };
        return textBox;
    }

    // ——— Detail ———

    private UIElement BuildDetailView(Job job)
    {
        var dock = new DockPanel();

        // Header
        var header = new Grid { Margin = new Thickness(20, 12, 20, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(AgentAvatar.Create(job.Agent, 30));
        var headerTitle = Ui.Text("", 15, FontWeights.SemiBold, "TextPrimary");
        Ui.SetMixedText(headerTitle, job.Title);
        headerTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        var statusRow = Ui.Row(6,
            new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(JobColors.Status(job.Status)), VerticalAlignment = VerticalAlignment.Center },
            Ui.Text(StatusText(job), 11, FontWeights.Normal, "TextTertiary"));
        var titleStack = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { headerTitle, statusRow } };
        SetColumn(titleStack, 1);
        header.Children.Add(titleStack);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (job.IsActive)
        {
            buttons.Children.Add(HeaderButton("Stop", Glyph.Stop, () => JobRunner.Shared.Cancel(job.Id)));
        }
        else
        {
            if (job.Status != JobStatus.Done) { buttons.Children.Add(HeaderButton("Retry", "", () => JobRunner.Shared.Retry(job.Id))); }
            buttons.Children.Add(HeaderButton("Copy", Glyph.Copy, () => { try { Clipboard.SetText(job.Result); } catch { } }));
            buttons.Children.Add(HeaderButton("Delete", "", () => JobStore.Shared.DeleteJob(job.Id)));
        }
        SetColumn(buttons, 2);
        header.Children.Add(buttons);
        var headerDivider = new Border { Height = 1 };
        headerDivider.SetResourceReference(Border.BackgroundProperty, "Hairline");
        var headerBlock = new StackPanel { Children = { header, headerDivider } };
        DockPanel.SetDock(headerBlock, Dock.Top);
        dock.Children.Add(headerBlock);

        // Follow-up composer
        if (!job.IsActive)
        {
            var followUpBox = NewTextBox();
            var followUpPlaceholder = Ui.Text("Follow up on this job…", 14, FontWeights.Normal, "TextTertiary");
            followUpPlaceholder.IsHitTestVisible = false;
            followUpPlaceholder.VerticalAlignment = VerticalAlignment.Center;
            followUpBox.TextChanged += (_, _) => followUpPlaceholder.Visibility = followUpBox.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            void Send()
            {
                var text = followUpBox.Text;
                followUpBox.Text = "";
                JobRunner.Shared.SendFollowUp(text, job.Id);
            }
            followUpBox.PreviewKeyDown += (_, eventArgs) =>
            {
                if (eventArgs.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { eventArgs.Handled = true; Send(); }
            };
            var arrow = Ui.Icon(Glyph.ArrowUp, 13, "ButtonLabel");
            var sendCircle = Ui.Box(arrow, "PillBottom", 15);
            sendCircle.Width = 30;
            sendCircle.Height = 30;
            var send = Ui.Clickable(sendCircle, Send);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { followUpPlaceholder, followUpBox } });
            SetColumn(send, 1);
            row.Children.Add(send);
            var composer = Ui.Box(row, "CardBackground", 18, "Hairline");
            composer.Padding = new Thickness(16, 8, 8, 8);
            composer.Margin = new Thickness(24, 0, 24, 16);
            composer.MaxWidth = 760;
            DockPanel.SetDock(composer, Dock.Bottom);
            dock.Children.Add(composer);
        }

        // Body
        var body = new StackPanel { MaxWidth = 760, Margin = new Thickness(24) };
        var promptText = Ui.Text("", 14, FontWeights.Normal, "UserBubbleText", wrap: true);
        Ui.SetMixedText(promptText, job.Prompt);
        var promptBubble = Ui.Box(promptText, "UserBubble", 16);
        promptBubble.Padding = new Thickness(14, 10, 14, 10);
        promptBubble.HorizontalAlignment = HorizontalAlignment.Right;
        promptBubble.Margin = new Thickness(60, 0, 0, 18);
        body.Children.Add(promptBubble);
        body.Children.Add(StepsCard(job));
        var answerText = !job.IsActive && job.Result.Length > 0 ? job.Result : (job.IsActive ? JobRunner.Shared.LiveAnswer(job.Id) : null);
        if (!string.IsNullOrEmpty(answerText))
        {
            // Finished answer, or the answer as it's being written.
            var result = MarkdownBlocks(answerText);
            result.Margin = new Thickness(0, 18, 0, 0);
            body.Children.Add(result);
        }
        if (job.CreatedFiles.Count > 0) { body.Children.Add(FilesCard(job)); }
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        dock.Children.Add(scroll);
        if (job.IsActive) { Dispatcher.BeginInvoke(() => scroll.ScrollToEnd(), DispatcherPriority.Loaded); }
        return dock;
    }

    private static FrameworkElement HeaderButton(string title, string glyph, Action onClick)
    {
        var label = Ui.Text(title, 12, FontWeights.SemiBold, "TextSecondary");
        label.VerticalAlignment = VerticalAlignment.Center;
        var box = Ui.Box(Ui.Row(5, Ui.Icon(glyph, 11, "TextSecondary"), label), "SubtleFill", 14);
        box.Height = 28;
        box.Padding = new Thickness(10, 0, 10, 0);
        box.Margin = new Thickness(6, 0, 0, 0);
        return Ui.Clickable(box, onClick);
    }

    private static string StatusText(Job job) => job.Status switch
    {
        JobStatus.Queued => "Waiting for a free slot…",
        JobStatus.Running => $"Working… {job.Steps.Count(step => step.Kind == JobStepKind.Tool)} steps so far",
        JobStatus.Done => "Done · " + RelativeTime.Short(job.UpdatedAt),
        JobStatus.Failed => "Couldn't finish",
        _ => "Stopped",
    };

    private static FrameworkElement StepsCard(Job job)
    {
        var panel = new StackPanel();
        panel.Children.Add(Ui.Text(job.IsActive ? "Working on it" : "What Brains did", 12, FontWeights.Bold, "TextSecondary"));
        var steps = job.Steps.Where(step => step.Kind != JobStepKind.Result).ToList();
        if (!job.IsActive && steps.Count > 8) { steps = steps.TakeLast(8).ToList(); }
        foreach (var step in steps)
        {
            var glyph = step.Kind switch
            {
                JobStepKind.Thought => "",
                JobStepKind.Error => Glyph.Warning,
                _ when step.Text.StartsWith("Searching", StringComparison.Ordinal) => Glyph.Search,
                _ when step.Text.StartsWith("Saving", StringComparison.Ordinal) => Glyph.Download,
                _ when step.Text.StartsWith("Reading", StringComparison.Ordinal) => "",
                _ when step.Text.StartsWith("Remembering", StringComparison.Ordinal) => Glyph.Brain,
                _ => "",
            };
            var icon = Ui.Icon(glyph, 10, step.Kind == JobStepKind.Error ? "Destructive" : "TextTertiary");
            icon.Width = 18;
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 3, 6, 0);
            var text = Ui.Text("", 12, FontWeights.Normal, step.Kind == JobStepKind.Thought ? "TextSecondary" : "TextPrimary", wrap: true);
            Ui.SetMixedText(text, step.Text);
            if (step.Kind == JobStepKind.Thought) { text.FontStyle = FontStyles.Italic; }
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(icon);
            SetColumn(text, 1);
            row.Children.Add(text);
            panel.Children.Add(row);
        }
        if (job.IsActive)
        {
            var thinking = Ui.Text(steps.Count == 0 ? "Planning…" : "Thinking…", 12, FontWeights.Normal, "TextTertiary");
            thinking.Margin = new Thickness(24, 8, 0, 0);
            panel.Children.Add(thinking);
        }
        var card = Ui.Box(panel, "SubtleFill", 14);
        card.Padding = new Thickness(14);
        return card;
    }

    private static FrameworkElement FilesCard(Job job)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        panel.Children.Add(Ui.Text("Files", 12, FontWeights.Bold, "TextSecondary"));
        foreach (var file in job.CreatedFiles)
        {
            var name = Ui.Text(System.IO.Path.GetFileName(file), 13, FontWeights.Medium, "TextPrimary");
            name.VerticalAlignment = VerticalAlignment.Center;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var open = Ui.Clickable(Ui.Text("Open", 12, FontWeights.SemiBold, "AccentText"), () => OpenPath(file));
            open.Margin = new Thickness(12, 0, 0, 0);
            var reveal = Ui.Clickable(Ui.Text("Show in folder", 12, FontWeights.Medium, "TextTertiary"), () =>
            {
                try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\""); } catch { }
            });
            reveal.Margin = new Thickness(12, 0, 0, 0);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = Ui.Icon("", 16, "TextSecondary");
            icon.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(icon);
            SetColumn(name, 1);
            SetColumn(open, 2);
            SetColumn(reveal, 3);
            row.Children.Add(name);
            row.Children.Add(open);
            row.Children.Add(reveal);
            var box = Ui.Box(row, "CardBackground", 12, "Hairline");
            box.Padding = new Thickness(12, 8, 12, 8);
            box.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(box);
        }
        return panel;
    }

    private static void OpenPath(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception exception) { BB.Infra.Log.Error("Couldn't open file", exception); }
    }

    // ——— Markdown ———

    /// <summary>Headings, bullets, numbered lists, tables and code blocks (Mac: JobMarkdownView).</summary>
    public static StackPanel MarkdownBlocks(string markdown)
    {
        var panel = new StackPanel();
        var parts = markdown.Split("```");
        for (var index = 0; index < parts.Length; index++)
        {
            if (index % 2 == 1)
            {
                var codeLines = parts[index].Split('\n').ToList();
                if (codeLines.Count > 1 && !codeLines[0].Contains(' ')) { codeLines.RemoveAt(0); }
                panel.Children.Add(new CodeBlockView(string.Join("\n", codeLines).Trim('\n')) { Margin = new Thickness(0, 4, 0, 4) });
                continue;
            }
            var tableLines = new List<string>();
            void FlushTable()
            {
                if (tableLines.Count == 0) { return; }
                panel.Children.Add(TableView(tableLines));
                tableLines = new List<string>();
            }
            foreach (var rawLine in parts[index].Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith('|'))
                {
                    if (!Regex.IsMatch(line, @"^\|[\s:|-]+\|$")) { tableLines.Add(line); }
                    continue;
                }
                FlushTable();
                if (line.Length == 0 || line is "---" or "***") { continue; }
                var heading = Regex.Match(line, @"^(#{1,6})\s+(.*)$");
                if (heading.Success)
                {
                    var level = heading.Groups[1].Value.Length;
                    var text = ChatMessageView.FormattedText(heading.Groups[2].Value, "TextPrimary");
                    text.FontSize = level <= 1 ? 19 : level == 2 ? 16 : 14;
                    text.FontWeight = FontWeights.Bold;
                    text.Margin = new Thickness(0, 10, 0, 2);
                    panel.Children.Add(text);
                    continue;
                }
                var bullet = Regex.Match(line, @"^(?:[-*•])\s+(.*)$");
                var numbered = Regex.Match(line, @"^(\d+)[.)]\s+(.*)$");
                if (bullet.Success || numbered.Success)
                {
                    var marker = Ui.Text(bullet.Success ? "•" : numbered.Groups[1].Value + ".", 13, FontWeights.SemiBold, "TextTertiary");
                    marker.Width = 22;
                    var text = ChatMessageView.FormattedText(bullet.Success ? bullet.Groups[1].Value : numbered.Groups[2].Value, "TextPrimary");
                    var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.Children.Add(marker);
                    SetColumn(text, 1);
                    row.Children.Add(text);
                    panel.Children.Add(row);
                    continue;
                }
                var paragraph = ChatMessageView.FormattedText(line, "TextPrimary");
                paragraph.Margin = new Thickness(0, 3, 0, 3);
                if (Ui.IsPersianCharacter(line.FirstOrDefault(char.IsLetter)))
                {
                    paragraph.FontFamily = Ui.PersianFont;
                    paragraph.FlowDirection = FlowDirection.RightToLeft;
                    paragraph.TextAlignment = TextAlignment.Left;
                }
                panel.Children.Add(paragraph);
            }
            FlushTable();
        }
        return panel;
    }

    private static FrameworkElement TableView(List<string> lines)
    {
        var rows = lines.Select(line => line.Trim().Trim('|').Split('|').Select(cell => cell.Trim()).ToList()).ToList();
        var columnCount = rows.Max(row => row.Count);
        var grid = new Grid();
        for (var column = 0; column < columnCount; column++) { grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); }
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var background = new Border();
            background.SetResourceReference(Border.BackgroundProperty, rowIndex == 0 ? "SubtleFillStrong" : (rowIndex % 2 == 0 ? "SubtleFill" : "Transparent"));
            SetRow(background, rowIndex);
            SetColumnSpan(background, columnCount);
            grid.Children.Add(background);
            for (var column = 0; column < columnCount; column++)
            {
                var cell = ChatMessageView.FormattedText(column < rows[rowIndex].Count ? rows[rowIndex][column] : "", "TextPrimary");
                cell.FontSize = 13;
                cell.TextWrapping = TextWrapping.NoWrap;
                if (rowIndex == 0) { cell.FontWeight = FontWeights.SemiBold; }
                cell.Margin = new Thickness(12, 8, 12, 8);
                cell.MinWidth = 46;
                SetRow(cell, rowIndex);
                SetColumn(cell, column);
                grid.Children.Add(cell);
            }
        }
        var box = Ui.Box(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid }, "Transparent", 10, "Hairline");
        box.ClipToBounds = true;
        box.Margin = new Thickness(0, 6, 0, 6);
        return box;
    }
}
