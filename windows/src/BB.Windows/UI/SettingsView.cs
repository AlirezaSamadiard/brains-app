using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using BB.Chat;
using BB.Infra;
using BB.Windows.App;
using BB.Windows.Overlays;
using BB.Windows.Services;
using BB.Windows.Talk;
using BB.Writing;

namespace BB.Windows.UI;

public enum BBSettingsSection { General, Brain, Voice, Microphone, Shortcuts, Cursor, Screen, Skills, Agent, Privacy }

/// <summary>
/// Settings, laid out like the Mac's BBSettingsView: a 230-wide section list
/// with a Back button on the left, and grouped cards (max 680 wide) on the right.
/// </summary>
public sealed class SettingsView : Grid
{
    private readonly CompanionManager companion;
    private readonly Action onBack;
    private BBSettingsSection selectedSection;
    private readonly StackPanel sectionList = new();
    private readonly StackPanel content = new() { MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(32, 44, 32, 32) };

    public SettingsView(CompanionManager companion, BBSettingsSection initialSection, Action onBack)
    {
        this.companion = companion;
        this.onBack = onBack;
        selectedSection = initialSection;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sidebar = BuildSidebar();
        Children.Add(sidebar);

        var scroller = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroller.SetResourceReference(BackgroundProperty, "WindowBackground");
        SetColumn(scroller, 1);
        Children.Add(scroller);
        Render();
    }

    private static string Title(BBSettingsSection section) => section switch
    {
        BBSettingsSection.Brain => "AI",
        BBSettingsSection.Agent => "Agent & memory",
        _ => section.ToString(),
    };

    private static string Subtitle(BBSettingsSection section) => section switch
    {
        BBSettingsSection.General => "Theme, startup and app info.",
        BBSettingsSection.Brain => "The AI model Brains thinks with.",
        BBSettingsSection.Voice => "How Brains sounds when it talks back.",
        BBSettingsSection.Microphone => "How Brains listens to you.",
        BBSettingsSection.Shortcuts => "Hold the keys, speak, let go.",
        BBSettingsSection.Cursor => "The Brains pointer that lives on your screen.",
        BBSettingsSection.Screen => "What Brains can see, and where it looks.",
        BBSettingsSection.Skills => "Teach Brains how to write in different apps.",
        BBSettingsSection.Agent => "Background jobs, routines and what Brains remembers about you.",
        _ => "Your keys, your history, your control.",
    };

    private static string SectionGlyph(BBSettingsSection section) => section switch
    {
        BBSettingsSection.General => Glyph.Gear,
        BBSettingsSection.Brain => Glyph.Brain,
        BBSettingsSection.Voice => Glyph.Waveform,
        BBSettingsSection.Microphone => Glyph.Mic,
        BBSettingsSection.Shortcuts => Glyph.Keyboard,
        BBSettingsSection.Cursor => Glyph.Pointer,
        BBSettingsSection.Screen => Glyph.Monitor,
        BBSettingsSection.Skills => Glyph.Sparkles,
        BBSettingsSection.Agent => "\uE945",
        _ => Glyph.Lock,
    };

    private UIElement BuildSidebar()
    {
        var sidebar = new DockPanel();
        sidebar.SetResourceReference(Panel.BackgroundProperty, "SidebarBackground");

        var backLabel = Ui.Text("Back", 13, FontWeights.Medium, "TextSecondary");
        backLabel.VerticalAlignment = VerticalAlignment.Center;
        var backPill = Ui.Box(Ui.Row(4, Ui.Icon(Glyph.ChevronLeft, 11, "TextSecondary"), backLabel), "SubtleFill", 14);
        backPill.Height = 28;
        backPill.Padding = new Thickness(10, 0, 10, 0);
        var settingsTitle = Ui.Text("Settings", 17, FontWeights.Bold, "TextPrimary");
        settingsTitle.VerticalAlignment = VerticalAlignment.Center;
        var backButton = Ui.Clickable(backPill, onBack);
        // The header sits in the window's drag area; the button must still be clickable.
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(backButton, true);
        var header = Ui.Row(10, backButton, settingsTitle);
        header.Margin = new Thickness(14, 16, 14, 16);
        DockPanel.SetDock(header, Dock.Top);
        sidebar.Children.Add(header);

        var version = Ui.Text($"Brains {typeof(SettingsView).Assembly.GetName().Version?.ToString(3)} · BrainsBalance", 11, FontWeights.Normal, "TextTertiary");
        version.Margin = new Thickness(18, 0, 18, 14);
        DockPanel.SetDock(version, Dock.Bottom);
        sidebar.Children.Add(version);

        sidebar.Children.Add(sectionList);
        var withEdge = new Grid { Children = { sidebar } };
        var edge = Ui.Box(null, "Hairline");
        edge.Width = 1;
        edge.HorizontalAlignment = HorizontalAlignment.Right;
        withEdge.Children.Add(edge);
        return withEdge;
    }

