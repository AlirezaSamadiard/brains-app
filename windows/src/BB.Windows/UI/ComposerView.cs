using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BB.Agents;
using BB.Chat;
using BB.Windows.Talk;

namespace BB.Windows.UI;

/// <summary>
/// The message box (Mac: ComposerView + BBComposerTextEditor): radius 18,
/// card fill, grows from 22 to 120 high. Persian text reads right-to-left in
/// Vazirmatn. Enter sends; Shift+Enter adds a new line.
/// </summary>
public sealed class ComposerView : StackPanel
{
    private readonly CompanionManager companion;
    private readonly TextBox textBox;
    private readonly TextBlock placeholder;
    private readonly Border sendCircle;
    private readonly Border focusChip;

    public ComposerView(CompanionManager companion)
    {
        this.companion = companion;

        // "Looking at your selected area" chip above the box.
        var chipText = Ui.Text("Looking at your selected area", 11, FontWeights.SemiBold, "AccentText");
        var chipClose = Ui.Clickable(Ui.Icon(Glyph.Cancel, 9, "AccentText"), companion.ClearFocusRegion, "Look at the whole screen again");
        chipClose.Margin = new Thickness(6, 0, 0, 0);
        focusChip = Ui.Box(Ui.Row(6, Ui.Icon(Glyph.Viewfinder, 11, "AccentText"), chipText, chipClose), "PillTopTint", 12);
        focusChip.Height = 24;
        focusChip.Padding = new Thickness(10, 0, 10, 0);
        focusChip.HorizontalAlignment = HorizontalAlignment.Left;
        focusChip.Margin = new Thickness(0, 0, 0, 8);
        Children.Add(focusChip);

        textBox = new TextBox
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
        textBox.PreviewKeyDown += OnPreviewKeyDown;
        textBox.TextChanged += (_, _) => OnTextChanged();

        placeholder = Ui.Text("", 14, FontWeights.Normal, "TextTertiary");
        placeholder.IsHitTestVisible = false;
        placeholder.Margin = new Thickness(2, 0, 0, 0);
        placeholder.VerticalAlignment = VerticalAlignment.Center;

        var arrow = Ui.Icon(Glyph.ArrowUp, 13, "ButtonLabel");
        arrow.FontWeight = FontWeights.Bold;
        sendCircle = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Child = arrow };
        var sendButton = Ui.Clickable(sendCircle, Send);
        sendButton.VerticalAlignment = VerticalAlignment.Bottom;
        sendButton.Margin = new Thickness(10, 0, 0, 0);

        var editor = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { placeholder, textBox } };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(editor);
        Grid.SetColumn(sendButton, 1);
        row.Children.Add(sendButton);

        var container = Ui.Box(row, "CardBackground", 18, "Hairline");
        container.Padding = new Thickness(16, 8, 8, 8);
        container.Cursor = Cursors.IBeam;
        container.MouseLeftButtonDown += (_, _) => textBox.Focus();
        Children.Add(container);

        companion.Changed += Refresh;
        ConversationStore.Shared.Changed += Refresh;
        Unloaded += (_, _) =>
        {
            companion.Changed -= Refresh;
            ConversationStore.Shared.Changed -= Refresh;
        };
        Refresh();
        OnTextChanged();
    }

    private void Refresh()
    {
        Ui.SetMixedText(placeholder, $"Ask {BBAgentInfo.Details(ConversationStore.Shared.ActiveAgent).DisplayName} anything… · هر سوالی داری بپرس");
        focusChip.Visibility = companion.FocusRegion is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnTextChanged()
    {
        var text = textBox.Text;
        placeholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        // Each message reads in its own direction; Persian uses Vazirmatn.
        var firstStrongCharacter = text.FirstOrDefault(character => char.IsLetter(character));
        var isPersian = Ui.IsPersianCharacter(firstStrongCharacter);
        textBox.FlowDirection = isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        textBox.FontFamily = text.Any(Ui.IsPersianCharacter) ? Ui.PersianFont : Ui.LatinFont;
        var hasText = text.Trim().Length > 0;
        sendCircle.SetResourceReference(Border.BackgroundProperty, hasText ? "PillBottom" : "SubtleFillStrong");
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key != Key.Enter) { return; }
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            var caretIndex = textBox.CaretIndex;
            textBox.Text = textBox.Text.Insert(caretIndex, "\n");
            textBox.CaretIndex = caretIndex + 1;
        }
        else
        {
            Send();
        }
        eventArgs.Handled = true;
    }

    private void Send()
    {
        var text = textBox.Text;
        if (text.Trim().Length == 0) { return; }
        textBox.Text = "";
        companion.SendTypedMessage(text);
    }

    public void FocusInput() => textBox.Focus();
}

/// <summary>The signed-in Windows user's name (Mac: UserIdentity).</summary>
public static class UserIdentity
{
    [DllImport("secur32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserNameEx(int nameFormat, StringBuilder userName, ref uint userNameSize);

    public static string FullName { get; } = ReadFullName();

    private static string ReadFullName()
    {
        try
        {
            const int NameDisplay = 3;
            uint size = 256;
            var name = new StringBuilder((int)size);
            if (GetUserNameEx(NameDisplay, name, ref size) && name.Length > 0) { return name.ToString(); }
        }
        catch
        {
        }
        return Environment.UserName;
    }

    public static string FirstName => FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? FullName;

    public static string Initials
    {
        get
        {
            var parts = FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var initials = string.Concat(parts.Take(2).Select(part => char.ToUpperInvariant(part[0])));
            return initials.Length > 0 ? initials : "Brains";
        }
    }
}

public static class TimeOfDayGreeting
{
    public static string Current => DateTime.Now.Hour switch
    {
        >= 5 and < 12 => "Morning",
        >= 12 and < 17 => "Afternoon",
        >= 17 and < 22 => "Evening",
        _ => "Late night",
    };
}
