using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BB.Infra;
using BB.Windows.Services;
using BB.Windows.Talk;

namespace BB.Windows.UI;

/// <summary>
/// First-run setup inside BB's window (Mac: OnboardingView): meet BB →
/// microphone → connect the AI → learn the shortcuts. Windows needs no
/// Accessibility or Screen Recording approvals, only the microphone.
/// </summary>
public sealed class OnboardingView : Grid
{
    private enum Step { Welcome, Permissions, Brain, Shortcuts }

    private readonly CompanionManager companion;
    private readonly Action onFinished;
    private Step currentStep = Step.Welcome;
    private readonly StackPanel dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 44, 0, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly ContentControl stepHost = new() { MaxWidth = 520, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

    public OnboardingView(CompanionManager companion, Action onFinished)
    {
        this.companion = companion;
        this.onFinished = onFinished;
        Children.Add(dots);
        Children.Add(stepHost);
        Render();
    }

    private void GoTo(Step step)
    {
        currentStep = step;
        Render();
    }

    private void Render()
    {
        dots.Children.Clear();
        foreach (var step in Enum.GetValues<Step>())
        {
            var dot = new Border { Height = 6, Width = step == currentStep ? 28 : 8, CornerRadius = new CornerRadius(3), Margin = new Thickness(3, 0, 3, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, step <= currentStep ? "PillTop" : "SubtleFillStrong");
            dots.Children.Add(dot);
        }
        FrameworkElement content = currentStep switch
        {
            Step.Welcome => WelcomeStep(),
            Step.Permissions => PermissionsStep(),
            Step.Brain => BrainStep(),
            _ => ShortcutsStep(),
        };
        content.Opacity = 0;
        stepHost.Content = content;
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
    }

    private FrameworkElement WelcomeStep()
    {
        var mascot = new MascotView(110);
        var mascotHolder = new Grid { Width = 170, Height = 160, Children = { mascot }, HorizontalAlignment = HorizontalAlignment.Center };
        var title = Ui.Text("Hi, I'm Brains.", 30, FontWeights.Bold, "TextPrimary");
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var body = Ui.Text("Your BrainsBalance buddy. I live next to your cursor, see your screen when you ask, talk back in English or فارسی, point at things, and write for you.", 15, FontWeights.Normal, "TextSecondary", wrap: true);
        body.TextAlignment = TextAlignment.Center;
        body.Margin = new Thickness(0, 14, 0, 0);
        var note = Ui.Text("I only look at your screen when you press a shortcut. Screenshots are never stored.", 12, FontWeights.Normal, "TextTertiary", wrap: true);
        note.TextAlignment = TextAlignment.Center;
        note.Margin = new Thickness(0, 22, 0, 0);
        var button = Ui.PrimaryButton("Let's set up", () => GoTo(Step.Permissions));
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.Margin = new Thickness(0, 26, 0, 0);
        return new StackPanel { Children = { mascotHolder, title, body, note, button } };
    }

    private static FrameworkElement StepTitle(string title, string subtitle)
    {
        var stack = Ui.Column(6, Ui.Text(title, 24, FontWeights.Bold, "TextPrimary"), Ui.Text(subtitle, 14, FontWeights.Normal, "TextSecondary", wrap: true));
        stack.Margin = new Thickness(0, 0, 0, 6);
        return stack;
    }

    private FrameworkElement NavigationRow(string primaryTitle, Action primaryAction, bool isPrimaryEnabled = true, bool showsBack = true)
    {
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        if (showsBack)
        {
            var back = Ui.Clickable(Ui.Text("Back", 13, FontWeights.Normal, "TextSecondary"), () => GoTo(currentStep - 1));
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(back);
        }
        var primary = Ui.PrimaryButton(primaryTitle, primaryAction);
        primary.HorizontalAlignment = HorizontalAlignment.Right;
        primary.IsEnabled = isPrimaryEnabled;
        primary.Opacity = isPrimaryEnabled ? 1 : 0.5;
        grid.Children.Add(primary);
        return grid;
    }

    private static FrameworkElement PermissionRow(string glyph, string title, string detail, bool isGranted, Action onGrant)
    {
        var iconTile = Ui.Box(Ui.Icon(glyph, 14, isGranted ? "Success" : "PillTop"), "SubtleFill", 9);
        iconTile.Width = 34;
        iconTile.Height = 34;
        var texts = Ui.Column(2, Ui.Text(title, 14, FontWeights.SemiBold, "TextPrimary"), Ui.Text(detail, 12, FontWeights.Normal, "TextTertiary", wrap: true));
        texts.Margin = new Thickness(12, 0, 12, 0);
        texts.VerticalAlignment = VerticalAlignment.Center;
        FrameworkElement trailing = isGranted
            ? Ui.Row(4, Ui.Icon(Glyph.CheckCircle, 12, "Success"), Ui.Text("Granted", 12, FontWeights.SemiBold, "Success"))
            : Ui.PillButton("Grant", onGrant);
        trailing.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(iconTile);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        Grid.SetColumn(trailing, 2);
        grid.Children.Add(trailing);
        var card = Ui.Box(grid, "CardBackground", 12);
        card.Padding = new Thickness(12);
        return card;
    }

    private FrameworkElement PermissionsStep()
    {
        var hasMicrophone = MicrophoneRecorder.HasMicrophone();
        return Ui.Column(16,
            StepTitle("Your microphone", "Brains listens only while you hold a shortcut. Windows lets apps use the microphone unless it's turned off in Privacy settings."),
            PermissionRow(Glyph.Mic, "Microphone", "so you can talk to Brains", hasMicrophone, () => SettingsView.OpenUrl("ms-settings:privacy-microphone")),
            NavigationRow("Continue", () => GoTo(Step.Brain)));
    }

    private FrameworkElement BrainStep()
    {
        var hasKey = KeyStore.Shared.HasValue(ApiKeyKind.Zai);
        var passwordBox = new PasswordBox { FontSize = 14, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(12, 0, 12, 0), FocusVisualStyle = null };
        passwordBox.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        var placeholder = Ui.Text(hasKey ? "Saved ✓ — paste to replace" : "Brains key", 14, FontWeights.Normal, "TextTertiary");
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(14, 0, 0, 0);
        var field = Ui.Box(new Grid { Children = { passwordBox, placeholder } }, "CardBackground", 10, "Hairline");
        field.Height = 38;

        FrameworkElement? navigation = null;
        var stack = new StackPanel();
        void Rebuild()
        {
            stack.Children.Clear();
            var keyParts = BuiltInKeys.HasBrain
                ? new UIElement[] { StepTitle("Brains is ready", "Its brain is built in. Nothing to paste, nothing to set up.") }
                : new UIElement[]
                {
                    StepTitle("Connect Brains' brain", "Paste your key to switch Brains' brain on. It's stored privately on this PC and used only to answer you."),
                    field,
                    Ui.Row(4, Ui.Text("Don't have one? It's free:", 13, FontWeights.Medium, "TextTertiary"),
                        HomeHeroView.StatusAction(Glyph.Sparkles, "Get your free key →", () => SettingsView.OpenUrl("https://z.ai/manage-apikey/apikey-list"))),
                    Ui.Text("Sign in, click “Create API Key”, copy it and paste it above.", 12, FontWeights.Normal, "TextTertiary", wrap: true),
                };
            Ui.AddWithSpacing(stack, 14, keyParts.Concat(new UIElement[]
            {
                Ui.Text($"Speak Persian? Brains can understand فارسی with an on-device speech engine (one-time {WhisperEngine.ApproximateModelSizeDescription} download).", 13, FontWeights.Normal, "TextSecondary", wrap: true),
                SpeechEngineStatus.Create() ?? new Border(),
                navigation = NavigationRow("Continue", () => GoTo(Step.Shortcuts), KeyStore.Shared.HasValue(ApiKeyKind.Zai)),
            }).ToArray(), horizontal: false);
        }
        passwordBox.PasswordChanged += (_, _) =>
        {
            placeholder.Visibility = passwordBox.Password.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            var value = passwordBox.Password.Trim();
            if (value.Length > 20)
            {
                KeyStore.Shared.Save(ApiKeyKind.Zai, value);
                Rebuild();
            }
        };
        WhisperEngine.Shared.StateChanged += () => Dispatcher.BeginInvoke(() => { if (currentStep == Step.Brain) { Rebuild(); } });
        Rebuild();
        return stack;
    }

    private FrameworkElement ShortcutsStep()
    {
        static FrameworkElement Explainer(string[] keys, string title, string detail)
        {
            var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Width = 170, VerticalAlignment = VerticalAlignment.Center };
            foreach (var key in keys)
            {
                var cap = Ui.KeyCap(key, "SubtleStroke");
                if (keyRow.Children.Count > 0) { cap.Margin = new Thickness(4, 0, 0, 0); }
                keyRow.Children.Add(cap);
            }
            var texts = Ui.Column(2, Ui.Text(title, 14, FontWeights.SemiBold, "TextPrimary"), Ui.Text(detail, 12, FontWeights.Normal, "TextSecondary", wrap: true));
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(keyRow);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            var card = Ui.Box(grid, "CardBackground", 12);
            card.Padding = new Thickness(12);
            return card;
        }
        return Ui.Column(14,
            StepTitle("Three ways to use Brains", "Hold the keys, speak, let go. Works in any app."),
            Explainer(new[] { "Ctrl", "Win" }, "Talk", "Ask anything about your screen. Brains answers out loud and points or draws on the screen."),
            Explainer(new[] { "Right Ctrl" }, "Dictate", "Speak and your words are typed where your cursor is."),
            Explainer(new[] { "Alt", "Win" }, "Write", "Say what you want (\"reply that I'll join Friday\") and Brains writes it using what's on screen."),
            Explainer(new[] { "Esc" }, "Stop", "Cancels anything Brains is doing."),
            NavigationRow("Meet Brains", () =>
            {
                Settings.Shared.Set("hasCompletedOnboarding", true);
                onFinished();
                companion.ShowStatusMessage("Hold Ctrl + Win and ask me anything");
            }));
    }
}
