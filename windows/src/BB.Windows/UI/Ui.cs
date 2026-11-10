using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using BB.Speech;

namespace BB.Windows.UI;

/// <summary>Segoe Fluent / MDL2 icon glyphs standing in for the Mac's SF Symbols.</summary>
public static class Glyph
{
    public const string Mic = "";
    public const string Stop = "";
    public const string Search = "";
    public const string Add = "";
    public const string Gear = "";
    public const string SidebarHide = "";
    public const string SidebarShow = "";
    public const string Viewfinder = "";
    public const string Sliders = "";
    public const string ArrowUp = "";
    public const string Check = "";
    public const string CheckCircle = "";
    public const string Circle = "";
    public const string Play = "";
    public const string Download = "";
    public const string Moon = "";
    public const string Sun = "";
    public const string HalfCircle = "";
    public const string Copy = "";
    public const string ChevronLeft = "";
    public const string Cancel = "";
    public const string Minimize = "";
    public const string Maximize = "";
    public const string Restore = "";
    public const string Close = "";
    public const string Keyboard = "";
    public const string Warning = "";
    public const string Lock = "";
    public const string Chat = "";
    public const string Edit = "";
    public const string Sparkles = "";
    public const string Waveform = "";
    public const string Brain = "";
    public const string Pointer = "";
    public const string Monitor = "";
    public const string Shield = "";
    public const string Fingerprint = "";
}

/// <summary>Small building blocks that reproduce the Mac design (BB-Design.md).</summary>
public static class Ui
{
    public static readonly FontFamily LatinFont = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily PersianFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Vazirmatn");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static bool IsPersianCharacter(char character) =>
        (character >= '؀' && character <= 'ۿ') || (character >= 'ﭐ' && character <= '﷿') || (character >= 'ﹰ' && character <= '﻿');

    /// <summary>
    /// Fills a TextBlock so Persian letters use Vazirmatn and everything else
    /// the system font — the Mac's BBFonts cascade.
    /// </summary>
    public static void SetMixedText(TextBlock textBlock, string text)
    {
        textBlock.Inlines.Clear();
        if (text.Length == 0) { return; }
        var runStart = 0;
        var runIsPersian = IsPersianCharacter(text[0]);
        for (var index = 1; index <= text.Length; index++)
        {
            var isBoundary = index == text.Length;
            if (!isBoundary)
            {
                var character = text[index];
                // Spaces, digits and punctuation stay with the run they're in.
                var isNeutral = char.IsWhiteSpace(character) || char.IsPunctuation(character) || char.IsDigit(character) || character == '‌';
                isBoundary = !isNeutral && IsPersianCharacter(character) != runIsPersian;
            }
            if (!isBoundary) { continue; }
            var run = new Run(text[runStart..index]);
            if (runIsPersian) { run.FontFamily = PersianFont; }
            textBlock.Inlines.Add(run);
            if (index < text.Length)
            {
                runStart = index;
                runIsPersian = IsPersianCharacter(text[index]);
            }
        }
    }

    public static TextBlock Text(string text, double size, FontWeight weight, string brushKey, bool wrap = false)
    {
        var textBlock = new TextBlock
        {
            FontFamily = LatinFont,
            FontSize = size,
            FontWeight = weight,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };
        TextOptions.SetTextFormattingMode(textBlock, TextFormattingMode.Display);
        textBlock.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        SetMixedText(textBlock, text);
        return textBlock;
    }

    /// <summary>A whole bubble or paragraph that reads right-to-left when it's Persian.</summary>
    public static void ApplyReadingDirection(FrameworkElement element, string text)
    {
        var isPersian = SpokenLanguageDetector.Detect(text) == SpokenLanguage.Persian;
        element.FlowDirection = isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (element is TextBlock textBlock) { textBlock.TextAlignment = TextAlignment.Left; }
    }

