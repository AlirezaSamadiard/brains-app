using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using BB.Agents;
using BB.Chat;
using BB.Infra;
using BB.Windows.Overlays;
using BB.Windows.Services;
using BB.Windows.Talk;

namespace BB.Windows.UI;

/// <summary>
/// BB's window (Mac: BuddyMainWindow): 1020×660, a 272-wide chat sidebar on
/// the left and, on the right, either the brain hero with the mic pill and
/// buddy picker, or the open chat. Settings and onboarding replace the
/// content. Custom chrome with Windows caption buttons top-right.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly CompanionManager companion;
    private readonly Grid contentHost = new();
    private readonly Grid captionButtons;
    private bool isSidebarVisible = true;
    private bool isSettingsPresented;
    private BBSettingsSection settingsInitialSection = BBSettingsSection.General;
    private string searchText = "";

    // Live parts of the main layout, rebuilt when the chat list changes.
    private StackPanel? conversationList;
    private ConversationView? conversationView;
    private Guid? shownConversationId;
    private HomeHeroView? heroView;
    private Border? mainArea;
    /// <summary>The two sides of BB: Chat (talk and ask) and Agent (background jobs).</summary>
    private bool isAgentSideSelected;
    private AgentJobsView? agentJobsView;
    private Guid? lastActiveConversationId;
    private FrameworkElement? chatAgentSwitch;

    public MainWindow(CompanionManager companion)
    {
        this.companion = companion;
        Title = "Brains";
        Width = 1020;
        Height = 660;
        MinWidth = 780;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/app-icon-1024.png"));
        SetResourceReference(BackgroundProperty, "WindowBackground");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 36,
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false,
            CornerRadius = new CornerRadius(0),
        });
        RestoreSavedBounds();

        captionButtons = BuildCaptionButtons();
        var root = new Grid();
        root.Children.Add(contentHost);
        root.Children.Add(captionButtons);
        Content = root;

        Closing += (_, eventArgs) =>
        {
            // Closing the window keeps BB running in the tray, like the Mac.
            eventArgs.Cancel = true;
            SaveBounds();
            Hide();
        };
        StateChanged += (_, _) => UpdateMaximizeGlyph();
        ConversationStore.Shared.Changed += OnConversationsChanged;
        BB.Jobs.JobStore.Shared.Changed += () => Dispatcher.BeginInvoke(RefreshChatAgentSwitch);
        companion.MainWindowHiddenForSelection += hidden =>
        {
            if (hidden) { wasVisibleBeforeSelection = IsVisible; Hide(); }
            else if (wasVisibleBeforeSelection) { ShowAndActivate(); }
        };
        PreviewKeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key == Key.Escape && isSettingsPresented)
            {
                isSettingsPresented = false;
                Rebuild();
                eventArgs.Handled = true;
            }
            else if (eventArgs.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ShowSettings(BBSettingsSection.General);
                eventArgs.Handled = true;
            }
        };
        Rebuild();
    }

    private bool wasVisibleBeforeSelection;

    public static bool NeedsSetup =>
        !Settings.Shared.GetBool("hasCompletedOnboarding", false) || !KeyStore.Shared.HasValue(ApiKeyKind.Zai);

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) { WindowState = WindowState.Normal; }
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void ToggleVisibility()
    {
        if (IsVisible && IsActive) { SaveBounds(); Hide(); }
        else { ShowAndActivate(); }
    }

    public void ShowSettings(BBSettingsSection section)
    {
        settingsInitialSection = section;
        if (!NeedsSetup) { isSettingsPresented = true; }
        Rebuild();
        ShowAndActivate();
    }

    // ——— Layout ———

    public void Rebuild()
    {
        contentHost.Children.Clear();
        conversationList = null;
        conversationView = null;
        shownConversationId = null;
        heroView = null;
        if (NeedsSetup)
        {
            contentHost.Children.Add(new OnboardingView(companion, () => Rebuild()));
        }
        else if (isSettingsPresented)
        {
            contentHost.Children.Add(new SettingsView(companion, settingsInitialSection, () =>
            {
                isSettingsPresented = false;
                Rebuild();
            }));
        }
        else
        {
            contentHost.Children.Add(BuildMainLayout());
        }
    }

    private UIElement BuildMainLayout()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = isSidebarVisible ? new GridLength(272) : new GridLength(0) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (isSidebarVisible) { grid.Children.Add(BuildSidebar()); }

        mainArea = new Border();
        Grid.SetColumn(mainArea, 1);
        grid.Children.Add(mainArea);
        RefreshMainArea();

        chatAgentSwitch = BuildChatAgentSwitch();
        Grid.SetColumn(chatAgentSwitch, 1);
        grid.Children.Add(chatAgentSwitch);

        if (!isSidebarVisible)
        {
            var showSidebar = Ui.Clickable(new Border { Width = 30, Height = 30, Background = Brushes.Transparent, Child = Ui.Icon(Glyph.SidebarShow, 14, "TextSecondary") }, () =>
            {
                isSidebarVisible = true;
                Rebuild();
            }, "Show sidebar");
            showSidebar.HorizontalAlignment = HorizontalAlignment.Left;
            showSidebar.VerticalAlignment = VerticalAlignment.Top;
            showSidebar.Margin = new Thickness(14, 12, 0, 0);
            WindowChrome.SetIsHitTestVisibleInChrome(showSidebar, true);
            Grid.SetColumn(showSidebar, 1);
            grid.Children.Add(showSidebar);
        }
        return grid;
    }

    private void RefreshMainArea()
    {
        if (mainArea is null) { return; }
        var activeConversation = ConversationStore.Shared.ActiveConversation;
        // Picking a chat (or starting one) goes back to the Chat side.
        if (activeConversation?.Id != lastActiveConversationId)
        {
            lastActiveConversationId = activeConversation?.Id;
            if (isAgentSideSelected) { isAgentSideSelected = false; RefreshChatAgentSwitch(); }
        }
        if (!isAgentSideSelected) { agentJobsView = null; }
        if (isAgentSideSelected)
        {
            heroView = null;
            conversationView = null;
            shownConversationId = null;
            agentJobsView ??= new AgentJobsView();
            if (mainArea.Child != agentJobsView) { mainArea.Child = agentJobsView; }
            return;
        }
        if (activeConversation is not null)
        {
            if (conversationView is null || shownConversationId != activeConversation.Id)
            {
                heroView = null;
                conversationView = new ConversationView(companion, activeConversation);
                shownConversationId = activeConversation.Id;
                mainArea.Child = conversationView;
            }
            else
            {
                conversationView.Refresh();
            }
        }
        else
        {
            conversationView = null;
            shownConversationId = null;
            if (heroView is null)
            {
                heroView = new HomeHeroView(companion);
                mainArea.Child = heroView;
            }
        }
    }

    private System.Windows.Threading.DispatcherTimer? listRefreshTimer;

    private void OnConversationsChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnConversationsChanged); return; }
        if (NeedsSetup || isSettingsPresented) { return; }
        RefreshMainArea();
        // The sidebar list redraws at most 4 times a second while a reply streams in.
        if (listRefreshTimer is null)
        {
            listRefreshTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            listRefreshTimer.Tick += (_, _) =>
            {
                listRefreshTimer!.Stop();
                RefreshConversationList();
            };
        }
        if (!listRefreshTimer.IsEnabled) { listRefreshTimer.Start(); }
    }

    // ——— Chat | Agent ———

    private FrameworkElement BuildChatAgentSwitch()
    {
        var host = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
        WindowChrome.SetIsHitTestVisibleInChrome(host, true);
        host.Child = SwitchContent();
        return host;
    }

    private void RefreshChatAgentSwitch()
    {
        if (chatAgentSwitch is Border host) { host.Child = SwitchContent(); }
    }

    private FrameworkElement SwitchContent()
    {
        FrameworkElement Segment(string title, string glyph, bool isSelected, string? badge, Action onClick)
        {
            var textKey = isSelected ? "ButtonLabel" : "TextSecondary";
            var label = Ui.Text(title, 12, FontWeights.SemiBold, textKey);
            label.VerticalAlignment = VerticalAlignment.Center;
            var row = Ui.Row(5, Ui.Icon(glyph, 10, textKey), label);
            if (badge is not null)
            {
                var badgeText = Ui.Text(badge, 9, FontWeights.Bold, textKey);
                badgeText.VerticalAlignment = VerticalAlignment.Center;
                var badgePill = Ui.Box(badgeText, isSelected ? "SubtleStroke" : "SubtleFillStrong", 7);
                badgePill.Height = 15;
                badgePill.Padding = new Thickness(5, 0, 5, 0);
                row.Children.Add(new Border { Width = 5 });
                row.Children.Add(badgePill);
            }
            var pill = Ui.Box(row, isSelected ? "PillBottom" : "Transparent", 13);
            pill.Height = 26;
            pill.Padding = new Thickness(12, 0, 12, 0);
            var button = Ui.Clickable(pill, onClick);
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            return button;
        }
        var segments = Ui.Row(2,
            Segment("Chat", Glyph.Chat, !isAgentSideSelected, null, () => SelectSide(agent: false)),
            Segment("Agent", Glyph.Sparkles, isAgentSideSelected, AgentBadge(), () => SelectSide(agent: true)));
        var container = Ui.Box(segments, "SubtleFill", 15, "Hairline");
        container.Padding = new Thickness(2);
        return container;
    }

    private void SelectSide(bool agent)
    {
        if (isAgentSideSelected == agent) { return; }
        isAgentSideSelected = agent;
        RefreshChatAgentSwitch();
        heroView = null;
        conversationView = null;
        shownConversationId = null;
        RefreshMainArea();
    }

    private static string? AgentBadge()
    {
        var activeCount = BB.Jobs.JobStore.Shared.ActiveJobs.Count;
        if (activeCount > 0) { return activeCount.ToString(); }
        var unreadCount = BB.Jobs.JobStore.Shared.UnreadFinishedCount;
        return unreadCount > 0 ? $"{unreadCount} new" : null;
    }

    /// <summary>Opens the Agent tab on a job (null = New job) — from the island, a banner or the tray.</summary>
    public void ShowAgent(Guid? jobId)
    {
        isSettingsPresented = false;
        if (contentHost.Children.Count == 0 || mainArea is null) { Rebuild(); }
        if (!isAgentSideSelected) { SelectSide(agent: true); }
        agentJobsView?.ShowJob(jobId);
        ShowAndActivate();
    }

    /// <summary>Opens the Chat side (from the island's quick peek).</summary>
    public void ShowChat()
    {
        if (isSettingsPresented) { isSettingsPresented = false; Rebuild(); }
        SelectSide(agent: false);
        ShowAndActivate();
    }

    // ——— Sidebar ———

    private UIElement BuildSidebar()
    {
        var sidebar = new DockPanel();
        sidebar.SetResourceReference(Panel.BackgroundProperty, "SidebarBackground");

        // Logo row
        var appIcon = new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/app-icon-1024.png")), Width = 30, Height = 30 };
        RenderOptions.SetBitmapScalingMode(appIcon, BitmapScalingMode.HighQuality);
        var logoRow = new Grid { Margin = new Thickness(16, 16, 16, 0) };
        logoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        logoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        logoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var appName = Ui.Text("Brains", 15, FontWeights.Bold, "TextPrimary");
        appName.VerticalAlignment = VerticalAlignment.Center;
        var nameRow = Ui.Row(8, appIcon, appName);
        logoRow.Children.Add(nameRow);
        var brandPill = BrandPill();
        Grid.SetColumn(brandPill, 2);
        logoRow.Children.Add(brandPill);
        DockPanel.SetDock(logoRow, Dock.Top);
        sidebar.Children.Add(logoRow);

        // Search row
        var hideSidebar = Ui.Clickable(new Border { Width = 30, Height = 30, Background = Brushes.Transparent, Child = Ui.Icon(Glyph.SidebarHide, 13, "TextSecondary") }, () =>
        {
            isSidebarVisible = false;
            Rebuild();
        }, "Hide sidebar");
        var searchBox = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 13, FontFamily = Ui.LatinFont, VerticalContentAlignment = VerticalAlignment.Center, Text = searchText, FocusVisualStyle = null };
        searchBox.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        searchBox.SetResourceReference(TextBoxBase.CaretBrushProperty, "TextPrimary");
        var searchPlaceholder = Ui.Text("Search", 13, FontWeights.Normal, "TextTertiary");
        searchPlaceholder.IsHitTestVisible = false;
        searchPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        searchPlaceholder.Margin = new Thickness(2, 0, 0, 0);
        searchPlaceholder.Visibility = searchText.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        searchBox.TextChanged += (_, _) =>
        {
            searchText = searchBox.Text;
            searchPlaceholder.Visibility = searchText.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            RefreshConversationList();
        };
        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var searchIcon = Ui.Icon(Glyph.Search, 12, "TextTertiary");
        searchIcon.Margin = new Thickness(0, 0, 6, 0);
        searchGrid.Children.Add(searchIcon);
        var searchInput = new Grid { Children = { searchPlaceholder, searchBox } };
        Grid.SetColumn(searchInput, 1);
        searchGrid.Children.Add(searchInput);
        var searchField = Ui.Box(searchGrid, "SubtleFill", 8);
        searchField.Height = 30;
        searchField.Padding = new Thickness(10, 0, 10, 0);
        searchField.Margin = new Thickness(8, 0, 8, 0);

        var plusBox = Ui.Box(Ui.Icon(Glyph.Add, 13, "TextPrimary"), "SubtleFill", 8);
        plusBox.Width = 30;
        plusBox.Height = 30;
        var plusButton = Ui.Clickable(plusBox, () => { }, "New chat with a buddy");
        plusButton.Click += (_, _) => NewChatMenu().IsOpen = true;
        plusButton.ContextMenu = NewChatMenu();
        plusButton.ContextMenu.PlacementTarget = plusButton;

        var searchRow = new Grid { Margin = new Thickness(12, 14, 12, 10) };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.Children.Add(hideSidebar);
        Grid.SetColumn(searchField, 1);
        searchRow.Children.Add(searchField);
        Grid.SetColumn(plusButton, 2);
        searchRow.Children.Add(plusButton);
        DockPanel.SetDock(searchRow, Dock.Top);
        sidebar.Children.Add(searchRow);

        // Bottom: tool pills, hairline, user row
        var userRow = BuildUserRow();
        DockPanel.SetDock(userRow, Dock.Bottom);
        sidebar.Children.Add(userRow);
        var hairline = Ui.Box(null, "Hairline");
        hairline.Height = 1;
        DockPanel.SetDock(hairline, Dock.Bottom);
        sidebar.Children.Add(hairline);
        var toolPills = Ui.Row(8,
            SidebarToolPill(companion.FocusRegion is null ? "Select area" : "Area on", Glyph.Viewfinder, companion.BeginFocusRegionSelection, "Drag a box on screen for Brains to focus on (Ctrl+Win+S)"),
            SidebarToolPill("Settings", Glyph.Sliders, () => ShowSettings(BBSettingsSection.General), null));
        toolPills.Margin = new Thickness(12, 10, 12, 10);
        DockPanel.SetDock(toolPills, Dock.Bottom);
        sidebar.Children.Add(toolPills);

        // Conversation list fills the rest.
        conversationList = new StackPanel { Margin = new Thickness(8, 0, 8, 0) };
        var scroller = new ScrollViewer { Content = conversationList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        sidebar.Children.Add(scroller);
        RefreshConversationList();

        var sidebarWithEdge = new Grid { Children = { sidebar } };
        var edge = Ui.Box(null, "Hairline");
        edge.Width = 1;
        edge.HorizontalAlignment = HorizontalAlignment.Right;
        sidebarWithEdge.Children.Add(edge);
        return sidebarWithEdge;
    }

    private ContextMenu NewChatMenu()
    {
        var menu = new ContextMenu();
        foreach (var agent in BBAgentInfo.All)
        {
            var details = BBAgentInfo.Details(agent);
            var item = new MenuItem { Header = $"New chat with {details.DisplayName}", Icon = AgentAvatar.Create(agent, 18) };
            item.Click += (_, _) => ConversationStore.Shared.StartNewConversation(agent);
            menu.Items.Add(item);
        }
        return menu;
    }

    private static FrameworkElement BrandPill()
    {
        var sparkle = Ui.Icon(Glyph.Sparkles, 10, "ButtonLabel");
        var label = Ui.Text("BrainsBalance", 11, FontWeights.Bold, "ButtonLabel");
        label.VerticalAlignment = VerticalAlignment.Center;
        var pill = Ui.Box(Ui.Row(5, sparkle, label), "PillGradient", 12, "SubtleStroke");
        pill.Height = 24;
        pill.Padding = new Thickness(10, 0, 10, 0);
        pill.VerticalAlignment = VerticalAlignment.Center;
        Ui.ApplyButtonGlow(pill, 6);
        return pill;
    }

    private static Button SidebarToolPill(string title, string glyph, Action onClick, string? tooltip)
    {
        var label = Ui.Text(title, 12, FontWeights.SemiBold, "TextSecondary");
        label.VerticalAlignment = VerticalAlignment.Center;
        var pill = Ui.Box(Ui.Row(6, Ui.Icon(glyph, 11, "TextSecondary"), label), "SubtleFill", 15);
        pill.Height = 30;
        pill.Padding = new Thickness(12, 0, 12, 0);
        Ui.HoverFill(pill, "SubtleFill", "SubtleFillStrong");
        return Ui.Clickable(pill, onClick, tooltip);
    }

    private UIElement BuildUserRow()
    {
        var initials = new TextBlock { Text = UserIdentity.Initials, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = Ui.LatinFont };
        var avatar = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = new LinearGradientBrush(Theme.Hex("#B9A8FF"), Theme.Hex("#4C8DFF"), new Point(0, 0), new Point(1, 1)),
            Child = initials,
        };
        var names = Ui.Column(1, Ui.Text(UserIdentity.FullName, 13, FontWeights.SemiBold, "TextPrimary"), Ui.Text("BrainsBalance", 11, FontWeights.Normal, "TextTertiary"));
        names.VerticalAlignment = VerticalAlignment.Center;
        names.Margin = new Thickness(10, 0, 0, 0);

        var appearance = Theme.Appearance;
        var themeGlyph = appearance switch { BBAppearance.Light => Glyph.Sun, BBAppearance.Dark => Glyph.Moon, _ => Glyph.HalfCircle };
        var themeToggle = Ui.Clickable(new Border { Width = 26, Height = 26, Background = Brushes.Transparent, Child = Ui.Icon(themeGlyph, 13, "TextSecondary") }, () =>
        {
            Theme.Appearance = Theme.Next(Theme.Appearance);
            Rebuild();
        }, $"Theme: {Theme.DisplayName(appearance)} — click to change");
        var gear = Ui.Clickable(new Border { Width = 26, Height = 26, Background = Brushes.Transparent, Child = Ui.Icon(Glyph.Gear, 14, "TextSecondary") }, () => ShowSettings(BBSettingsSection.General), "Settings");

        var row = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(avatar);
        Grid.SetColumn(names, 1);
        row.Children.Add(names);
        var trailing = Ui.Row(4, themeToggle, gear);
        trailing.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(trailing, 2);
        row.Children.Add(trailing);
        return row;
    }

    private void RefreshConversationList()
    {
        if (conversationList is null) { return; }
        conversationList.Children.Clear();
        var trimmedSearch = searchText.Trim();
        var conversations = ConversationStore.Shared.Conversations.Where(conversation =>
            trimmedSearch.Length == 0
            || conversation.Title.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase)
            || conversation.Messages.Any(message => message.Text.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase))).ToList();
        if (conversations.Count == 0)
        {
            var empty = Ui.Text(trimmedSearch.Length == 0 ? "No chats yet.\nHold Ctrl + Win to start talking." : "No matches.", 12, FontWeights.Normal, "TextTertiary", wrap: true);
            empty.TextAlignment = TextAlignment.Center;
            empty.Margin = new Thickness(0, 30, 0, 0);
            conversationList.Children.Add(empty);
            return;
        }
        foreach (var conversation in conversations)
        {
            conversationList.Children.Add(ConversationRow(conversation, conversation.Id == ConversationStore.Shared.ActiveConversationId));
        }
    }

    private static FrameworkElement ConversationRow(BuddyConversation conversation, bool isSelected)
    {
        var title = Ui.Text(conversation.Title, 13, FontWeights.SemiBold, "TextPrimary");
        var time = Ui.Text(RelativeTime(conversation.UpdatedAt), 11, FontWeights.Normal, "TextTertiary");
        var titleRow = new Grid();
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.Children.Add(title);
        time.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(time, 1);
        titleRow.Children.Add(time);
        var preview = Ui.Text(conversation.PreviewText.Length == 0 ? "…" : conversation.PreviewText, 12, FontWeights.Normal, "TextSecondary");
        preview.Margin = new Thickness(0, 3, 0, 0);
        var texts = new StackPanel { Children = { titleRow, preview }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(AgentAvatar.Create(conversation.Agent, 36));
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var row = Ui.Box(grid, isSelected ? "RowSelected" : null, 10);
        if (!isSelected) { row.Background = Brushes.Transparent; Ui.HoverFill(row, "Transparent", "RowHover"); }
        row.Padding = new Thickness(8);
        row.Margin = new Thickness(0, 0, 0, 2);
        var button = Ui.Clickable(row, () => ConversationStore.Shared.ActiveConversationId = conversation.Id);
        var deleteItem = new MenuItem { Header = "Delete chat" };
        deleteItem.Click += (_, _) => ConversationStore.Shared.DeleteConversation(conversation.Id);
        button.ContextMenu = new ContextMenu { Items = { deleteItem } };
        return button;
    }

    public static string RelativeTime(DateTime date)
    {
        var secondsAgo = (DateTime.Now - date).TotalSeconds;
        if (secondsAgo < 60) { return "Now"; }
        if (secondsAgo < 3600) { return $"{(int)(secondsAgo / 60)}m"; }
        if (date.Date == DateTime.Today) { return date.ToString("t"); }
        return date.ToString("MMM d");
    }

    // ——— Caption buttons ———

    private TextBlock? maximizeGlyph;

    private Grid BuildCaptionButtons()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        panel.Children.Add(CaptionButton(Glyph.Minimize, () => WindowState = WindowState.Minimized, isClose: false));
        var maximize = CaptionButton(Glyph.Maximize, () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, isClose: false);
        maximizeGlyph = ((maximize.Content as Border)?.Child as TextBlock);
        panel.Children.Add(maximize);
        panel.Children.Add(CaptionButton(Glyph.Close, Close, isClose: true));
        return new Grid { Children = { panel } };
    }

    private void UpdateMaximizeGlyph()
    {
        if (maximizeGlyph is not null) { maximizeGlyph.Text = WindowState == WindowState.Maximized ? Glyph.Restore : Glyph.Maximize; }
        // Keep content inside the screen when maximized with custom chrome.
        BorderThickness = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private static Button CaptionButton(string glyph, Action onClick, bool isClose)
    {
        var icon = Ui.Icon(glyph, 10, "TextSecondary");
        var box = new Border { Width = 46, Height = 32, Background = Brushes.Transparent, Child = icon };
        box.MouseEnter += (_, _) =>
        {
            if (isClose) { box.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23)); icon.Foreground = Brushes.White; }
            else { box.SetResourceReference(Border.BackgroundProperty, "SubtleFill"); }
        };
        box.MouseLeave += (_, _) =>
        {
            box.Background = Brushes.Transparent;
            icon.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        };
        var button = Ui.Clickable(box, onClick);
        button.Cursor = Cursors.Arrow;
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        return button;
    }

    // ——— Window position ———

    private void RestoreSavedBounds()
    {
        var saved = Settings.Shared.GetString("bbWindowBounds", "");
        var parts = saved.Split(',').Select(part => double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : double.NaN).ToArray();
        if (parts.Length != 4 || parts.Any(double.IsNaN)) { return; }
        var virtualScreen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var bounds = new Rect(parts[0], parts[1], Math.Max(MinWidth, parts[2]), Math.Max(MinHeight, parts[3]));
        if (!virtualScreen.IntersectsWith(bounds)) { return; }
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
    }

    private void SaveBounds()
    {
        if (WindowState != WindowState.Normal) { return; }
        Settings.Shared.Set("bbWindowBounds", string.Join(",", new[] { Left, Top, Width, Height }.Select(value => value.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }
}

/// <summary>The home screen (Mac: BuddyHomeHeroView).</summary>
public sealed class HomeHeroView : Grid
{
    private readonly CompanionManager companion;
    private readonly MascotView mascot = new(140);
    private readonly TextBlock micPillTitle;
    private readonly TextBlock micPillIcon;
    private readonly TextBlock subtitle;
    private readonly StackPanel agentPicker = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel statusLines = new() { HorizontalAlignment = HorizontalAlignment.Center };

    public HomeHeroView(CompanionManager companion)
    {
        this.companion = companion;
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

        // Mascot overlapping the mic pill.
        // Larger and raised so the "B" on his shirt shows above the mic button.
        var mascotHolder = new Grid { Width = 210, Height = 220, Children = { mascot }, Margin = new Thickness(0, 0, 0, -22) };
        micPillIcon = Ui.Icon(Glyph.Mic, 13, "ButtonLabel");
        micPillTitle = Ui.Text("Hi, how can I help ^_^?", 14, FontWeights.SemiBold, "ButtonLabel");
        micPillTitle.VerticalAlignment = VerticalAlignment.Center;
        var pill = Ui.Box(Ui.Row(8, micPillIcon, micPillTitle), "PillGradient", 22, "SubtleStroke", 1.5);
        pill.Height = 44;
        pill.Padding = new Thickness(22, 0, 22, 0);
        pill.RenderTransformOrigin = new Point(0.5, 0.5);
        var pillScale = new ScaleTransform(1, 1);
        pill.RenderTransform = pillScale;
        Ui.ApplyButtonGlow(pill, 10);
        pill.MouseEnter += (_, _) => { pillScale.ScaleX = pillScale.ScaleY = 1.03; };
        pill.MouseLeave += (_, _) => { pillScale.ScaleX = pillScale.ScaleY = 1; };
        var pillButton = Ui.Clickable(pill, () =>
        {
            if (companion.VoiceState is BuddyVoiceState.Responding or BuddyVoiceState.Processing) { companion.StopCurrentResponse(); }
            else { companion.ToggleClickToTalk(); }
        });
        pillButton.HorizontalAlignment = HorizontalAlignment.Center;
        center.Children.Add(mascotHolder);
        center.Children.Add(pillButton);

        var greeting = Ui.Text($"{TimeOfDayGreeting.Current}, {UserIdentity.FirstName}.", 24, FontWeights.Bold, "TextPrimary");
        greeting.HorizontalAlignment = HorizontalAlignment.Center;
        greeting.Margin = new Thickness(0, 26, 0, 0);
        center.Children.Add(greeting);

        subtitle = Ui.Text("", 14, FontWeights.Normal, "TextSecondary", wrap: true);
        subtitle.TextAlignment = TextAlignment.Center;
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        subtitle.MaxWidth = 640;
        subtitle.Margin = new Thickness(0, 8, 0, 0);
        center.Children.Add(subtitle);

        agentPicker.Margin = new Thickness(0, 18, 0, 0);
        center.Children.Add(agentPicker);

        var chips = Ui.Row(10, ModeChip("Ctrl+Win", "Talk", Glyph.Chat), ModeChip("R-Ctrl", "Dictate", Glyph.Mic), ModeChip("Alt+Win", "Write", Glyph.Edit));
        chips.HorizontalAlignment = HorizontalAlignment.Center;
        chips.Margin = new Thickness(0, 22, 0, 0);
        center.Children.Add(chips);

        statusLines.Margin = new Thickness(0, 16, 0, 0);
        center.Children.Add(statusLines);
        Children.Add(center);

        var composer = new ComposerView(companion) { MaxWidth = 620, Margin = new Thickness(28, 0, 28, 24) };
        SetRow(composer, 1);
        Children.Add(composer);

        companion.Changed += Refresh;
        companion.AudioLevelChanged += OnAudioLevel;
        ConversationStore.Shared.Changed += Refresh;
        WhisperEngine.Shared.StateChanged += RefreshFromAnyThread;
        LocalVoiceEngine.Shared.StateChanged += RefreshFromAnyThread;
        KeyStore.Shared.Changed += RefreshFromAnyThread;
        Unloaded += (_, _) =>
        {
            companion.Changed -= Refresh;
            companion.AudioLevelChanged -= OnAudioLevel;
            ConversationStore.Shared.Changed -= Refresh;
            WhisperEngine.Shared.StateChanged -= RefreshFromAnyThread;
            LocalVoiceEngine.Shared.StateChanged -= RefreshFromAnyThread;
            KeyStore.Shared.Changed -= RefreshFromAnyThread;
        };
        Refresh();
    }

    private void OnAudioLevel(double level) => mascot.AudioLevel = level;

    private void RefreshFromAnyThread() => Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        mascot.Mood = companion.VoiceState switch
        {
            BuddyVoiceState.Listening => MascotMood.Listening,
            BuddyVoiceState.Processing => MascotMood.Thinking,
            BuddyVoiceState.Responding => MascotMood.Talking,
            _ => MascotMood.Idle,
        };
        var pillTitle = companion.IsClickToTalkActive || companion.VoiceState == BuddyVoiceState.Listening
            ? "Listening… click to send"
            : companion.VoiceState switch
            {
                BuddyVoiceState.Processing => "Thinking…",
                BuddyVoiceState.Responding => "Talking — click to stop",
                _ => "Hi, how can I help ^_^?",
            };
        Ui.SetMixedText(micPillTitle, pillTitle);
        micPillIcon.Text = companion.VoiceState == BuddyVoiceState.Listening ? Glyph.Waveform : Glyph.Mic;

        var selectedAgent = ConversationStore.Shared.AgentForNewConversation;
        var details = BBAgentInfo.Details(selectedAgent);
        Ui.SetMixedText(subtitle, selectedAgent == BBAgent.BB
            ? "Hold Ctrl + Win and tell me what to take off your plate."
            : $"{details.DisplayName} is ready — {details.Tagline.ToLowerInvariant()}. Type below or hold Ctrl + Win.");

        agentPicker.Children.Clear();
        foreach (var agent in BBAgentInfo.All)
        {
            var card = AgentPickerCard(agent, agent == selectedAgent);
            if (agentPicker.Children.Count > 0) { card.Margin = new Thickness(10, 0, 0, 0); }
            agentPicker.Children.Add(card);
        }

        statusLines.Children.Clear();
        // Minimal home screen: only show a line when the user needs to act (a download, unlocking).
        if (WhisperEngine.Shared.State != EngineState.Ready) { AddStatusLine(SpeechEngineStatus.Create()); }
        AddStatusLine(VoicePackStatus.Create());
        if (!KeyStore.Shared.IsUnlocked && KeyStore.Shared.HasValue(ApiKeyKind.Zai))
        {
            AddStatusLine(StatusAction(Glyph.Fingerprint, "Brains is locked — click to unlock with Windows Hello", async () =>
            {
                var window = Application.Current.MainWindow;
                await KeyStore.Shared.UnlockIfNeededAsync(window is null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(window).Handle);
            }));
        }
    }

    private void AddStatusLine(FrameworkElement? line)
    {
        if (line is null) { return; }
        line.HorizontalAlignment = HorizontalAlignment.Center;
        if (statusLines.Children.Count > 0) { line.Margin = new Thickness(0, 8, 0, 0); }
        statusLines.Children.Add(line);
    }

    public static FrameworkElement StatusAction(string glyph, string text, Action onClick)
    {
        var label = Ui.Text(text, 12, FontWeights.SemiBold, "AccentText");
        return Ui.Clickable(Ui.Row(6, Ui.Icon(glyph, 12, "AccentText"), label), onClick);
    }

    private static FrameworkElement ModeChip(string keys, string title, string glyph)
    {
        var keyCap = Ui.Box(Ui.Text(keys, 11, FontWeights.Bold, "TextTertiary"), "SubtleFill", 5);
        keyCap.Height = 20;
        keyCap.Padding = new Thickness(6, 0, 6, 0);
        ((TextBlock)keyCap.Child).VerticalAlignment = VerticalAlignment.Center;
        var titleText = Ui.Text(title, 12, FontWeights.SemiBold, "TextPrimary");
        titleText.VerticalAlignment = VerticalAlignment.Center;
        var chip = Ui.Box(Ui.Row(7, Ui.Icon(glyph, 11, "AccentText"), titleText, keyCap), "CardBackground", 16, "Hairline");
        chip.Height = 32;
        chip.Padding = new Thickness(12, 0, 12, 0);
        return chip;
    }

    private static FrameworkElement AgentPickerCard(BBAgent agent, bool isSelected)
    {
        var details = BBAgentInfo.Details(agent);
        var color = Theme.Hex(details.AccentHex);
        var name = Ui.Text(details.DisplayName, 12, FontWeights.SemiBold, "TextPrimary");
        name.VerticalAlignment = VerticalAlignment.Center;
        var card = new Border
        {
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(6, 0, 12, 0),
            Child = Ui.Row(8, AgentAvatar.Create(agent, 26), name),
        };
        if (isSelected)
        {
            card.Background = new SolidColorBrush(Color.FromArgb(46, color.R, color.G, color.B));
            card.BorderBrush = new SolidColorBrush(color);
            card.BorderThickness = new Thickness(1.5);
        }
        else
        {
            card.SetResourceReference(Border.BackgroundProperty, "SubtleFill");
            Ui.HoverFill(card, "SubtleFill", "SubtleFillStrong");
        }
        return Ui.Clickable(card, () => ConversationStore.Shared.AgentForNewConversation = agent, details.Tagline);
    }
}

/// <summary>Speech-engine status line (Mac: PersianEngineStatusView).</summary>
public static class SpeechEngineStatus
{
    public static FrameworkElement? Create()
    {
        var engine = WhisperEngine.Shared;
        switch (engine.State)
        {
            case EngineState.Ready:
                var ready = Ui.Row(6, Ui.Icon(Glyph.CheckCircle, 12, "SuccessSoft"), Ui.Text("English + فارسی listening ready (on-device)", 12, FontWeights.Medium, "SuccessSoft"));
                return ready;
            case EngineState.ModelMissing:
                return HomeHeroView.StatusAction(Glyph.Download, $"Enable Persian listening · {WhisperEngine.ApproximateModelSizeDescription} one-time download", () => _ = engine.DownloadModelAsync());
            case EngineState.Downloading:
                return Ui.Row(8, new ProgressBar { Width = 160, Height = 4, Value = engine.DownloadProgress, Maximum = 1, VerticalAlignment = VerticalAlignment.Center },
                    Ui.Text($"Downloading speech engine… {(int)(engine.DownloadProgress * 100)}%", 12, FontWeights.Normal, "TextSecondary"));
            case EngineState.Starting:
                return Ui.Text("Loading speech engine…", 12, FontWeights.Normal, "TextSecondary");
            default:
                return Ui.Text(engine.UnavailableReason ?? "Speech engine unavailable", 12, FontWeights.Normal, "WarningText");
        }
    }
}

/// <summary>Voice-pack status line (Mac: VoicePackStatusView, compact on the hero).</summary>
public static class VoicePackStatus
{
    public static FrameworkElement? Create(bool isCompact = true)
    {
        var voices = LocalVoiceEngine.Shared;
        switch (voices.State)
        {
            case VoicePackState.Ready:
                return isCompact ? null : Ui.Row(6, Ui.Icon(Glyph.Waveform, 12, "SuccessSoft"), Ui.Text("Natural voices ready (on-device)", 12, FontWeights.Medium, "SuccessSoft"));
            case VoicePackState.NotInstalled:
                return HomeHeroView.StatusAction(Glyph.Waveform, $"Give Brains a natural voice · {LocalVoiceEngine.ApproximatePackSizeDescription} one-time download", () => _ = voices.DownloadAndInstallAsync());
            case VoicePackState.Downloading:
                return Ui.Row(8, new ProgressBar { Width = 160, Height = 4, Value = voices.DownloadProgress, Maximum = 1, VerticalAlignment = VerticalAlignment.Center },
                    Ui.Text($"Downloading {voices.DownloadStepDescription}… {(int)(voices.DownloadProgress * 100)}%", 12, FontWeights.Normal, "TextSecondary"));
            default:
                return Ui.Row(8, Ui.Text(voices.UnavailableReason ?? "Voices unavailable", 12, FontWeights.Normal, "WarningText"),
                    Ui.PillButton("Retry", () => _ = voices.DownloadAndInstallAsync()));
        }
    }
}

/// <summary>An open chat (Mac: BuddyConversationView).</summary>
public sealed class ConversationView : Grid
{
    private readonly CompanionManager companion;
    private readonly BuddyConversation conversation;
    private readonly StackPanel messagesPanel = new() { Margin = new Thickness(24) };
    private readonly ScrollViewer scroller;
    private readonly Dictionary<Guid, ChatMessageView> messageViews = new();
    private readonly TextBlock titleText;
    private readonly Button stopButton;

    public ConversationView(CompanionManager companion, BuddyConversation conversation)
    {
        this.companion = companion;
        this.conversation = conversation;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var details = BBAgentInfo.Details(conversation.Agent);
        titleText = Ui.Text(conversation.Title, 11, FontWeights.Normal, "TextTertiary");
        var names = Ui.Column(1, Ui.Text(details.DisplayName, 14, FontWeights.SemiBold, "TextPrimary"), titleText);
        names.VerticalAlignment = VerticalAlignment.Center;
        names.Margin = new Thickness(10, 0, 0, 0);
        var stopLabel = Ui.Text("Stop", 12, FontWeights.SemiBold, "TextPrimary");
        stopLabel.VerticalAlignment = VerticalAlignment.Center;
        var stopPill = Ui.Box(Ui.Row(6, Ui.Icon(Glyph.Stop, 11, "TextPrimary"), stopLabel), "SubtleFill", 13);
        stopPill.Height = 26;
        stopPill.Padding = new Thickness(10, 0, 10, 0);
        stopButton = Ui.Clickable(stopPill, companion.StopCurrentResponse);
        stopButton.VerticalAlignment = VerticalAlignment.Center;

        var header = new Grid { Margin = new Thickness(24, 36, 150, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(AgentAvatar.Create(conversation.Agent, 30));
        SetColumn(names, 1);
        header.Children.Add(names);
        SetColumn(stopButton, 2);
        header.Children.Add(stopButton);
        Children.Add(header);

        var hairline = Ui.Box(null, "Hairline");
        hairline.Height = 1;
        SetRow(hairline, 1);
        Children.Add(hairline);

        messagesPanel.Children.Add(GreetingView(conversation.Agent));
        scroller = new ScrollViewer { Content = messagesPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SetRow(scroller, 2);
        Children.Add(scroller);

        var composer = new ComposerView(companion) { Margin = new Thickness(24, 0, 24, 20) };
        SetRow(composer, 3);
        Children.Add(composer);

        companion.Changed += RefreshStreaming;
        Unloaded += (_, _) => companion.Changed -= RefreshStreaming;
        Refresh();
        Loaded += (_, _) => scroller.ScrollToEnd();
    }

    private static FrameworkElement GreetingView(BBAgent agent)
    {
        var bubbles = new StackPanel { Margin = new Thickness(10, 0, 80, 0) };
        foreach (var line in BBAgentInfo.Details(agent).GreetingLines)
        {
            var text = Ui.Text(line, 13, FontWeights.Normal, "TextSecondary", wrap: true);
            var bubble = Ui.Box(text, "CardBackground", 14);
            bubble.Padding = new Thickness(12, 8, 12, 8);
            bubble.HorizontalAlignment = HorizontalAlignment.Left;
            if (bubbles.Children.Count > 0) { bubble.Margin = new Thickness(0, 6, 0, 0); }
            bubbles.Children.Add(bubble);
        }
        var avatar = AgentAvatar.Create(agent, 28);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        var row = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(avatar);
        SetColumn(bubbles, 1);
        row.Children.Add(bubbles);
        return row;
    }

    private void RefreshStreaming()
    {
        stopButton.Visibility = companion.VoiceState is BuddyVoiceState.Processing or BuddyVoiceState.Responding ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    public void Refresh()
    {
        stopButton.Visibility = companion.VoiceState is BuddyVoiceState.Processing or BuddyVoiceState.Responding ? Visibility.Visible : Visibility.Collapsed;
        Ui.SetMixedText(titleText, conversation.Title);
        var wasAtBottom = scroller.VerticalOffset >= scroller.ScrollableHeight - 40;
        var lastMessage = conversation.Messages.LastOrDefault();
        foreach (var message in conversation.Messages)
        {
            var isStreaming = message == lastMessage && message.Role == ChatRole.Assistant && companion.VoiceState == BuddyVoiceState.Processing;
            if (!messageViews.TryGetValue(message.Id, out var view))
            {
                view = new ChatMessageView(message, conversation.Agent) { Margin = new Thickness(0, 0, 0, 14) };
                messageViews[message.Id] = view;
                messagesPanel.Children.Add(view);
            }
            view.Update(message.Text, isStreaming);
        }
        if (wasAtBottom) { scroller.ScrollToEnd(); }
    }
}
