using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using BB.Agents;
using BB.Chat;
using BB.Speech;

namespace BB.Windows.UI;

/// <summary>
/// One chat message (Mac: ChatMessageRowView + ChatMessageTextView). User
/// bubbles sit on the right in ink; assistant bubbles on the left with the
/// buddy's avatar. Persian bubbles read right-to-left. **bold**, `code` and
/// links render inline; ``` blocks become a dark code box with Copy.
/// </summary>
public sealed class ChatMessageView : Grid
{
    private readonly ChatRole role;
    private readonly Border bubble;
    private readonly StackPanel bubbleContent = new();
    private readonly MascotView? mascot;
    private string renderedText = "\0";
    private bool renderedStreaming;

    public ChatMessageView(BuddyChatMessage message, BBAgent agent)
    {
        role = message.Role;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        bubble = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 10, 14, 10), Child = bubbleContent };
        bubble.SetResourceReference(Border.BackgroundProperty, role == ChatRole.User ? "UserBubble" : "CardBackground");

        var bubbleColumn = new StackPanel { HorizontalAlignment = role == ChatRole.User ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        bubbleColumn.Children.Add(bubble);
        if (message.IsVoice)
        {
            var voiceTag = Ui.Row(4, Ui.Icon(Glyph.Waveform, 10, "TextTertiary"), Ui.Text("voice", 10, FontWeights.Normal, "TextTertiary"));
            voiceTag.HorizontalAlignment = bubbleColumn.HorizontalAlignment;
            voiceTag.Margin = new Thickness(0, 4, 0, 0);
            bubbleColumn.Children.Add(voiceTag);
        }

        if (role == ChatRole.User)
        {
            bubbleColumn.Margin = new Thickness(80, 0, 0, 0);
            Grid.SetColumn(bubbleColumn, 1);
            Children.Add(bubbleColumn);
        }
        else
        {
            FrameworkElement avatar;
            if (agent == BBAgent.BB)
            {
                mascot = new MascotView(18);
                avatar = new Grid { Width = 28, Height = 28, Children = { mascot } };
            }
            else
            {
                avatar = AgentAvatar.Create(agent, 28);
            }
            avatar.VerticalAlignment = VerticalAlignment.Top;
            avatar.Margin = new Thickness(0, 0, 10, 0);
            Children.Add(avatar);
            bubbleColumn.Margin = new Thickness(0, 0, 80, 0);
            Grid.SetColumn(bubbleColumn, 1);
            Children.Add(bubbleColumn);
        }
        Update(message.Text, isStreaming: false);
    }

    public void Update(string text, bool isStreaming)
    {
        if (text == renderedText && isStreaming == renderedStreaming) { return; }
        renderedText = text;
        renderedStreaming = isStreaming;
        if (mascot is not null) { mascot.Mood = isStreaming ? MascotMood.Thinking : MascotMood.Idle; }
        bubbleContent.Children.Clear();
        if (text.Length == 0 && isStreaming)
        {
            var thinking = Ui.Text("thinking…", 14, FontWeights.Normal, "TextTertiary");
            thinking.FontStyle = FontStyles.Italic;
            bubbleContent.Children.Add(thinking);
            return;
        }

        var isPersian = SpokenLanguageDetector.Detect(text) == SpokenLanguage.Persian;
        bubble.FlowDirection = isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        var textBrushKey = role == ChatRole.User ? "UserBubbleText" : "TextPrimary";
        var isFirst = true;
        foreach (var (isCode, segmentText) in Segments(text))
        {
            FrameworkElement element = isCode ? new CodeBlockView(segmentText) : FormattedText(segmentText, textBrushKey);
            if (!isFirst) { element.Margin = new Thickness(0, 8, 0, 0); }
            bubbleContent.Children.Add(element);
            isFirst = false;
        }
    }

    /// <summary>Splits on ``` fences: prose and code blocks (the fence's language name is dropped).</summary>
    public static List<(bool IsCode, string Text)> Segments(string text)
    {
        var segments = new List<(bool, string)>();
        var parts = text.Split("```");
        for (var index = 0; index < parts.Length; index++)
        {
            if (index % 2 == 1)
            {
                var codeLines = parts[index].Split('\n').ToList();
                if (codeLines.Count > 1 && !codeLines[0].Contains(' ')) { codeLines.RemoveAt(0); }
                var code = string.Join("\n", codeLines).Trim('\n', '\r');
                if (code.Length > 0) { segments.Add((true, code)); }
            }
            else
            {
                var prose = parts[index].Trim();
                if (prose.Length > 0) { segments.Add((false, prose)); }
            }
        }
        return segments;
    }

    private static readonly Regex inlinePattern = new(@"\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\((https?://[^)\s]+)\)", RegexOptions.Compiled);

    internal static TextBlock FormattedText(string prose, string brushKey)
    {
        var textBlock = Ui.Text("", 14, FontWeights.Normal, brushKey, wrap: true);
        textBlock.LineHeight = 20;
        textBlock.TextAlignment = TextAlignment.Left;
        var position = 0;
        foreach (Match match in inlinePattern.Matches(prose))
        {
            AddPlain(textBlock, prose[position..match.Index]);
            if (match.Groups[1].Success)
            {
                var bold = new Span { FontWeight = FontWeights.SemiBold };
                AddRuns(bold.Inlines, match.Groups[1].Value);
                textBlock.Inlines.Add(bold);
            }
            else if (match.Groups[2].Success)
            {
                textBlock.Inlines.Add(new Run(match.Groups[2].Value) { FontFamily = Ui.MonoFont, FontSize = 13 });
            }
            else
            {
                var link = new Hyperlink { NavigateUri = new Uri(match.Groups[4].Value) };
                AddRuns(link.Inlines, match.Groups[3].Value);
                link.RequestNavigate += (_, eventArgs) =>
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(eventArgs.Uri.AbsoluteUri) { UseShellExecute = true });
                    eventArgs.Handled = true;
                };
                link.SetResourceReference(TextElement.ForegroundProperty, "AccentText");
                textBlock.Inlines.Add(link);
            }
            position = match.Index + match.Length;
        }
        AddPlain(textBlock, prose[position..]);
        return textBlock;
    }

    private static void AddPlain(TextBlock textBlock, string text) => AddRuns(textBlock.Inlines, text);

    /// <summary>Adds text as runs, Persian letters in Vazirmatn.</summary>
    private static void AddRuns(InlineCollection inlines, string text)
    {
        if (text.Length == 0) { return; }
        var temporary = new TextBlock();
        Ui.SetMixedText(temporary, text);
        foreach (var inline in temporary.Inlines.ToList())
        {
            temporary.Inlines.Remove(inline);
            inlines.Add(inline);
        }
    }
}

