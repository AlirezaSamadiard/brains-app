using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Ellipse = System.Windows.Shapes.Ellipse;
using Path = System.IO.Path;
using BB.Infra;
using BB.Jobs;
using BB.Sketching;
using BB.Speech;
using BB.Windows.Services;
using BB.Windows.UI;

namespace BB.Windows.Overlays;

/// <summary>
/// Drop a file on Brains (Mac: DocumentDropController). A thin, invisible strip
/// at the top of the screen takes files dragged onto it: it opens into a drop
/// zone, reads the file with a real progress bar, then asks what to do with it:
/// ask about it, summarize it, solve it (exams), fill it in, or email it.
/// </summary>
public sealed class DocumentDropWindow : Window
{
    private const double PanelWidth = 460;
    private static readonly Color Glow = Theme.Hex("#7E8CFF"), BodyTop = Theme.Hex("#B9A8FF"), BodyBottom = Theme.Hex("#4C8DFF");
    private readonly Border panel = new() { Background = Brushes.Black, CornerRadius = new CornerRadius(0, 0, 22, 22), Padding = new Thickness(20, 14, 20, 16) };
    private readonly StackPanel content = new();
    private readonly bool isPersian = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fa";
    private CancellationTokenSource? work;
    private string? filePath;
    private string documentText = "";
    private string? outputPath;

    /// <summary>Opens the solved exam's job in the main window.</summary>
    public Action<Guid>? ShowJob { get; set; }