    private void RenderSectionList()
    {
        sectionList.Children.Clear();
        void Group(string? title, params BBSettingsSection[] sections)
        {
            if (title is not null)
            {
                var label = Ui.Text(title, 10, FontWeights.SemiBold, "TextTertiary");
                label.Margin = new Thickness(18, 14, 18, 4);
                sectionList.Children.Add(label);
            }
            foreach (var section in sections) { sectionList.Children.Add(SectionRow(section)); }
        }
        Group(null, BBSettingsSection.General, BBSettingsSection.Brain);
        Group("Brains", BBSettingsSection.Voice, BBSettingsSection.Microphone, BBSettingsSection.Shortcuts, BBSettingsSection.Cursor, BBSettingsSection.Screen);
        Group("WORK", BBSettingsSection.Agent, BBSettingsSection.Skills, BBSettingsSection.Privacy);
    }

    private FrameworkElement SectionRow(BBSettingsSection section)
    {
        var isSelected = section == selectedSection;
        var brushKey = isSelected ? "TextPrimary" : "TextSecondary";
        var icon = Ui.Icon(SectionGlyph(section), 12, brushKey);
        icon.Width = 18;
        var title = Ui.Text(Title(section), 13, FontWeights.Medium, brushKey);
        title.VerticalAlignment = VerticalAlignment.Center;
        var row = Ui.Box(Ui.Row(10, icon, title), isSelected ? "RowSelected" : "Transparent", 9);
        row.Height = 34;
        row.Padding = new Thickness(12, 0, 12, 0);
        if (!isSelected) { Ui.HoverFill(row, "Transparent", "RowHover"); }
        var button = Ui.Clickable(row, () =>
        {
            selectedSection = section;
            Render();
        });
        button.Margin = new Thickness(8, 0, 8, 2);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return button;
    }

    private void Render()
    {
        RenderSectionList();
        content.Children.Clear();
        var title = Ui.Text(Title(selectedSection), 22, FontWeights.Bold, "TextPrimary");
        var subtitle = Ui.Text(Subtitle(selectedSection), 13, FontWeights.Normal, "TextTertiary");
        subtitle.Margin = new Thickness(0, 4, 0, 22);
        content.Children.Add(title);
        content.Children.Add(subtitle);
        var body = selectedSection switch
        {
            BBSettingsSection.General => GeneralSection(),
            BBSettingsSection.Brain => BrainSection(),
            BBSettingsSection.Voice => VoiceSection(),
            BBSettingsSection.Microphone => MicrophoneSection(),
            BBSettingsSection.Shortcuts => ShortcutsSection(),
            BBSettingsSection.Cursor => CursorSection(),
            BBSettingsSection.Screen => ScreenSection(),
            BBSettingsSection.Skills => SkillsSection(),
            BBSettingsSection.Agent => AgentSection(),
            _ => PrivacySection(),
        };
        content.Children.Add(body);
    }

    private UIElement AgentSection()
    {
        var factsPanel = new StackPanel();
        void RenderFacts()
        {
            factsPanel.Children.Clear();
            var facts = BB.Jobs.Memory.Facts();
            if (facts.Count == 0)
            {
                factsPanel.Children.Add(Ui.SettingsRow("Nothing remembered yet", null, null, showsDivider: false));
                return;
            }
            for (var index = 0; index < facts.Count; index++)
            {
                var fact = facts[index];
                var forget = Ui.Clickable(Ui.Icon(Glyph.Cancel, 10, "TextTertiary"), () => { BB.Jobs.Memory.Forget(fact); RenderFacts(); }, "Forget this");
                factsPanel.Children.Add(Ui.SettingsRow(fact, null, forget, showsDivider: index < facts.Count - 1));
            }
        }
        RenderFacts();

        var openFolder = Ui.PillButton("Open folder", () =>
        {
            Directory.CreateDirectory(BB.Jobs.JobStore.WorkspaceDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(BB.Jobs.JobStore.WorkspaceDirectory) { UseShellExecute = true });
        });
        var memoryButtons = Ui.Row(8,
            Ui.PillButton("Edit memory file", () =>
            {
                BB.Jobs.Memory.EnsureFileExists();
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(BB.Jobs.Memory.FilePath) { UseShellExecute = true });
            }),
            Ui.PillButton("Refresh", RenderFacts),
            Ui.PillButton("Forget everything", () => { BB.Jobs.Memory.ForgetEverything(); RenderFacts(); }));