/// <summary>A fenced code block: dark box, monospaced, horizontal scroll, Copy button.</summary>
public sealed class CodeBlockView : Border
{
    public CodeBlockView(string code)
    {
        FlowDirection = FlowDirection.LeftToRight;
        CornerRadius = new CornerRadius(10);
        SetResourceReference(BackgroundProperty, "CodeBackground");

        var copyLabel = new TextBlock { Text = "Copy", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(179, 255, 255, 255)), FontFamily = Ui.LatinFont, Margin = new Thickness(4, 0, 0, 0) };
        var copyIcon = new TextBlock { Text = Glyph.Copy, FontFamily = Ui.IconFont, FontSize = 10, Foreground = copyLabel.Foreground, VerticalAlignment = VerticalAlignment.Center };
        var copyButton = Ui.Clickable(new StackPanel { Orientation = Orientation.Horizontal, Children = { copyIcon, copyLabel } }, () =>
        {
            try { Clipboard.SetText(code); } catch { }
            copyLabel.Text = "Copied";
            copyIcon.Text = Glyph.Check;
            var reset = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            reset.Tick += (_, _) =>
            {
                reset.Stop();
                copyLabel.Text = "Copy";
                copyIcon.Text = Glyph.Copy;
            };
            reset.Start();
        });
        copyButton.HorizontalAlignment = HorizontalAlignment.Right;
        copyButton.Margin = new Thickness(0, 6, 8, 0);

        var codeText = new TextBox
        {
            Text = code,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = Ui.MonoFont,
            FontSize = 12,
            Padding = new Thickness(10, 2, 12, 10),
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        codeText.SetResourceReference(Control.ForegroundProperty, "CodeText");
        codeText.CaretBrush = Brushes.White;
        Child = new StackPanel { Children = { copyButton, codeText } };
    }
}