    public DocumentDropWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        // Nearly see-through, not fully: a fully clear window can't take a drop.
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        AllowDrop = true;
        SizeToContent = SizeToContent.Height;
        Width = PanelWidth;
        panel.Child = content;
        panel.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5 };
        Content = panel;
        FlowDirection = isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        DragEnter += (_, eventArgs) => { if (HasFiles(eventArgs)) { ShowWaiting(isOver: true); } };
        DragOver += (_, eventArgs) => { eventArgs.Effects = HasFiles(eventArgs) ? DragDropEffects.Copy : DragDropEffects.None; eventArgs.Handled = true; };
        DragLeave += (_, _) => { if (filePath is null) { Collapse(); } };
        Drop += (_, eventArgs) =>
        {
            if (eventArgs.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) { Receive(files[0]); }
        };
        KeyDown += (_, eventArgs) => { if (eventArgs.Key == Key.Escape) { Collapse(); } };
        Loaded += (_, _) => Collapse();
    }

    private static bool HasFiles(DragEventArgs eventArgs) => eventArgs.Data.GetDataPresent(DataFormats.FileDrop);

    private string T(string english, string persian) => isPersian ? persian : english;

    /// <summary>A thin strip at the top middle of the main screen: drag a file there.</summary>
    private void Collapse()
    {
        work?.Cancel();
        filePath = null;
        outputPath = null;
        content.Children.Clear();
        panel.Visibility = Visibility.Collapsed;
        SizeToContent = SizeToContent.Manual;
        Height = 10;
        Width = 260;
        Place();
    }

    private void Expand(params UIElement[] children)
    {
        content.Children.Clear();
        foreach (var child in children) { content.Children.Add(child); }
        panel.Visibility = Visibility.Visible;
        Width = PanelWidth;
        SizeToContent = SizeToContent.Height;
        Place();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        Top = 0;
    }

    // ——— Pieces in Brains' style ———

    private static FrameworkElement Avatar(double size)
    {
        var image = new Image { Source = MascotView.CharacterFace, Width = size, Height = size, Stretch = Stretch.UniformToFill, Clip = new EllipseGeometry(new Point(size / 2, size / 2), size / 2, size / 2) };
        var ring = new Ellipse { Width = size, Height = size, Stroke = new SolidColorBrush(Color.FromArgb(180, Glow.R, Glow.G, Glow.B)), StrokeThickness = 1.2 };
        return new Grid { Width = size, Height = size, Children = { image, ring }, Effect = new DropShadowEffect { Color = Glow, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.6 } };
    }

    private TextBlock Label(string text, double size, bool isBold = false, double opacity = 1) => new()
    {
        Text = text, FontSize = size, FontWeight = isBold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), 255, 255, 255)),
        TextWrapping = TextWrapping.Wrap, FontFamily = SpokenLanguageDetector.ContainsPersian(text) ? Ui.PersianFont : Ui.LatinFont,
    };

    private Button Action(string title, Action onClick, bool isPrimary = false)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6),
            Background = isPrimary ? Brushes.White : new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
            Child = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = isPrimary ? Brushes.Black : Brushes.White, FontFamily = isPersian ? Ui.PersianFont : Ui.LatinFont },
        };
        var button = new Button { Content = border, Cursor = Cursors.Hand, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        button.Click += (_, _) => onClick();
        return button;
    }

    private FrameworkElement Header(string title, double avatarSize = 30)
    {
        var close = Action("✕", Collapse);
        var text = Label(title, 13, isBold: true);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.TextWrapping = TextWrapping.NoWrap;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var avatar = Avatar(avatarSize);
        text.Margin = new Thickness(10, 0, 10, 0);
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        Grid.SetColumn(close, 2);
        grid.Children.Add(avatar); grid.Children.Add(text); grid.Children.Add(close);
        return grid;
    }

    // ——— Stages ———

    private void ShowWaiting(bool isOver)
    {
        if (filePath is not null) { return; }
        var zone = new Border
        {
            Height = 108, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.4),
            BorderBrush = new SolidColorBrush(isOver ? Glow : Color.FromArgb(70, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(isOver ? (byte)40 : (byte)13, Glow.R, Glow.G, Glow.B)),
        };
        var chips = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var chip in new[] { "PDF", "Word", "Excel", T("Images", "عکس"), T("Text", "متن") })
        {
            chips.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(3, 0, 3, 0), Child = Label(chip, 10, opacity: 0.65) });
        }
        var title = Label(isOver ? T("Let go, I've got it", "ولش کن، گرفتمش") : T("Drop a file for Brains", "فایل رو اینجا بنداز"), 13, isBold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 6, 0, 6);
        var avatar = Avatar(isOver ? 40 : 34);
        avatar.HorizontalAlignment = HorizontalAlignment.Center;
        zone.Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { avatar, title, chips } };
        Expand(zone);
    }

    private void Receive(string path)
    {
        work?.Cancel();
        var cancellation = work = new CancellationTokenSource();
        filePath = path;
        documentText = "";
        outputPath = null;
        var bar = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0,
            Background = new LinearGradientBrush(BodyTop, BodyBottom, 0), Effect = new DropShadowEffect { Color = Glow, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.8 } };
        var track = new Grid { Height = 5, Children = { new Border { CornerRadius = new CornerRadius(2.5), Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)) }, bar } };
        Expand(Header(T($"Reading {Path.GetFileName(path)}", $"خواندن {Path.GetFileName(path)}")), track);
        var reading = Task.Run(() => DocumentKit.Read(path));
        _ = Dispatcher.InvokeAsync(async () =>
        {
            var progress = 0.04;
            while (!reading.IsCompleted && !cancellation.IsCancellationRequested)
            {
                await Task.Delay(60);
                progress += (0.9 - progress) * 0.06;
                bar.Width = (PanelWidth - 40) * progress;
            }
            if (cancellation.IsCancellationRequested) { return; }
            documentText = await reading;
            bar.Width = PanelWidth - 40;
            await Task.Delay(400);
            if (cancellation.IsCancellationRequested) { return; }
            if (documentText.Trim().Length == 0 && DocumentKit.KindOf(path) != DocumentKit.Kind.Image) { ShowMessage(T("Brains couldn't find any text in this file.", "متنی در این فایل پیدا نشد.")); }
            else { ShowReady(); }
        });
    }

    private bool LooksLikeExam => System.Text.RegularExpressions.Regex.Matches(documentText, @"(?m)^\s*(\(?\d{1,2}[.)]|[۰-۹]{1,2}[.)-]|q\d|question\s*\d|سوال\s*\d)", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count >= 2
        || System.Text.RegularExpressions.Regex.IsMatch(documentText.ToLowerInvariant(), @"\b(exam|quiz|test|worksheet|homework|points|marks)\b|امتحان|آزمون|نمره|تمرین");

    private void ShowReady()
    {
        var name = Path.GetFileName(filePath) ?? "";
        var subtitle = Label(T("What do you want to do with it?", "باهاش چیکار کنم؟"), 11.5, opacity: 0.55);
        subtitle.Margin = new Thickness(40, -8, 0, 10);
        var actions = new WrapPanel();
        actions.Children.Add(Action(T("Ask about it", "سوال بپرس"), ShowAsking, isPrimary: true));
        actions.Children.Add(Action(T("Summarize", "خلاصه کن"), () => Answer(T("Summarize this file precisely: the key points, the numbers that matter, and the conclusions.", "این فایل رو کامل و دقیق خلاصه کن: نکته‌های اصلی، عددها و نتیجه‌ها."))));
        if (LooksLikeExam) { actions.Children.Add(Action(T("Solve it", "حلش کن"), Solve)); }
        if (filePath is not null && DocumentKit.CanFill(filePath)) { actions.Children.Add(Action(T("Fill it in", "پرش کن"), Fill)); }
        actions.Children.Add(Action(T("Email it", "ایمیلش کن"), Email));
        Expand(Header(T($"{name} is ready.", $"{name} آماده‌ست."), 34), subtitle, actions);
    }

    private void ShowAsking()
    {
        var box = new TextBox
        {
            FontSize = 13, Foreground = Brushes.White, CaretBrush = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(0), Padding = new Thickness(10, 7, 10, 7), FontFamily = isPersian ? Ui.PersianFont : Ui.LatinFont,
        };
        box.KeyDown += (_, eventArgs) => { if (eventArgs.Key == Key.Enter && box.Text.Trim().Length > 0) { Answer(box.Text.Trim()); } };
        var row = new DockPanel();
        var ask = Action(T("Ask", "بپرس"), () => { if (box.Text.Trim().Length > 0) { Answer(box.Text.Trim()); } }, isPrimary: true);
        DockPanel.SetDock(ask, Dock.Right);
        ask.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(ask);
        row.Children.Add(box);
        Expand(Header(T($"Ask about {Path.GetFileName(filePath)}", $"درباره {Path.GetFileName(filePath)} بپرس")), row);
        // Typing needs the window to be active.
        Activate();
        box.Focus();
    }

    private void Answer(string question)
    {
        if (KeyStore.Shared.Value(ApiKeyKind.Zai) is not { } apiKey) { return; }
        work?.Cancel();
        var cancellation = work = new CancellationTokenSource();
        var answer = Label(T("Reading it closely…", "دارم دقیق می‌خونمش…"), 13, opacity: 0.6);
        answer.TextAlignment = SpokenLanguageDetector.ContainsPersian(question) ? TextAlignment.Right : TextAlignment.Left;
        var scroll = new ScrollViewer { Content = answer, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(Action(T("Ask another", "سوال دیگه"), ShowAsking));
        actions.Children.Add(Action(T("Copy", "کپی"), () => Clipboard.SetText(answer.Text)));
        Expand(Header(question), scroll, actions);
        var isPersianQuestion = SpokenLanguageDetector.ContainsPersian(question);
        var system = DocumentAnswerer.SystemPrompt + (isPersianQuestion ? "\n\nanswer in natural persian." : "\n\nanswer in the language of the question.");
        var text = documentText.Length > 90000 ? documentText[..90000] : documentText;
        var user = $"the file \"{Path.GetFileName(filePath)}\":\n{text}\n\nthe question: {question}";
        _ = Task.Run(async () =>
        {
            var received = false;
            try
            {
                await DocumentAnswerer.StreamAsync(system, user, apiKey, partial =>
                {
                    received = true;
                    var shown = LatexText.Plain(BBPrivacy.Guarded(partial, system, isPersianQuestion));
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (cancellation.IsCancellationRequested) { return; }
                        answer.Text = shown;
                        answer.Foreground = Brushes.White;
                    });
                }, cancellation.Token);
            }
            catch (OperationCanceledException) { return; }
            if (!received) { _ = Dispatcher.BeginInvoke(() => ShowMessage(T("No answer came back. Try again in a moment.", "الان جواب نیومد؛ دوباره امتحان کن."))); }
        });
    }

    private void Solve()
    {
        if (filePath is null) { return; }
        var jobId = JobRunner.Shared.StartJob(T("Solve this exam completely", "این امتحان رو کامل حل کن"), attachedFiles: new[] { filePath });
        ShowJob?.Invoke(jobId);
        ShowMessage(T("Solving it now. Each answer appears in the Agent tab as it's done.", "در حال حل کردن؛ جواب‌ها یکی‌یکی توی تب ایجنت میان."));
        _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(4000); Collapse(); });
    }

    private void Fill()
    {
        if (filePath is null || KeyStore.Shared.Value(ApiKeyKind.Zai) is not { } apiKey) { return; }
        work?.Cancel();
        var cancellation = work = new CancellationTokenSource();
        var step = Label(T("Finding every blank", "پیدا کردن جاهای خالی"), 12.5, opacity: 0.9);
        Expand(Header(T($"Filling {Path.GetFileName(filePath)}", $"پر کردن {Path.GetFileName(filePath)}")), step);
        var path = filePath;
        _ = Task.Run(async () =>
        {
            try
            {
                var (output, summary) = await DocumentKit.FillAsync(path, T("Fill this in", "این فایل رو پر کن"), apiKey, text => Dispatcher.BeginInvoke(() => step.Text = text), cancellation.Token);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    outputPath = output;
                    var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                    actions.Children.Add(Action(T("Open", "باز کن"), () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(output) { UseShellExecute = true }), isPrimary: true));
                    actions.Children.Add(Action(T("Show in folder", "نشونم بده"), () => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{output}\"")));
                    Expand(Header(summary), actions);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { _ = Dispatcher.BeginInvoke(() => ShowMessage(exception is InvalidOperationException ? exception.Message : T("That didn't work. Try again in a moment.", "نشد؛ دوباره امتحان کن."))); }
        });
    }

    /// <summary>Opens a new email with the file, in the user's mail app.</summary>
    private void Email()
    {
        if (filePath is null) { return; }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"mailto:?subject={Uri.EscapeDataString(Path.GetFileNameWithoutExtension(filePath))}&body={Uri.EscapeDataString(T("Attached: ", "پیوست: ") + Path.GetFileName(filePath))}") { UseShellExecute = true });
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{filePath}\"");
        }
        catch (Exception exception) { Log.Error("Email failed", exception); }
        Collapse();
    }

    private void ShowMessage(string message) => Expand(Header(message));

    public void Start()
    {
        Show();
        Collapse();
    }
}