    public static TextBlock Icon(string glyph, double size, string brushKey)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return icon;
    }

    public static Border Box(UIElement? child = null, string? backgroundKey = null, double radius = 0, string? borderKey = null, double borderThickness = 1)
    {
        var border = new Border { Child = child, CornerRadius = new CornerRadius(radius), SnapsToDevicePixels = true };
        if (backgroundKey is not null) { border.SetResourceReference(Border.BackgroundProperty, backgroundKey); }
        if (borderKey is not null)
        {
            border.SetResourceReference(Border.BorderBrushProperty, borderKey);
            border.BorderThickness = new Thickness(borderThickness);
        }
        return border;
    }

    public static StackPanel Row(double spacing, params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        AddWithSpacing(panel, spacing, children, horizontal: true);
        return panel;
    }

    public static StackPanel Column(double spacing, params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical };
        AddWithSpacing(panel, spacing, children, horizontal: false);
        return panel;
    }

    public static void AddWithSpacing(StackPanel panel, double spacing, IEnumerable<UIElement> children, bool horizontal)
    {
        var isFirst = true;
        foreach (var child in children)
        {
            if (!isFirst && child is FrameworkElement element)
            {
                var margin = element.Margin;
                element.Margin = horizontal ? new Thickness(margin.Left + spacing, margin.Top, margin.Right, margin.Bottom) : new Thickness(margin.Left, margin.Top + spacing, margin.Right, margin.Bottom);
            }
            panel.Children.Add(child);
            isFirst = false;
        }
    }

    public static DropShadowEffect Glow(Color color, double radius, double opacity = 1) =>
        new() { ShadowDepth = 0, BlurRadius = radius * 2, Color = color, Opacity = opacity, RenderingBias = RenderingBias.Performance };

    private static ControlTemplate? bareButtonTemplate;

    /// <summary>A keyboard-accessible button that draws only its content.</summary>
    public static Button Clickable(UIElement content, Action onClick, string? tooltip = null)
    {
        bareButtonTemplate ??= CreateBareButtonTemplate();
        var button = new Button
        {
            Content = content,
            Template = bareButtonTemplate,
            Cursor = Cursors.Hand,
            FocusVisualStyle = null,
            Background = Brushes.Transparent,
            ToolTip = tooltip,
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private static ControlTemplate CreateBareButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        template.VisualTree = presenter;
        return template;
    }

    /// <summary>Swaps a border's fill between two theme brushes on hover.</summary>
    public static void HoverFill(Border border, string normalKey, string hoverKey, Func<bool>? isActive = null)
    {
        border.MouseEnter += (_, _) => { if (isActive?.Invoke() != true) { border.SetResourceReference(Border.BackgroundProperty, hoverKey); } };
        border.MouseLeave += (_, _) => { if (isActive?.Invoke() != true) { border.SetResourceReference(Border.BackgroundProperty, normalKey); } };
    }

    /// <summary>Pill-shaped button used in settings rows (SettingsPillButton).</summary>
    public static Button PillButton(string title, Action onClick, bool prominent = false)
    {
        var label = Text(title, 12, FontWeights.SemiBold, prominent ? "ButtonLabel" : "TextPrimary");
        label.VerticalAlignment = VerticalAlignment.Center;
        var pill = Box(label, prominent ? "PillBottom" : "SubtleFill", 14, prominent ? null : "Hairline");
        pill.Height = 28;
        pill.Padding = new Thickness(14, 0, 14, 0);
        if (!prominent) { HoverFill(pill, "SubtleFill", "SubtleFillStrong"); }
        return Clickable(pill, onClick);
    }

    /// <summary>A key cap like "Ctrl" or "Win" (Shortcuts, onboarding).</summary>
    public static Border KeyCap(string key, string strokeKey = "Hairline")
    {
        var label = Text(key, 11, FontWeights.SemiBold, "TextPrimary");
        label.VerticalAlignment = VerticalAlignment.Center;
        var cap = Box(label, "SubtleFill", 6, strokeKey);
        cap.Height = 24;
        cap.Padding = new Thickness(7, 0, 7, 0);
        return cap;
    }

    /// <summary>A macOS-style switch.</summary>
    public static FrameworkElement Switch(bool isOn, Action<bool> onChange)
    {
        var knob = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Brushes.White, Margin = new Thickness(2), Effect = new DropShadowEffect { ShadowDepth = 1, BlurRadius = 3, Opacity = 0.25 } };
        var track = new Border { Width = 34, Height = 20, CornerRadius = new CornerRadius(10), Child = knob };
        void Render(bool on)
        {
            track.SetResourceReference(Border.BackgroundProperty, on ? "SwitchOn" : "SwitchOff");
            knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        Render(isOn);
        var current = isOn;
        return Clickable(track, () =>
        {
            current = !current;
            Render(current);
            onChange(current);
        });
    }

    /// <summary>A macOS-style segmented picker.</summary>
    public static FrameworkElement Segmented(IReadOnlyList<string> options, int selectedIndex, Action<int> onSelect, double width)
    {
        var grid = new Grid { Width = width, Height = 24 };
        var segments = new List<Border>();
        for (var index = 0; index < options.Count; index++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        var background = Box(null, "SubtleFill", 7);
        Grid.SetColumnSpan(background, Math.Max(1, options.Count));
        grid.Children.Add(background);

        var selected = selectedIndex;
        void Render()
        {
            for (var index = 0; index < segments.Count; index++)
            {
                if (index == selected)
                {
                    segments[index].SetResourceReference(Border.BackgroundProperty, "SegmentSelected");
                    segments[index].Effect = new DropShadowEffect { ShadowDepth = 0.5, BlurRadius = 2, Opacity = 0.18 };
                }
                else
                {
                    segments[index].Background = Brushes.Transparent;
                    segments[index].Effect = null;
                }
            }
        }

        for (var index = 0; index < options.Count; index++)
        {
            var segmentIndex = index;
            var label = Text(options[index], 12, FontWeights.Medium, "TextPrimary");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            var segment = new Border { Child = label, CornerRadius = new CornerRadius(5), Margin = new Thickness(2) };
            segments.Add(segment);
            var button = Clickable(segment, () =>
            {
                selected = segmentIndex;
                Render();
                onSelect(segmentIndex);
            });
            Grid.SetColumn(button, index);
            grid.Children.Add(button);
        }
        Render();
        return grid;
    }

    /// <summary>The uppercase group label above a settings card.</summary>
    public static TextBlock GroupLabel(string title)
    {
        var label = Text(title.ToUpperInvariant(), 10, FontWeights.SemiBold, "TextTertiary");
        label.Margin = new Thickness(4, 0, 0, 0);
        // Letter-spacing 0.8 pt ≈ WPF tracking via the CharacterSpacing-free trick: a slightly wider font stretch.
        label.FontStretch = FontStretches.Medium;
        return label;
    }

    /// <summary>SettingsCard: radius 12, card fill, 1 px hairline.</summary>
    public static Border Card(UIElement content)
    {
        var card = Box(content, "CardBackground", 12, "Hairline");
        card.ClipToBounds = false;
        return card;
    }

    /// <summary>SettingsRow: title + subtitle on the left, a control on the right, divider below.</summary>
    public static FrameworkElement SettingsRow(string title, string? subtitle, UIElement? trailing, bool showsDivider = true)
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var texts = Column(2, Text(title, 13, FontWeights.SemiBold, "TextPrimary"));
        if (!string.IsNullOrEmpty(subtitle))
        {
            texts.Children.Add(new FrameworkElementWrapper(Text(subtitle, 11, FontWeights.Normal, "TextTertiary", wrap: true), new Thickness(0, 2, 0, 0)).Element);
        }
        texts.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(texts);
        if (trailing is not null)
        {
            if (trailing is FrameworkElement trailingElement)
            {
                trailingElement.VerticalAlignment = VerticalAlignment.Center;
                trailingElement.Margin = new Thickness(14, 0, 0, 0);
            }
            Grid.SetColumn(trailing, 1);
            grid.Children.Add(trailing);
        }

        var row = new StackPanel();
        row.Children.Add(grid);
        if (showsDivider)
        {
            var divider = Box(null, "Hairline");
            divider.Height = 1;
            divider.Margin = new Thickness(16, 0, 0, 0);
            row.Children.Add(divider);
        }
        return row;
    }

    private readonly struct FrameworkElementWrapper
    {
        public FrameworkElement Element { get; }
        public FrameworkElementWrapper(FrameworkElement element, Thickness margin)
        {
            element.Margin = margin;
            Element = element;
        }
    }

    /// <summary>Primary brand button: gradient capsule with a soft glow (onboarding, mic pill).</summary>
    public static Button PrimaryButton(string title, Action onClick, double height = 40, double fontSize = 14)
    {
        var label = Text(title, fontSize, FontWeights.SemiBold, "ButtonLabel");
        label.VerticalAlignment = VerticalAlignment.Center;
        var pill = Box(label, "PillGradient", height / 2, "SubtleStroke", 1);
        pill.Height = height;
        pill.Padding = new Thickness(22, 0, 22, 0);
        ApplyButtonGlow(pill, 10);
        return Clickable(pill, onClick);
    }

    public static void ApplyButtonGlow(UIElement element, double radius)
    {
        void Update() => element.Effect = Glow((Color)Application.Current.Resources["ButtonGlowColor"], radius);
        Update();
        Theme.Changed += Update;
    }

    public static FrameworkElement Spacer(double height) => new Border { Height = height };
}