        return Stack(
            Ui.GroupLabel("Jobs"),
            Card(
                Ui.SettingsRow("Start a job", "Hold Ctrl + Win and say “Brains agent, …”, ask Brains for research or a file in chat, or use the Agent tab. Jobs use free tools: web search, web pages, Wikipedia, weather and files.", null),
                Ui.SettingsRow("Job files", BB.Jobs.JobStore.WorkspaceDirectory, openFolder),
                Ui.SettingsRow("Notify me when a job is done", "A banner when Brains finishes a job or a routine.",
                    Ui.Switch(Settings.Shared.GetBool("bbJobNotificationsEnabled", true), isOn => Settings.Shared.Set("bbJobNotificationsEnabled", isOn))),
                Ui.SettingsRow("Quick peek on the notch", "Point at the small tab at the top of the screen to see Talk, Chat, New job and recent jobs.",
                    Ui.Switch(StatusIsland.IsQuickPeekEnabled, isOn => { StatusIsland.IsQuickPeekEnabled = isOn; companion.StatusIsland.RefreshIdle(); }), showsDivider: false)),
            Ui.GroupLabel("Memory"),
            Card(
                Ui.SettingsRow("Remember things about me", "Brains keeps short notes (your name, work, preferences) in a file on this PC and uses them in every chat. Say “remember …” to add one.",
                    Ui.Switch(BB.Jobs.Memory.IsEnabled, isOn => BB.Jobs.Memory.IsEnabled = isOn)),
                factsPanel),
            memoryButtons);
    }

    private static StackPanel Stack(params UIElement[] children)
    {
        var stack = new StackPanel();
        foreach (var child in children)
        {
            if (child is FrameworkElement element && stack.Children.Count > 0)
            {
                // Group labels sit 8 above their card; blocks are 18 apart.
                var previous = stack.Children[^1];
                element.Margin = new Thickness(element.Margin.Left, previous is TextBlock ? 8 : 18, element.Margin.Right, element.Margin.Bottom);
            }
            stack.Children.Add(child);
        }
        return stack;
    }

    private static Border Card(params FrameworkElement[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows) { stack.Children.Add(row); }
        return Ui.Card(stack);
    }

    // ——— General ———

    private UIElement GeneralSection()
    {
        var themes = new[] { BBAppearance.System, BBAppearance.Light, BBAppearance.Dark };
        var themePicker = Ui.Segmented(themes.Select(Theme.DisplayName).ToList(), Array.IndexOf(themes, Theme.Appearance), index => Theme.Appearance = themes[index], 220);
        var openAtLogin = Ui.Switch(StartupRegistration.IsEnabled, StartupRegistration.SetEnabled);
        return Stack(
            Ui.GroupLabel("Appearance"),
            Card(Ui.SettingsRow("Theme", "Auto follows your PC's light or dark mode.", themePicker, showsDivider: false)),
            Ui.GroupLabel("App"),
            Card(
                Ui.SettingsRow("Open Brains when I sign in", "So Brains is always one shortcut away.", openAtLogin),
                Ui.SettingsRow("Version", $"Brains {typeof(SettingsView).Assembly.GetName().Version?.ToString(3)} · © 2026 BrainsBalance", null),
                Ui.SettingsRow("Replay the welcome tour", "See Brains introduce itself again.", Ui.PillButton("Replay", () =>
                {
                    Settings.Shared.Set("hasCompletedOnboarding", false);
                    onBack();
                })),
                Ui.SettingsRow("Diagnostics log", "Helpful when something doesn't work. Stays on your PC.", Ui.PillButton("Show", () =>
                {
                    Directory.CreateDirectory(Paths.LogsDirectory);
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Paths.LogFile}\"") { UseShellExecute = true });
                }), showsDivider: false)),
            Card(Ui.SettingsRow("Quit Brains", "Stops Brains and its speech engines.", Ui.PillButton("Quit", () => BBApplication.Quit()), showsDivider: false)));
    }

    // ——— AI ———

    private UIElement BrainSection()
    {
        if (BuiltInKeys.HasBrain)
        {
            var ready = Ui.Text("Brains' brain is built in and ready. Nothing to set up.", 13, FontWeights.Normal, "TextSecondary", wrap: true);
            ready.Margin = new Thickness(16);
            return BuiltInKeys.Value("openrouter-api-key") is null
                ? Stack(Ui.GroupLabel("Brain"), Ui.Card(ready), CodingKeyCard())
                : Stack(Ui.GroupLabel("Brain"), Ui.Card(ready));
        }
        var link = HomeHeroView.StatusAction(Glyph.Sparkles, "Get your free key →", () => OpenUrl("https://z.ai/manage-apikey/apikey-list"));
        var help = Ui.Row(4, Ui.Text("Need one? It's free:", 11, FontWeights.Medium, "TextTertiary"), link);
        var keyArea = Ui.Column(8, ApiKeyField("Brains key", ApiKeyKind.Zai), help);
        keyArea.Margin = new Thickness(16);
        return Stack(
            Ui.GroupLabel("API key"),
            Ui.Card(keyArea),
            CodingKeyCard());
    }

    /// <summary>The free key for the coding brain, until one is built in.</summary>
    private UIElement CodingKeyCard()
    {
        var link = HomeHeroView.StatusAction(Glyph.Sparkles, "Get your free key →", () => OpenUrl("https://openrouter.ai/keys"));
        var area = Ui.Column(8, ApiKeyField("Coding key", ApiKeyKind.OpenRouter), Ui.Row(4, Ui.Text("Free, for the coding brain:", 11, FontWeights.Medium, "TextTertiary"), link));
        area.Margin = new Thickness(16);
        return Ui.Card(area);
    }

    // ——— Voice ———

    private UIElement VoiceSection()
    {
        var genders = new[] { "female", "male" };
        var englishPicker = Ui.Segmented(new[] { "Bella", "Michael" }, Array.IndexOf(genders, Settings.Shared.GetString("buddyVoiceGender", "female")) is var index && index >= 0 ? index : 0,
            selected => Settings.Shared.Set("buddyVoiceGender", genders[selected]), 160);

        var persianCards = new UniformGrid { Columns = 2 };
        var previewMessage = Ui.Text("", 11, FontWeights.Normal, "WarningText", wrap: true);
        previewMessage.Visibility = Visibility.Collapsed;
        void RenderPersianCards()
        {
            persianCards.Children.Clear();
            foreach (var voice in new[] { PersianVoice.Dilara, PersianVoice.Farid })
            {
                var card = PersianVoiceCard(voice, SpeechOutputEngine.CurrentPersianVoice == voice, () =>
                {
                    Settings.Shared.Set(SpeechOutputEngine.PersianVoiceSettingKey, voice == PersianVoice.Farid ? "farid" : "dilara");
                    previewMessage.Visibility = Visibility.Collapsed;
                    RenderPersianCards();
                }, async spinner =>
                {
                    previewMessage.Visibility = Visibility.Collapsed;
                    var errorMessage = await SpeechOutputEngine.Shared.PreviewPersianVoiceAsync(voice);
                    spinner();
                    if (errorMessage is not null)
                    {
                        previewMessage.Text = errorMessage;
                        previewMessage.Visibility = Visibility.Visible;
                    }
                });
                card.Margin = persianCards.Children.Count == 0 ? new Thickness(0, 0, 7, 0) : new Thickness(7, 0, 0, 0);
                persianCards.Children.Add(card);
            }
        }
        RenderPersianCards();

        var azureHelp = Ui.Row(4, Ui.Text("Need one? It's free:", 11, FontWeights.Medium, "TextTertiary"),
            HomeHeroView.StatusAction(Glyph.Sparkles, "Create an Azure Speech key →", () => OpenUrl("https://portal.azure.com/#create/Microsoft.CognitiveServicesSpeechServices")));
        var azureCard = Ui.Column(10,
            Ui.Text("Dilara and Farid are Microsoft's neural Persian voices. They speak through your own free Azure Speech key (F0 tier: 500,000 characters a month — plenty for daily use). Without a key, Brains speaks Persian with a small built-in backup voice.", 11, FontWeights.Normal, "TextTertiary", wrap: true),
            ApiKeyField("Azure Speech key", ApiKeyKind.AzureSpeech),
            ApiKeyField("Azure region (e.g. eastus)", ApiKeyKind.AzureSpeechRegion, isSecret: false),
            azureHelp);
        azureCard.Margin = new Thickness(16);

        var elevenLabs = Ui.Column(10, Ui.Text("ElevenLabs gives Brains a premium English voice.", 11, FontWeights.Normal, "TextTertiary"), ApiKeyField("ElevenLabs key", ApiKeyKind.ElevenLabs));
        elevenLabs.Margin = new Thickness(16);

        var speedValue = Ui.Text($"{VoicePreferences.SpeedMultiplier:0.0}×", 12, FontWeights.SemiBold, "TextSecondary");
        speedValue.Width = 34;
        speedValue.TextAlignment = TextAlignment.Right;
        speedValue.VerticalAlignment = VerticalAlignment.Center;
        var speedSlider = new Slider { Minimum = 0.5, Maximum = 1.5, TickFrequency = 0.1, IsSnapToTickEnabled = true, Value = VoicePreferences.SpeedMultiplier, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        speedSlider.ValueChanged += (_, _) =>
        {
            VoicePreferences.SpeedMultiplier = speedSlider.Value;
            speedValue.Text = $"{speedSlider.Value:0.0}×";
        };

        return Stack(
            Ui.GroupLabel("How Brains talks"),
            Card(
                Ui.SettingsRow("Speed", "From relaxed (0.5×) to quick (1.5×).", Ui.Row(10, speedSlider, speedValue)),
                Ui.SettingsRow("Real-time graphics", "While Brains explains something out loud, it sketches it on a whiteboard card next to what you're looking at, and circles or labels things on your screen.",
                    Ui.Switch(BB.Sketching.SketchClient.IsEnabled, isOn => BB.Sketching.SketchClient.IsEnabled = isOn)),
                Ui.SettingsRow("Captions", "Show what Brains says as text at the top of the screen while it talks.", Ui.Switch(VoicePreferences.ShowsCaptions, isOn => VoicePreferences.ShowsCaptions = isOn), showsDivider: false)),
            Ui.GroupLabel("Built-in voice"),
            Card(
                Ui.SettingsRow("English voice", "Natural voices that run on this PC — free and private.", englishPicker),
                Ui.SettingsRow("Voice pack", null, VoicePackStatus.Create(isCompact: false), showsDivider: false)),
            Ui.GroupLabel("Persian voice · صدای فارسی"),
            Ui.Column(10, persianCards, previewMessage),
            Ui.Card(azureCard),
            Ui.GroupLabel("Premium English voice (optional)"),
            Ui.Card(elevenLabs));
    }

    private static FrameworkElement PersianVoiceCard(PersianVoice voice, bool isSelected, Action select, Func<Action, Task> preview)
    {
        var name = voice == PersianVoice.Farid ? "Farid · فرید" : "Dilara · دلارا";
        var summary = voice == PersianVoice.Farid ? "Male · calm and natural" : "Female · warm and natural";
        var radio = Ui.Icon(isSelected ? Glyph.CheckCircle : Glyph.Circle, 16, isSelected ? "AccentText" : "TextTertiary");
        var texts = Ui.Column(2, Ui.Text(name, 13, FontWeights.SemiBold, "TextPrimary"), Ui.Text(summary, 11, FontWeights.Normal, "TextTertiary"));
        texts.Margin = new Thickness(10, 0, 4, 0);
        texts.VerticalAlignment = VerticalAlignment.Center;

        var playIcon = Ui.Icon(Glyph.Play, 16, "TextSecondary");
        var playCircle = Ui.Box(playIcon, "Transparent", 12, "TextSecondary", 1.2);
        playCircle.Width = 24;
        playCircle.Height = 24;
        var playButton = Ui.Clickable(playCircle, () => { }, "Hear a sample");
        playButton.Click += async (_, _) =>
        {
            playIcon.Text = "…";
            await preview(() => playIcon.Text = Glyph.Play);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(radio);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        Grid.SetColumn(playButton, 2);
        grid.Children.Add(playButton);

        var card = Ui.Box(grid, isSelected ? "SubtleFill" : "CardBackground", 12, isSelected ? "AccentTextFaint" : "Hairline");
        card.Padding = new Thickness(14, 12, 14, 12);
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonUp += (_, eventArgs) =>
        {
            if (eventArgs.OriginalSource is DependencyObject source && IsInside(source, playButton)) { return; }
            select();
        };
        return card;
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current))
        {
            if (current == container) { return true; }
        }
        return false;
    }

    // ——— Microphone ———

    private UIElement MicrophoneSection()
    {
        var languages = new[] { "auto", "en", "fa" };
        var languagePicker = Ui.Segmented(new[] { "Auto", "English", "فارسی" }, Math.Max(0, Array.IndexOf(languages, Settings.Shared.GetString("buddyListeningLanguage", "auto"))),
            index => Settings.Shared.Set("buddyListeningLanguage", languages[index]), 220);
        var hasMicrophone = MicrophoneRecorder.HasMicrophone();
        var permission = Ui.Icon(hasMicrophone ? Glyph.CheckCircle : Glyph.Warning, 15, hasMicrophone ? "Success" : "Warning");
        return Stack(
            Ui.GroupLabel("Input"),
            Card(
                Ui.SettingsRow("Microphone", MicrophoneRecorder.DefaultMicrophoneName(), Ui.PillButton("Sound Settings", () => OpenUrl("ms-settings:sound"))),
                Ui.SettingsRow("Permission", hasMicrophone ? "Allowed" : "No microphone, or apps aren't allowed to use it", hasMicrophone ? permission : Ui.PillButton("Open Settings", () => OpenUrl("ms-settings:privacy-microphone")), showsDivider: false)),
            Ui.GroupLabel("Language"),
            Card(
                Ui.SettingsRow("I speak", "Auto understands both but adds about a second. Pick one for the fastest replies.", languagePicker),
                Ui.SettingsRow("Speech engine", "Runs on this PC. Loads when you press a shortcut and sleeps after 3 idle minutes.", SpeechEngineStatus.Create(), showsDivider: false)));
    }

    // ——— Shortcuts ———

    private UIElement ShortcutsSection()
    {
        FrameworkElement Keys(params string[] keys)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var key in keys)
            {
                var cap = Ui.KeyCap(key);
                if (row.Children.Count > 0) { cap.Margin = new Thickness(4, 0, 0, 0); }
                row.Children.Add(cap);
            }
            return row;
        }
        var dictateSwitch = Ui.Switch(Settings.Shared.GetBool("isDictateShortcutEnabled", true), isOn => Settings.Shared.Set("isDictateShortcutEnabled", isOn));
        return Stack(
            Card(
                Ui.SettingsRow("Talk to Brains", "Ask about your screen; Brains answers and points.", Keys("Ctrl", "Win")),
                Ui.SettingsRow("Circle to ask", "Hold Ctrl + Win and draw around something.", Keys("Ctrl+Win", "+ draw")),
                Ui.SettingsRow("Dictate", "Type what you say, anywhere.", Keys("Right Ctrl")),
                Ui.SettingsRow("Write with screen", "Brains writes the text for you.", Keys("Alt", "Win")),
                Ui.SettingsRow("Focus on an area", "Drag a box; press again to clear.", Keys("Ctrl", "Win", "S")),
                Ui.SettingsRow("Stop Brains", "Cancels thinking and speaking.", Keys("Esc"), showsDivider: false)),
            Card(Ui.SettingsRow("Use Right Ctrl for dictation", "Turn off if you use Right Ctrl on its own for something else.", dictateSwitch, showsDivider: false)));
    }

    // ——— Cursor ———

    private UIElement CursorSection()
    {
        var grid = new UniformGrid { Columns = 3 };
        void RenderSwatches()
        {
            grid.Children.Clear();
            foreach (var color in Enum.GetValues<BBCursorColor>())
            {
                var swatch = CursorSwatch(color, CursorColors.Current == color, () =>
                {
                    Settings.Shared.Set("bbCursorColor", color.ToString().ToLowerInvariant());
                    companion.CursorBuddy.ApplyColors();
                    RenderSwatches();
                });
                swatch.Margin = new Thickness(0, 0, 12, 12);
                grid.Children.Add(swatch);
            }
        }
        RenderSwatches();
        var hideSwitch = Ui.Switch(!companion.IsCursorEnabled, isHidden => companion.IsCursorEnabled = !isHidden);
        return Stack(
            Ui.GroupLabel("Color"),
            grid,
            Ui.GroupLabel("Visibility"),
            Card(Ui.SettingsRow("Hide floating cursor", "Hides the pointer and stops it following you. It still appears while Brains is helping.", hideSwitch, showsDivider: false)));
    }

    private static FrameworkElement CursorSwatch(BBCursorColor color, bool isSelected, Action onSelect)
    {
        var cursorColor = CursorColors.ColorOf(color);
        var triangle = new Path
        {
            Data = Geometry.Parse("M 11,1.5 L 0,20.5 L 22,20.5 Z"),
            Fill = new SolidColorBrush(cursorColor),
            Width = 22,
            Height = 22,
            Stretch = Stretch.Uniform,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(-35),
            Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Color = CursorColors.GlowOf(color), Opacity = 0.8 },
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var name = Ui.Text(CursorColors.DisplayName(color), 11, FontWeights.Medium, "TextSecondary");
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.Margin = new Thickness(0, 8, 0, 0);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { triangle, name } };
        var tile = new Grid { Children = { stack } };
        if (isSelected)
        {
            var check = new Grid { Width = 15, Height = 15, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 8, 0) };
            check.Children.Add(new Ellipse { Fill = new SolidColorBrush(Theme.Hex("#3380FF")) });
            check.Children.Add(new TextBlock { Text = Glyph.Check, FontFamily = Ui.IconFont, FontSize = 8, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            tile.Children.Add(check);
        }
        var box = new Border
        {
            Height = 96,
            CornerRadius = new CornerRadius(14),
            Child = tile,
            BorderThickness = new Thickness(isSelected ? 2 : 1),
        };
        box.SetResourceReference(Border.BackgroundProperty, "SwatchBackground");
        if (isSelected) { box.BorderBrush = new SolidColorBrush(CursorColors.GlowOf(color)); }
        else
        {
            box.SetResourceReference(Border.BorderBrushProperty, "Hairline");
            box.MouseEnter += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "SubtleStroke");
            box.MouseLeave += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "Hairline");
        }
        return Ui.Clickable(box, onSelect);
    }

    // ——— Screen ———

    private UIElement ScreenSection()
    {
        var result = Ui.Text("", 12, FontWeights.Normal, "TextSecondary", wrap: true);
        result.Margin = new Thickness(16, 0, 16, 12);
        result.Visibility = Visibility.Collapsed;
        Button? testButton = null;
        testButton = Ui.PillButton("Run test", async () =>
        {
            result.Visibility = Visibility.Visible;
            result.Text = "Testing…";
            result.Text = await companion.RunScreenReadingTestAsync();
        }, prominent: true);

        var focusButtons = new StackPanel { Orientation = Orientation.Horizontal };
        if (companion.FocusRegion is not null)
        {
            var clear = Ui.PillButton("Clear", () => { companion.ClearFocusRegion(); Render(); });
            clear.Margin = new Thickness(0, 0, 8, 0);
            focusButtons.Children.Add(clear);
        }
        focusButtons.Children.Add(Ui.PillButton("Select area", companion.BeginFocusRegionSelection, prominent: true));

        return Stack(
            Ui.GroupLabel("Screen reading"),
            Card(
                Ui.SettingsRow("Test screen reading", "Checks that Brains can see and read your screen right now.", testButton),
                result,
                Ui.SettingsRow("Screen capture", "Windows lets Brains see the screen only when you press a shortcut. Brains' own windows are hidden from its screenshots.", Ui.Icon(Glyph.CheckCircle, 15, "Success"), showsDivider: false)),
            Ui.GroupLabel("Focus area"),
            Card(Ui.SettingsRow(companion.FocusRegion is null ? "Whole screen" : "Focused on a selected area", "Drag a box and Brains looks only there, in sharper detail. Shortcut: Ctrl+Win+S.", focusButtons, showsDivider: false)));
    }

    // ——— Skills ———

    private UIElement SkillsSection()
    {
        var store = SkillStore.Shared;
        var rows = store.Skills.Select((skill, index) => Ui.SettingsRow(
            skill.Name,
            skill.AppKeywords.Count == 0 ? "All apps" : string.Join(", ", skill.AppKeywords),
            Ui.Switch(store.IsEnabled(skill), isOn => store.SetEnabled(isOn, skill)),
            showsDivider: index < store.Skills.Count - 1)).ToArray();
        var buttons = Ui.Row(8,
            Ui.PillButton("Open Skills Folder", () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.SkillsDirectory}\"") { UseShellExecute = true })),
            Ui.PillButton("Reload", () => { store.Reload(); Render(); }));
        return Stack(Card(rows), buttons);
    }

    // ——— Privacy ———

    private UIElement PrivacySection()
    {
        var helloSwitch = Ui.Switch(KeyStore.Shared.IsHelloLockEnabled, isOn => KeyStore.Shared.IsHelloLockEnabled = isOn);
        var historySwitch = Ui.Switch(ConversationStore.Shared.IsHistorySavingEnabled, isOn => ConversationStore.Shared.IsHistorySavingEnabled = isOn);
        var deleteButton = Ui.PillButton("Delete…", () =>
        {
            var answer = MessageBox.Show(Window.GetWindow(this), "Delete all chats? This can't be undone.", "Brains", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.OK) { ConversationStore.Shared.DeleteAllConversations(); }
        });
        return Stack(
            Ui.GroupLabel("Keys"),
            Card(Ui.SettingsRow("Unlock Brains with Windows Hello", "API keys are encrypted so only your Windows account can read them.", helloSwitch, showsDivider: false)),
            Ui.GroupLabel("History"),
            Card(
                Ui.SettingsRow("Keep chat history on this PC", "Only text is saved — never screenshots or audio. Screenshots are taken only when you use Brains.", historySwitch),
                Ui.SettingsRow("Delete all chats", "Can't be undone.", deleteButton, showsDivider: false)));
    }

    // ——— Shared pieces ———

    public static FrameworkElement ApiKeyField(string title, ApiKeyKind kind, bool isSecret = true)
    {
        var keyStore = KeyStore.Shared;
        var label = Ui.Text(title, 12, FontWeights.Normal, "TextPrimary");
        label.Width = 170;
        label.VerticalAlignment = VerticalAlignment.Center;

        Control input;
        Func<string> readValue;
        Action clearValue;
        if (isSecret)
        {
            var passwordBox = new PasswordBox { FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(8, 0, 8, 0) };
            input = passwordBox;
            readValue = () => passwordBox.Password;
            clearValue = () => passwordBox.Password = "";
        }
        else
        {
            var textBox = new TextBox { FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(8, 0, 8, 0) };
            textBox.SetResourceReference(TextBoxBase.CaretBrushProperty, "TextPrimary");
            input = textBox;
            readValue = () => textBox.Text;
            clearValue = () => textBox.Text = "";
        }
        input.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        input.FocusVisualStyle = null;

        var placeholder = Ui.Text(keyStore.HasValue(kind) ? "Saved ✓ — paste to replace" : (isSecret ? "Paste here" : "Type here"), 13, FontWeights.Normal, "TextTertiary");
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(10, 0, 0, 0);
        void UpdatePlaceholder() => placeholder.Visibility = readValue().Length == 0 ? Visibility.Visible : Visibility.Hidden;
        if (input is PasswordBox password) { password.PasswordChanged += (_, _) => UpdatePlaceholder(); }
        if (input is TextBox text) { text.TextChanged += (_, _) => UpdatePlaceholder(); }

        var field = Ui.Box(new Grid { Children = { input, placeholder } }, "CardBackground", 7, "SubtleStroke");
        field.Height = 30;
        field.Margin = new Thickness(0, 0, 8, 0);

        var save = Ui.PillButton("Save", () =>
        {
            var value = readValue().Trim();
            if (value.Length == 0) { return; }
            keyStore.Save(kind, value);
            clearValue();
            Ui.SetMixedText(placeholder, "Saved ✓ — paste to replace");
            UpdatePlaceholder();
        });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(label);
        Grid.SetColumn(field, 1);
        grid.Children.Add(field);
        Grid.SetColumn(save, 2);
        grid.Children.Add(save);
        return grid;
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception exception) { Log.Error("Couldn't open " + url, exception); }
    }
}
