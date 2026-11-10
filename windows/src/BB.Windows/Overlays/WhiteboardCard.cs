using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BB.Sketching;
using BB.Speech;
using BB.Windows.Native;
using BB.Windows.Services;
using BB.Windows.UI;
using Drawing = System.Drawing;

namespace BB.Windows.Overlays;

/// <summary>
/// Real-time graphics card (Mac: WhiteboardCard): a small whiteboard that floats
/// next to what the user is looking at, where Brains sketches what it's
/// explaining — stroke by stroke, with a yellow pen — while it talks.
/// It only redraws while a stroke is being drawn.
/// </summary>
public sealed class WhiteboardCard : OverlayWindow
{
    protected override bool IsClickThrough => false;
    public const double CardWidth = 480;

    private readonly TextBlock windowTitle = new() { FontSize = 11, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock title = new() { FontSize = 26, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock subtitle = new() { FontSize = 16 };
    private readonly WhiteboardSurface surface = new();
    private readonly Canvas modelLayer = new() { ClipToBounds = false };
    private WhiteboardModelView? modelView;
    private readonly DispatcherTimer drawTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private Drawing.Rectangle monitor;
    private double topInPoints;
    private double leftInPoints;
    private double scale = 1;

    public bool IsShowing => IsVisible;

    public WhiteboardCard()
    {
        Width = CardWidth;
        Height = 260;
        windowTitle.Foreground = new SolidColorBrush(WhiteboardInk.Gray);
        windowTitle.FontFamily = WhiteboardInk.HandFont;
        title.Foreground = new SolidColorBrush(WhiteboardInk.Ink);
        subtitle.Foreground = new SolidColorBrush(WhiteboardInk.Gray);

        var closeDot = new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(5.5), Background = new SolidColorBrush(Theme.Hex("#FF5F57")), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Close" };
        closeDot.MouseLeftButtonUp += (_, eventArgs) => { eventArgs.Handled = true; Close2(); };
        var titleBar = new Grid { Height = 26, Background = new SolidColorBrush(WhiteboardInk.TitleBar), Children = { windowTitle, closeDot } };
        titleBar.MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch (InvalidOperationException) { } };

        var header = new StackPanel { Margin = new Thickness(22, 16, 22, 0), Children = { title, subtitle } };
        DockPanel.SetDock(titleBar, Dock.Top);
        DockPanel.SetDock(header, Dock.Top);
        var drawingArea = new Grid { Margin = new Thickness(14, 10, 14, 14), Children = { surface, modelLayer } };
        var dock = new DockPanel { LastChildFill = true, Children = { titleBar, header, drawingArea } };
        surface.LayoutChanged += PlaceModelView;
        surface.SizeChanged += (_, _) => PlaceModelView();
        dock.MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch (InvalidOperationException) { } };

        var paper = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = WhiteboardInk.PaperBrush(),
            BorderBrush = new SolidColorBrush(Color.FromArgb(20, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = dock,
        };
        base.Content = paper;

        drawTimer.Tick += (_, _) =>
        {
            if (!surface.Advance(drawTimer.Interval.TotalSeconds)) { drawTimer.Stop(); }
        };
    }

    /// <summary>Opens a fresh card on the side of the screen away from the cursor.</summary>
    public void Open()
    {
        Reset();
        Win32.GetCursorPos(out var cursor);
        monitor = ScreenCapture.MonitorBounds().FirstOrDefault(bounds => bounds.Contains(cursor.X, cursor.Y));
        if (monitor.IsEmpty) { monitor = ScreenCapture.MonitorBounds().First(); }
        scale = Win32.ScaleAt(monitor.Left + monitor.Width / 2, monitor.Top + monitor.Height / 2);
        var monitorWidth = monitor.Width / scale;
        var monitorHeight = monitor.Height / scale;
        var isCursorOnRight = (cursor.X - monitor.Left) / scale > monitorWidth / 2;
        leftInPoints = isCursorOnRight ? 40 : monitorWidth - CardWidth - 40;
        topInPoints = Math.Max(40, monitorHeight / 2 - 260);
        Height = 260;
        Place();
        ShowWithoutActivating();
    }

    public void Reset()
    {
        drawTimer.Stop();
        surface.Reset();
        RemoveModelView();
        windowTitle.Text = "brains is sketching…";
        title.Text = "";
        subtitle.Text = "";
    }

    /// <summary>Shows what the stream has so far; new rows start drawing right away.</summary>
    public void Apply(WhiteboardStreamParser parser)
    {
        if (parser.WindowTitle.Length > 0) { SetText(windowTitle, parser.WindowTitle, 13); }
        SetText(title, parser.Title, 26);
        SetText(subtitle, parser.Subtitle, 16);
        subtitle.Visibility = parser.Subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        surface.IsPersian = SpokenLanguageDetector.ContainsPersian(parser.Title + parser.WindowTitle);
        if (surface.SetRows(parser.Rows) && !drawTimer.IsEnabled) { drawTimer.Start(); }
        FitToContent(parser.Subtitle.Length > 0);
    }

    /// <summary>A photo or a model has arrived for a row (or won't).</summary>
    public void RefreshRows()
    {
        surface.RefreshFinishedRows();
        PlaceModelView();
    }

    /// <summary>Shows one model straight away, for something the user pointed at.</summary>
    public void ShowModel(WhiteboardRow row, string window, string title)
    {
        SetText(windowTitle, window, 13);
        SetText(this.title, title, 26);
        surface.ShowOnly(row);
        subtitle.Visibility = Visibility.Collapsed;
        FitToContent(false);
        PlaceModelView();
    }

    public void SetTitle(string text) => SetText(title, text, 26);

    public void SetWindowTitle(string text) => SetText(windowTitle, text, 13);

    /// <summary>Puts the 3D view exactly over its row, once the pen reaches it.</summary>
    private void PlaceModelView()
    {
        if (surface.ModelRowPlacement() is not { } placement)
        {
            RemoveModelView();
            return;
        }
        if (modelView is null || modelView.ModelName != placement.Row.ModelSpec!.Name)
        {
            RemoveModelView();
            modelView = new WhiteboardModelView(placement.Row.ModelSpec!, placement.Row.DiagramLabels, surface.IsPersian);
            modelLayer.Children.Add(modelView);
        }
        modelView.Width = placement.Rect.Width;
        modelView.Height = placement.Rect.Height;
        Canvas.SetLeft(modelView, placement.Rect.Left);
        Canvas.SetTop(modelView, placement.Rect.Top);
    }

    /// <summary>Throws the 3D scene away, so a closed card holds no memory for it.</summary>
    private void RemoveModelView()
    {
        modelLayer.Children.Clear();
        modelView = null;
    }

    private static void SetText(TextBlock textBlock, string text, double size)
    {
        if (textBlock.Text == text) { return; }
        textBlock.Text = text;
        var isPersian = SpokenLanguageDetector.ContainsPersian(text);
        textBlock.FontFamily = isPersian ? Ui.PersianFont : WhiteboardInk.HandFont;
        textBlock.FontSize = isPersian ? size * 0.82 : size;
        textBlock.FlowDirection = isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    private void FitToContent(bool hasSubtitle)
    {
        var headerHeight = 26 + 16 + 34 + (hasSubtitle ? 22 : 0) + 10;
        var needed = headerHeight + surface.ContentHeight + 14;
        var height = Math.Clamp(needed, 260, monitor.Height / scale - 40);
        if (Math.Abs(height - Height) < 2) { return; }
        Height = height;
        // Keep the whole card on the screen as it grows.
        if (topInPoints + height > monitor.Height / scale - 10) { topInPoints = Math.Max(10, monitor.Height / scale - height - 10); }
        Place();
    }

    private void Place() => PlacePhysical(new Drawing.Rectangle(
        monitor.Left + (int)(leftInPoints * scale), monitor.Top + (int)(topInPoints * scale),
        (int)(CardWidth * scale), (int)(Height * scale)));

    public void Close2()
    {
        drawTimer.Stop();
        surface.Reset();
        RemoveModelView();
        if (IsVisible) { Hide(); }
    }
}

internal static class WhiteboardInk
{
    public static readonly Color Paper = Theme.Hex("#FBF8EF");
    public static readonly Color TitleBar = Theme.Hex("#EFEBDD");
    public static readonly Color Grid = Theme.Hex("#ECE7DA");
    public static readonly Color Ink = Theme.Hex("#2B2B2B");
    public static readonly Color Gray = Theme.Hex("#8A8578");
    public static readonly Color Pen = Theme.Hex("#E8B923");
    public static readonly Color Highlight = Theme.Hex("#FCEFC0");
    public static readonly FontFamily HandFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Patrick Hand");

    public static Color Stroke(string name) => name switch
    {
        "blue" => Theme.Hex("#3D73C8"),
        "red" => Theme.Hex("#E06A55"),
        "green" => Theme.Hex("#4E9A4E"),
        "yellow" => Theme.Hex("#D9A300"),
        "purple" => Theme.Hex("#8A6CD8"),
        "orange" => Theme.Hex("#E58A2F"),
        "gray" or "grey" => Theme.Hex("#8E8A80"),
        _ => Ink,
    };

    public static Color? Fill(string name) => name switch
    {
        "blue" => Theme.Hex("#CFE0F5"),
        "red" => Theme.Hex("#F7D3CC"),
        "green" => Theme.Hex("#D5EDD0"),
        "yellow" => Theme.Hex("#FCEFC0"),
        "purple" => Theme.Hex("#E3DAF5"),
        "orange" => Theme.Hex("#FBE0C8"),
        "gray" or "grey" => Theme.Hex("#E2E0DA"),
        _ => null,
    };

    /// <summary>Cream paper with a faint 18 pt grid.</summary>
    public static Brush PaperBrush()
    {
        var gridPen = new Pen(new SolidColorBrush(Grid), 0.6);
        var tile = new DrawingGroup();
        using (var context = tile.Open())
        {
            context.DrawRectangle(new SolidColorBrush(Paper), null, new Rect(0, 0, 18, 18));
            context.DrawLine(gridPen, new Point(0, 0), new Point(18, 0));
            context.DrawLine(gridPen, new Point(0, 0), new Point(0, 18));
        }
        var brush = new DrawingBrush(tile) { TileMode = TileMode.Tile, Viewport = new Rect(0, 8, 18, 18), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Draws the rows (Mac: WhiteboardFinishedRows + WhiteboardLiveRow + WhiteboardRenderer).
/// Finished rows are cached as a still picture; only the row being drawn redraws.
/// </summary>
internal sealed class WhiteboardSurface : FrameworkElement
{
    private const double RowSpacing = 14;
    private static readonly string[] defaultColors = { "blue", "purple", "green", "orange", "red", "yellow" };
    private List<WhiteboardRow> rows = new();
    private int drawnCount;
    private double currentProgress;
    private DrawingGroup? finishedRows;
    private double finishedWidth;

    /// <summary>Persian cards get the diagrams' Persian part names.</summary>
    public bool IsPersian { get; set; }

    /// <summary>The pen moved on to another row, or rows changed.</summary>
    public event Action? LayoutChanged;

    /// <summary>The model row and where it sits, once the pen has reached it.</summary>
    public (WhiteboardRow Row, Rect Rect)? ModelRowPlacement()
    {
        var index = rows.FindIndex(row => row.ModelSpec is not null && row.Kind == WhiteboardRowKind.Model);
        if (index < 0 || index > drawnCount) { return null; }
        var needed = ContentHeight;
        var scale = needed > ActualHeight && ActualHeight > 0 ? Math.Max(0.5, ActualHeight / needed) : 1;
        double y = 6;
        for (var previous = 0; previous < index; previous++) { y += rows[previous].RowHeight + RowSpacing; }
        return (rows[index], new Rect(0, y * scale, ActualWidth, rows[index].RowHeight * scale));
    }

    /// <summary>Something arrived for a row that may already be finished.</summary>
    public void RefreshFinishedRows()
    {
        finishedRows = null;
        InvalidateVisual();
    }

    public void ShowOnly(WhiteboardRow row)
    {
        rows = new() { row };
        drawnCount = 1;
        currentProgress = 0;
        finishedRows = null;
        LayoutChanged?.Invoke();
        InvalidateVisual();
    }

    public double ContentHeight => rows.Sum(row => row.RowHeight + RowSpacing) + 6;

    public void Reset()
    {
        rows = new();
        drawnCount = 0;
        currentProgress = 0;
        finishedRows = null;
        InvalidateVisual();
    }

    /// <summary>Returns true when there's something new to draw.</summary>
    public bool SetRows(IReadOnlyList<WhiteboardRow> newRows)
    {
        if (newRows.Count <= rows.Count) { return false; }
        rows = newRows.ToList();
        LayoutChanged?.Invoke();
        return drawnCount < rows.Count;
    }

    /// <summary>Moves the pen forward; returns false when everything is drawn.</summary>
    public bool Advance(double seconds)
    {
        if (drawnCount >= rows.Count) { return false; }
        var duration = rows[drawnCount].Kind switch
        {
            WhiteboardRowKind.Note or WhiteboardRowKind.Heading or WhiteboardRowKind.Big => 0.4,
            WhiteboardRowKind.Diagram => 2.4,
            WhiteboardRowKind.Picture => 1.6,
            WhiteboardRowKind.Plot => 1.6,
            WhiteboardRowKind.Formula => 0.6,
            WhiteboardRowKind.Table => 1.0,
            WhiteboardRowKind.Model => 0.3,
            WhiteboardRowKind.Sketch or WhiteboardRowKind.Parts or WhiteboardRowKind.Split or WhiteboardRowKind.Cycle => 1.3,
            WhiteboardRowKind.Steps or WhiteboardRowKind.Layers or WhiteboardRowKind.Bars => 1.0,
            _ => 0.7,
        };
        currentProgress += seconds / duration;
        if (currentProgress >= 1)
        {
            drawnCount++;
            currentProgress = 0;
            finishedRows = null;
            LayoutChanged?.Invoke();
        }
        InvalidateVisual();
        return drawnCount < rows.Count;
    }

    protected override void OnRender(DrawingContext context)
    {
        var needed = ContentHeight;
        var scale = needed > ActualHeight && ActualHeight > 0 ? Math.Max(0.5, ActualHeight / needed) : 1;
        var width = ActualWidth / scale;
        context.PushTransform(new ScaleTransform(scale, scale));
        var rects = new List<Rect>();
        double y = 6;
        foreach (var row in rows)
        {
            rects.Add(new Rect(0, y, width, row.RowHeight));
            y += row.RowHeight + RowSpacing;
        }
        if (finishedRows is null || Math.Abs(finishedWidth - width) > 0.5)
        {
            finishedRows = new DrawingGroup();
            finishedWidth = width;
            using (var groupContext = finishedRows.Open())
            {
                for (var index = 0; index < drawnCount && index < rows.Count; index++)
                {
                    var random = new SeededRandom((ulong)(index + 1) * 2654435761UL);
                    DrawRow(groupContext, rows[index], rects[index], 1, ref random);
                }
            }
            finishedRows.Freeze();
        }
        context.DrawDrawing(finishedRows);
        if (drawnCount < rows.Count && currentProgress > 0)
        {
            var random = new SeededRandom((ulong)(drawnCount + 1) * 2654435761UL);
            if (DrawRow(context, rows[drawnCount], rects[drawnCount], currentProgress, ref random) is { } penPoint) { DrawPen(context, penPoint); }
        }
        context.Pop();
    }

    // ——— Rows ———

    private static double Share(double progress, int index, int count) => Math.Clamp((progress - index / (double)count) * count, 0, 1);

    private Point? DrawRow(DrawingContext context, WhiteboardRow row, Rect rect, double progress, ref SeededRandom random)
    {
        string ColorAt(int itemIndex) => row.Colors.Count == 0 ? defaultColors[itemIndex % defaultColors.Length] : row.Colors[Math.Min(itemIndex, row.Colors.Count - 1)];
        var midY = rect.Top + rect.Height / 2;
        switch (row.Kind)
        {
            case WhiteboardRowKind.Pair:
            {
                var isRightToLeft = SpokenLanguageDetector.ContainsPersian(row.Left + row.Right);
                var leftWidth = Math.Min(rect.Width * 0.38, Math.Max(70, TextWidth(row.Left, 21) + 36));
                var rightWidth = Math.Min(rect.Width * 0.38, Math.Max(70, TextWidth(row.Right, 21) + 36));
                var leftRect = isRightToLeft ? new Rect(rect.Right - leftWidth, rect.Top + 2, leftWidth, rect.Height - 4) : new Rect(rect.Left, rect.Top + 2, leftWidth, rect.Height - 4);
                var rightRect = isRightToLeft ? new Rect(rect.Left, rect.Top + 2, rightWidth, rect.Height - 4) : new Rect(rect.Right - rightWidth, rect.Top + 2, rightWidth, rect.Height - 4);
                var part = progress * 3;
                var pen = DrawBox(context, leftRect, row.Left, row.Colors.Count > 0 ? row.Colors[0] : "blue", Math.Min(1, part), ref random);
                if (part > 1)
                {
                    var start = isRightToLeft ? new Point(leftRect.Left - 12, midY) : new Point(leftRect.Right + 12, midY);
                    var end = isRightToLeft ? new Point(rightRect.Right + 12, midY) : new Point(rightRect.Left - 12, midY);
                    pen = DrawArrow(context, start, end, null, "ink", row.Label, Math.Min(1, part - 1), ref random);
                }
                if (part > 2) { pen = DrawBox(context, rightRect, row.Right, row.Colors.Count > 1 ? row.Colors[1] : "red", Math.Min(1, part - 2), ref random); }
                return pen;
            }
            case WhiteboardRowKind.Chain:
            case WhiteboardRowKind.Boxes:
            {
                var isRightToLeft = SpokenLanguageDetector.ContainsPersian(string.Join(" ", row.Items));
                var count = row.Items.Count;
                var gap = row.Kind == WhiteboardRowKind.Chain ? 34.0 : 10.0;
                var boxWidth = (rect.Width - gap * (count - 1)) / count;
                Point? pen = null;
                for (var itemIndex = 0; itemIndex < count; itemIndex++)
                {
                    var share = Share(progress, itemIndex, count);
                    if (share <= 0) { break; }
                    var slot = isRightToLeft ? count - 1 - itemIndex : itemIndex;
                    var boxRect = new Rect(rect.Left + slot * (boxWidth + gap), rect.Top + 2, boxWidth, rect.Height - 4);
                    if (itemIndex < row.ItemIcons.Count && row.ItemIcons[itemIndex] is { } icon)
                    {
                        pen = DrawBox(context, boxRect, "", ColorAt(itemIndex), Math.Min(1, share * 1.4), ref random);
                        DrawPicture(context, icon, new Rect(boxRect.Left + boxRect.Width / 2 - 19, boxRect.Top + 5, 38, 38), Math.Min(1, share * 1.4), background: false);
                        if (share > 0.4) { DrawLabel(context, row.Items[itemIndex], new Point(boxRect.Left + boxRect.Width / 2, boxRect.Bottom - 15), FittingSize(row.Items[itemIndex], boxRect.Width - 8, 18), WhiteboardInk.Ink, (share - 0.4) / 0.6); }
                    }
                    else
                    {
                        pen = DrawBox(context, boxRect, row.Items[itemIndex], ColorAt(itemIndex), Math.Min(1, share * 1.4), ref random);
                    }
                    if (row.Kind == WhiteboardRowKind.Chain && itemIndex < count - 1 && share > 0.7)
                    {
                        var start = isRightToLeft ? new Point(boxRect.Left - 5, midY) : new Point(boxRect.Right + 5, midY);
                        var end = isRightToLeft ? new Point(boxRect.Left - gap + 5, midY) : new Point(boxRect.Right + gap - 5, midY);
                        pen = DrawArrow(context, start, end, null, "ink", "", Math.Min(1, (share - 0.7) / 0.3), ref random);
                    }
                }
                return pen;
            }
            case WhiteboardRowKind.Flow:
            {
                var isRightToLeft = SpokenLanguageDetector.ContainsPersian(string.Join(" ", row.Items));
                var count = row.Items.Count;
                var slotWidth = rect.Width / count;
                Point? pen = null;
                for (var itemIndex = 0; itemIndex < count; itemIndex++)
                {
                    var share = Share(progress, itemIndex, count);
                    if (share <= 0) { break; }
                    var slot = isRightToLeft ? count - 1 - itemIndex : itemIndex;
                    var center = new Point(rect.Left + slotWidth * (slot + (isRightToLeft ? 0.6 : 0.4)), midY);
                    DrawLabel(context, row.Items[itemIndex], center, FittingSize(row.Items[itemIndex], slotWidth * 0.66, 21), WhiteboardInk.Ink, Math.Min(1, share * 2));
                    pen = new Point(center.X + 18, center.Y + 10);
                    if (itemIndex < count - 1 && share > 0.5)
                    {
                        var direction = isRightToLeft ? -1 : 1;
                        pen = DrawArrow(context, new Point(center.X + direction * slotWidth * 0.34, center.Y), new Point(center.X + direction * slotWidth * 0.66, center.Y), null, "ink", "", Math.Min(1, (share - 0.5) * 2), ref random);
                    }
                }
                return pen;
            }
            case WhiteboardRowKind.Note:
            case WhiteboardRowKind.Heading:
            case WhiteboardRowKind.Big:
            {
                var baseSize = row.Kind == WhiteboardRowKind.Big ? 28 : row.Kind == WhiteboardRowKind.Heading ? 22 : 18;
                var color = row.Kind == WhiteboardRowKind.Note ? WhiteboardInk.Gray : WhiteboardInk.Ink;
                var text = MakeText(row.Text, FittingSize(row.Text, rect.Width, baseSize), color);
                var isPersian = SpokenLanguageDetector.ContainsPersian(row.Text);
                var originX = row.Kind == WhiteboardRowKind.Big ? rect.Left + (rect.Width - text.Width) / 2 : (isPersian ? rect.Right - text.Width : rect.Left);
                var origin = new Point(originX, rect.Top + (rect.Height - text.Height) / 2);
                if (row.Kind == WhiteboardRowKind.Big)
                {
                    var swipe = new Rect(origin.X - 8, origin.Y + text.Height * 0.55, (text.Width + 16) * Math.Min(1, progress * 1.5), text.Height * 0.4);
                    context.DrawRoundedRectangle(new SolidColorBrush(WhiteboardInk.Highlight), null, swipe, 4, 4);
                }
                var revealWidth = text.Width * progress;
                var revealX = isPersian && row.Kind != WhiteboardRowKind.Big ? origin.X + text.Width - revealWidth : origin.X;
                context.PushClip(new RectangleGeometry(new Rect(revealX - 2, origin.Y - 4, revealWidth + 4, text.Height + 8)));
                DrawFormatted(context, text, origin, isPersian);
                context.Pop();
                return new Point(isPersian ? revealX : origin.X + revealWidth, origin.Y + text.Height * 0.8);
            }
            case WhiteboardRowKind.Split:
            {
                var columnWidth = (rect.Width - 20) / 2;
                var isRightToLeft = SpokenLanguageDetector.ContainsPersian(row.LeftTitle + row.RightTitle);
                Point? pen = null;
                var sides = new[] { (row.LeftTitle, row.LeftItems), (row.RightTitle, row.RightItems) };
                for (var side = 0; side < 2; side++)
                {
                    var sideProgress = (progress - side * 0.5) / 0.5;
                    if (sideProgress <= 0) { break; }
                    var column = isRightToLeft ? 1 - side : side;
                    var columnX = rect.Left + column * (columnWidth + 20);
                    var titleColor = WhiteboardInk.Stroke(ColorAt(side));
                    DrawLabel(context, sides[side].Item1, new Point(columnX + columnWidth / 2, rect.Top + 12), FittingSize(sides[side].Item1, columnWidth, 21), titleColor, Math.Min(1, sideProgress * 3));
                    DrawPartial(context, new List<Point> { new(columnX + 10, rect.Top + 26), new(columnX + columnWidth - 10, rect.Top + 27 + random.Next(-1, 1)) }, Math.Min(1, sideProgress * 2), titleColor, 1.6);
                    var items = sides[side].Item2;
                    for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
                    {
                        var share = sideProgress * (items.Count + 1) - (itemIndex + 1);
                        if (share <= 0) { break; }
                        var center = new Point(columnX + columnWidth / 2, rect.Top + 46 + itemIndex * 24);
                        DrawLabel(context, "• " + items[itemIndex], center, FittingSize(items[itemIndex], columnWidth - 16, 18), WhiteboardInk.Ink, Math.Min(1, share));
                        pen = new Point(center.X + 30, center.Y + 8);
                    }
                }
                return pen;
            }
            case WhiteboardRowKind.Parts:
            {
                var centerRect = new Rect(rect.Left + rect.Width / 2 - rect.Width * 0.17, midY - 28, rect.Width * 0.34, 56);
                var pen = DrawBox(context, centerRect, row.Text.Length > 0 ? row.Text : row.Label, ColorAt(0), Math.Min(1, progress * 3), ref random);
                var partsProgress = (progress - 0.33) / 0.67;
                if (partsProgress <= 0) { return pen; }
                var perSide = (int)Math.Ceiling(row.Items.Count / 2.0);
                for (var itemIndex = 0; itemIndex < row.Items.Count; itemIndex++)
                {
                    var share = partsProgress * row.Items.Count - itemIndex;
                    if (share <= 0) { break; }
                    var isLeft = itemIndex < perSide;
                    var slot = isLeft ? itemIndex : itemIndex - perSide;
                    var slotCount = Math.Max(1, isLeft ? perSide : row.Items.Count - perSide);
                    var y = rect.Top + rect.Height * (slot + 0.5) / slotCount;
                    var labelWidth = rect.Width * 0.28;
                    var labelRect = new Rect(isLeft ? rect.Left : rect.Right - labelWidth, y - 15, labelWidth, 30);
                    DrawBox(context, labelRect, row.Items[itemIndex], "none", Math.Min(1, share * 1.5), ref random);
                    if (share > 0.6)
                    {
                        var start = new Point(isLeft ? labelRect.Right + 4 : labelRect.Left - 4, y);
                        var end = new Point(isLeft ? centerRect.Left - 4 : centerRect.Right + 4, midY + (y - midY) * 0.4);
                        pen = DrawArrow(context, start, end, null, ColorAt(itemIndex + 1), "", Math.Min(1, (share - 0.6) / 0.4), ref random);
                    }
                }
                return pen;
            }
            case WhiteboardRowKind.Steps:
            {
                var isRightToLeft = SpokenLanguageDetector.ContainsPersian(string.Join(" ", row.Items));
                Point? pen = null;
                for (var itemIndex = 0; itemIndex < row.Items.Count; itemIndex++)
                {
                    var share = Share(progress, itemIndex, row.Items.Count);
                    if (share <= 0) { break; }
                    var y = rect.Top + 32 * itemIndex + 16;
                    var circleCenter = new Point(isRightToLeft ? rect.Right - 13 : rect.Left + 13, y);
                    var fill = WhiteboardInk.Fill(ColorAt(itemIndex)) ?? Colors.White;
                    context.PushOpacity(Math.Min(1, share * 3));
                    context.DrawEllipse(new SolidColorBrush(fill), new Pen(new SolidColorBrush(WhiteboardInk.Stroke(ColorAt(itemIndex))), 1.6), circleCenter, 11, 11);
                    context.Pop();
                    DrawLabel(context, Digits(itemIndex + 1, isRightToLeft), circleCenter, 16, WhiteboardInk.Ink, Math.Min(1, share * 3));
                    var text = MakeText(row.Items[itemIndex], FittingSize(row.Items[itemIndex], rect.Width - 36, 19), WhiteboardInk.Ink);
                    var origin = new Point(isRightToLeft ? rect.Right - 30 - text.Width : rect.Left + 30, y - text.Height / 2);
                    context.PushOpacity(Math.Clamp((share - 0.3) / 0.5, 0, 1));
                    DrawFormatted(context, text, origin, isRightToLeft);
                    context.Pop();
                    pen = new Point(circleCenter.X + (isRightToLeft ? -40 : 40), y + 8);
                }
                return pen;
            }
            case WhiteboardRowKind.Cycle:
            {
                var center = new Point(rect.Left + rect.Width / 2, midY);
                var radiusX = rect.Width * 0.34;
                var radiusY = rect.Height * 0.36;
                var count = row.Items.Count;
                Point Position(int itemIndex)
                {
                    var angle = -Math.PI / 2 + 2 * Math.PI * itemIndex / count;
                    return new Point(center.X + radiusX * Math.Cos(angle), center.Y + radiusY * Math.Sin(angle));
                }
                var boxWidth = Math.Min(112, rect.Width / Math.Max(2, count) * 1.5);
                const double boxHeight = 34;
                Point? pen = null;
                for (var itemIndex = 0; itemIndex < count; itemIndex++)
                {
                    var share = Share(progress, itemIndex, count);
                    if (share <= 0) { break; }
                    var point = Position(itemIndex);
                    pen = DrawBox(context, new Rect(point.X - boxWidth / 2, point.Y - boxHeight / 2, boxWidth, boxHeight), row.Items[itemIndex], ColorAt(itemIndex), Math.Min(1, share * 1.5), ref random);
                    if (share > 0.6)
                    {
                        var next = Position((itemIndex + 1) % count);
                        var direction = next - point;
                        var length = Math.Max(1, direction.Length);
                        var unit = new Vector(direction.X / length, direction.Y / length);
                        var gapX = Math.Abs(unit.X) > 0.001 ? boxWidth / 2 / Math.Abs(unit.X) : double.PositiveInfinity;
                        var gapY = Math.Abs(unit.Y) > 0.001 ? boxHeight / 2 / Math.Abs(unit.Y) : double.PositiveInfinity;
                        var gap = Math.Min(gapX, gapY) + 5;
                        var start = point + unit * gap;
                        var end = next - unit * gap;
                        var middle = new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2);
                        var outward = new Point(middle.X + (middle.X - center.X) * 0.2, middle.Y + (middle.Y - center.Y) * 0.2);
                        pen = DrawArrow(context, start, end, outward, "ink", "", Math.Min(1, (share - 0.6) / 0.4), ref random);
                    }
                }
                return pen;
            }
            case WhiteboardRowKind.Layers:
            {
                Point? pen = null;
                for (var itemIndex = 0; itemIndex < row.Items.Count; itemIndex++)
                {
                    var share = Share(progress, itemIndex, row.Items.Count);
                    if (share <= 0) { break; }
                    pen = DrawBox(context, new Rect(rect.Left + 30, rect.Top + itemIndex * 34, rect.Width - 60, 30), row.Items[itemIndex], ColorAt(itemIndex), Math.Min(1, share * 1.3), ref random);
                }
                return pen;
            }
            case WhiteboardRowKind.Formula:
                // Windows shows the math as clean plain text (x², √, fractions as a/b).
                DrawLabel(context, LatexText.Plain(row.Latex), new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2), FittingSize(row.Latex, rect.Width, 24), WhiteboardInk.Ink, progress);
                return null;
            case WhiteboardRowKind.Plot:
                return DrawPlot(context, row, rect, progress);
            case WhiteboardRowKind.Table:
            {
                var columns = Math.Max(1, row.TableRows.Max(cells => cells.Count));
                const double tableRowHeight = 28;
                var columnWidth = rect.Width / columns;
                var isRightToLeft = SpokenLanguageDetector.ContainsPersian(string.Concat(row.TableRows.SelectMany(cells => cells)));
                Point? pen = null;
                for (var rowIndex = 0; rowIndex < row.TableRows.Count; rowIndex++)
                {
                    var share = Math.Clamp(progress * row.TableRows.Count - rowIndex, 0, 1);
                    if (share <= 0) { break; }
                    var y = rect.Top + rowIndex * tableRowHeight;
                    context.PushOpacity(share);
                    if (rowIndex == 0) { context.DrawRoundedRectangle(new SolidColorBrush(WhiteboardInk.Highlight), null, new Rect(rect.Left, y, rect.Width, tableRowHeight), 4, 4); }
                    context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(rowIndex == 0 ? (byte)150 : (byte)64, 43, 43, 43)), rowIndex == 0 ? 1.4 : 0.9), new Point(rect.Left, y + tableRowHeight), new Point(rect.Left + rect.Width * share, y + tableRowHeight));
                    for (var columnIndex = 0; columnIndex < row.TableRows[rowIndex].Count; columnIndex++)
                    {
                        var slot = isRightToLeft ? columns - 1 - columnIndex : columnIndex;
                        var value = LatexText.Plain(row.TableRows[rowIndex][columnIndex]);
                        DrawLabel(context, value, new Point(rect.Left + columnWidth * (slot + 0.5), y + tableRowHeight / 2), FittingSize(value, columnWidth - 8, rowIndex == 0 ? 18 : 17), WhiteboardInk.Ink, 1);
                    }
                    context.Pop();
                    pen = new Point(rect.Left + rect.Width * share, y + tableRowHeight);
                }
                return pen;
            }
            case WhiteboardRowKind.Bars:
            {
                var maximum = Math.Max(row.Bars.Max(bar => bar.Value), 0.0001);
                var labelWidth = rect.Width * 0.3;
                var isRightToLeft = SpokenLanguageDetector.ContainsPersian(string.Join(" ", row.Bars.Select(bar => bar.Label)));
                Point? pen = null;
                for (var itemIndex = 0; itemIndex < row.Bars.Count; itemIndex++)
                {
                    var share = Share(progress, itemIndex, row.Bars.Count);
                    if (share <= 0) { break; }
                    var bar = row.Bars[itemIndex];
                    var y = rect.Top + itemIndex * 30;
                    var barLength = Math.Max(6, (rect.Width - labelWidth - 54) * Math.Max(0, bar.Value) / maximum) * Math.Min(1, share * 1.3);
                    var barRect = isRightToLeft ? new Rect(rect.Right - labelWidth - 6 - barLength, y + 4, barLength, 20) : new Rect(rect.Left + labelWidth + 6, y + 4, barLength, 20);
                    context.DrawRoundedRectangle(new SolidColorBrush(WhiteboardInk.Fill(ColorAt(itemIndex)) ?? Colors.LightGray), new Pen(new SolidColorBrush(WhiteboardInk.Stroke(ColorAt(itemIndex))), 1.5), barRect, 3, 3);
                    DrawLabel(context, bar.Label, new Point(isRightToLeft ? rect.Right - labelWidth / 2 : rect.Left + labelWidth / 2, y + 14), FittingSize(bar.Label, labelWidth - 4, 18), WhiteboardInk.Ink, Math.Min(1, share * 3));
                    DrawLabel(context, bar.ValueText, new Point(isRightToLeft ? barRect.Left - 24 : barRect.Right + 24, y + 14), 16, WhiteboardInk.Gray, Math.Max(0, (share - 0.6) / 0.4));
                    pen = new Point(isRightToLeft ? barRect.Left : barRect.Right, barRect.Bottom);
                }
                return pen;
            }
            case WhiteboardRowKind.Diagram:
                return WhiteboardDiagram.Library.TryGetValue(row.DiagramName, out var diagram) ? DrawDiagram(context, diagram, row.DiagramLabels, rect, progress, ref random) : null;
            case WhiteboardRowKind.Model:
                if (row.IsBuildingModel)
                {
                    return DrawBox(context, new Rect(rect.Left + rect.Width * 0.25, rect.Top + rect.Height / 2 - 32, rect.Width * 0.5, 64), IsPersian ? "در حال ساختن…" : "building…", "none", 1, ref random);
                }
                // The live 3D view sits on top of this row.
                context.PushOpacity(Math.Min(1, progress * 2));
                context.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(36, 43, 43, 43)), 1) { DashStyle = new DashStyle(new double[] { 4, 4 }, 0) }, new Rect(rect.Left + 1, rect.Top + 1, rect.Width - 2, rect.Height - 2), 8, 8);
                context.Pop();
                return null;
            case WhiteboardRowKind.Picture:
                return DrawPictureRow(context, row, rect, progress, ColorAt, ref random);
            default:
                return DrawSketch(context, row, rect, progress, ref random);
        }
    }

    private Point? DrawPictureRow(DrawingContext context, WhiteboardRow row, Rect rect, double progress, Func<int, string> colorAt, ref SeededRandom random)
    {
        var midY = rect.Top + rect.Height / 2;
        var isWaitingForPhoto = row.Photo is null && !row.IsDrawingFailed && (row.WantsPhoto || row.Drawing is null);
        if (row.Photo is null && (row.Drawing is null || isWaitingForPhoto))
        {
            // A photo is on its way; or there is nothing to show but the name, plainly.
            var waitBox = new Rect(rect.Left + rect.Width * 0.25, midY - 32, rect.Width * 0.5, 64);
            var waitText = row.IsDrawingFailed ? row.PictureSubject : IsPersian ? "در حال آوردن عکس…" : "finding a photo…";
            return DrawBox(context, waitBox, waitText, row.IsDrawingFailed ? colorAt(0) : "none", Math.Max(progress, 0.7), ref random);
        }
        var hasLegend = row.Items.Count > 0;
        var side = Math.Min(rect.Height - 8, hasLegend ? rect.Width * 0.54 : rect.Width);
        var centerX = hasLegend ? rect.Left + rect.Width * 0.29 : rect.Left + rect.Width / 2;
        var box = new Rect(centerX - side / 2, midY - side / 2, side, side);
        var drawEnd = hasLegend ? 0.75 : 1.0;
        Point? pen = null;
        if (row.Photo is { } photo) { DrawPhoto(context, photo, box, Math.Min(1, progress / drawEnd)); }
        else if (row.Drawing is { } drawing) { pen = DrawPicture(context, drawing, box, Math.Min(1, progress / drawEnd), drawing.IsIcon); }
        if (progress <= drawEnd || !hasLegend) { return pen; }
        var rest = (progress - drawEnd) / (1 - drawEnd);
        var isRightToLeft = SpokenLanguageDetector.ContainsPersian(string.Join(" ", row.Items));
        var shown = row.Items.Take(7).ToList();
        var rowHeight = Math.Min(30, rect.Height / shown.Count);
        var listTop = midY - rowHeight * shown.Count / 2;
        var listX = rect.Left + rect.Width * 0.6;
        for (var itemIndex = 0; itemIndex < shown.Count; itemIndex++)
        {
            var share = Math.Clamp(rest * shown.Count - itemIndex, 0, 1);
            if (share <= 0) { break; }
            var y = listTop + rowHeight * (itemIndex + 0.5);
            var dotX = isRightToLeft ? rect.Right - 6 : listX;
            context.PushOpacity(share);
            context.DrawEllipse(new SolidColorBrush(WhiteboardInk.Stroke(colorAt(itemIndex))), null, new Point(dotX, y), 3.5, 3.5);
            var formatted = MakeText(shown[itemIndex], FittingSize(shown[itemIndex], rect.Width * 0.36, 19), WhiteboardInk.Ink);
            DrawFormatted(context, formatted, new Point(isRightToLeft ? rect.Right - 16 - formatted.Width : listX + 11, y - formatted.Height / 2), SpokenLanguageDetector.ContainsPersian(shown[itemIndex]));
            context.Pop();
            pen = new Point(dotX, y);
        }
        return pen;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], BitmapSource> decodedPhotos = new();

    /// <summary>A real photo, fitted into the box with rounded corners, fading in.</summary>
    private static void DrawPhoto(DrawingContext context, byte[] data, Rect box, double progress)
    {
        var image = decodedPhotos.GetValue(data, bytes =>
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new System.IO.MemoryStream(bytes);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        });
        var aspect = (double)image.PixelWidth / Math.Max(image.PixelHeight, 1);
        var size = aspect > 1 ? new Size(box.Width, box.Width / aspect) : new Size(box.Height * aspect, box.Height);
        var frame = new Rect(box.Left + (box.Width - size.Width) / 2, box.Top + (box.Height - size.Height) / 2, size.Width, size.Height);
        context.PushOpacity(Math.Min(1, progress * 1.4));
        context.PushClip(new RectangleGeometry(frame, 8, 8));
        context.DrawImage(image, frame);
        context.Pop();
        context.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(51, 43, 43, 43)), 1), frame, 8, 8);
        context.Pop();
    }

    /// <summary>Paths are parsed once per picture: redrawing every frame stays cheap.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WhiteboardDrawing, List<(Geometry Geometry, Brush? Fill, double Width)>> parsedDrawings = new();

    private static List<(Geometry Geometry, Brush? Fill, double Width)> Parsed(WhiteboardDrawing drawing) => parsedDrawings.GetValue(drawing, source =>
    {
        var result = new List<(Geometry, Brush?, double)>();
        foreach (var stroke in source.Strokes)
        {
            try
            {
                var geometry = Geometry.Parse(stroke.PathData);
                geometry.Freeze();
                Brush? fill = null;
                if (stroke.FillHex is { } hex)
                {
                    fill = new SolidColorBrush(Theme.Hex(hex));
                    fill.Freeze();
                }
                result.Add((geometry, fill, stroke.Width));
            }
            catch (FormatException) { }
        }
        return result;
    });

    /// <summary>Draws a picture stroke by stroke, fitted into the box.</summary>
    private static Point? DrawPicture(DrawingContext context, WhiteboardDrawing drawing, Rect box, double progress, bool background)
    {
        var center = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
        if (background)
        {
            context.PushOpacity(Math.Min(1, progress * 2) * 0.75);
            context.DrawEllipse(new SolidColorBrush(WhiteboardInk.Highlight), null, center, box.Width * 0.46, box.Height * 0.46);
            context.Pop();
        }
        // Icons fit inside their circle; the AI's drawings use the whole box.
        var scale = box.Width / drawing.CanvasSize * (background ? 0.68 : 1);
        var strokes = Parsed(drawing);
        var transform = new MatrixTransform(scale, 0, 0, scale, center.X - drawing.CanvasSize / 2 * scale, center.Y - drawing.CanvasSize / 2 * scale);
        context.PushTransform(transform);
        Point? pen = null;
        for (var index = 0; index < strokes.Count; index++)
        {
            var share = Math.Clamp(progress * strokes.Count - index, 0, 1);
            if (share <= 0) { break; }
            var (geometry, fill, width) = strokes[index];
            var lineWidth = (background ? Math.Max(1.6, width * scale) : Math.Max(1.1, width * scale)) / scale;
            context.PushOpacity(share);
            context.DrawGeometry(fill, new Pen(new SolidColorBrush(WhiteboardInk.Ink), lineWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geometry);
            context.Pop();
            if (share < 1)
            {
                var bounds = geometry.Bounds;
                pen = transform.Transform(new Point(bounds.Right, bounds.Bottom));
            }
        }
        context.Pop();
        return pen;
    }

    private Point? DrawDiagram(DrawingContext context, WhiteboardDiagram diagram, IReadOnlyList<string> labels, Rect rect, double progress, ref SeededRandom random)
    {
        var columnWidth = rect.Width * 0.23;
        var available = new Rect(rect.Left + columnWidth, rect.Top + 4, rect.Width - columnWidth * 2, rect.Height - 8);
        var scale = Math.Min(available.Width / 100, available.Height / diagram.Height);
        var originX = available.Left + (available.Width - 100 * scale) / 2;
        var originY = available.Top + (available.Height - diagram.Height * scale) / 2;
        Point Map((double X, double Y) point) => new(originX + point.X * scale, originY + point.Y * scale);

        const double shapesEnd = 0.6, arrowsEnd = 0.72;
        Point? pen = null;
        var shapeCount = Math.Max(1, diagram.Shapes.Count);
        for (var index = 0; index < diagram.Shapes.Count; index++)
        {
            var share = Math.Clamp(progress / shapesEnd * shapeCount - index, 0, 1);
            if (share <= 0) { break; }
            var shape = diagram.Shapes[index];
            var result = DrawShape(context, shape.Points.Select(Map).ToList(), shape.IsClosed, shape.IsSmooth, shape.Color, shape.Fill, shape.Width, share, ref random);
            if (share < 1) { pen = result; }
        }
        if (progress > shapesEnd)
        {
            var arrowCount = Math.Max(1, diagram.Arrows.Count);
            for (var index = 0; index < diagram.Arrows.Count; index++)
            {
                var share = Math.Clamp((progress - shapesEnd) / (arrowsEnd - shapesEnd) * arrowCount - index, 0, 1);
                if (share <= 0) { break; }
                var arrow = diagram.Arrows[index];
                var result = DrawArrow(context, Map(arrow.From), Map(arrow.To), arrow.Control is { } control ? Map(control) : null, arrow.Color, "", share, ref random);
                if (share < 1) { pen = result; }
            }
        }
        if (progress > arrowsEnd)
        {
            var callouts = diagram.SelectParts(labels).Select(part => (Text: IsPersian ? part.Persian : part.English, Anchor: Map(part.Anchor))).ToList();
            pen = DrawCallouts(context, callouts, rect, available, (progress - arrowsEnd) / (1 - arrowsEnd)) ?? pen;
        }
        return pen;
    }

    private Point? DrawSketch(DrawingContext context, WhiteboardRow row, Rect rect, double progress, ref SeededRandom random)
    {
        var hasLabels = row.Marks.Count > 0 || row.Arrows.Any(arrow => arrow.Label.Length > 0);
        var columnWidth = hasLabels ? rect.Width * 0.22 : 0;
        var box = new Rect(rect.Left + columnWidth, rect.Top + 4, rect.Width - columnWidth * 2, rect.Height - 8);
        Point Map(double x, double y) => new(box.Left + Math.Clamp(x, 0, 100) / 100 * box.Width, box.Top + Math.Clamp(y, 0, 100) / 100 * box.Height);
        // A label near a curve belongs on the curve: put its dot exactly on the line.
        var drawnPoints = row.Shapes.SelectMany(shape => shape.Points).Select(point => Map(point.X, point.Y)).ToList();
        Point Snapped(Point point)
        {
            if (drawnPoints.Count == 0) { return point; }
            var nearest = drawnPoints.OrderBy(candidate => (candidate - point).Length).First();
            return (nearest - point).Length < box.Width * 0.25 ? nearest : point;
        }
        var callouts = row.Marks.Select(mark => (mark.Text, Anchor: Snapped(Map(mark.X, mark.Y)))).ToList();
        foreach (var arrow in row.Arrows.Where(arrow => arrow.Label.Length > 0)) { callouts.Add((arrow.Label, Map((arrow.X1 + arrow.X2) / 2, (arrow.Y1 + arrow.Y2) / 2))); }
        var totalParts = (double)(row.Shapes.Count + row.Arrows.Count + (callouts.Count > 0 ? 1 : 0));
        if (totalParts == 0) { return null; }
        Point? pen = null;
        var partIndex = 0.0;
        double PartProgress(double current) => Math.Clamp(progress * totalParts - current, 0, 1);
        foreach (var shape in row.Shapes)
        {
            var share = PartProgress(partIndex);
            if (share <= 0) { return pen; }
            pen = DrawShape(context, shape.Points.Select(point => Map(point.X, point.Y)).ToList(), shape.IsClosed, shape.IsSmooth, shape.Color, shape.Fill, 1.8, share, ref random);
            partIndex++;
        }
        foreach (var arrow in row.Arrows)
        {
            var share = PartProgress(partIndex);
            if (share <= 0) { return pen; }
            pen = DrawArrow(context, Map(arrow.X1, arrow.Y1), Map(arrow.X2, arrow.Y2), null, arrow.Color, "", share, ref random);
            partIndex++;
        }
        if (callouts.Count > 0 && PartProgress(partIndex) > 0) { pen = DrawCallouts(context, callouts, rect, box, PartProgress(partIndex)) ?? pen; }
        return pen;
    }

    /// <summary>
    /// Labels in the left and right margins, in vertical order, with a leader
    /// line ending in a dot exactly on the part. Evenly spread so they can't overlap.
    /// </summary>
    private Point? DrawCallouts(DrawingContext context, List<(string Text, Point Anchor)> callouts, Rect rect, Rect box, double progress)
    {
        if (callouts.Count == 0) { return null; }
        var columnWidth = Math.Max(60, box.Left - rect.Left - 4);
        var maximumPerSide = Math.Max(1, (int)(rect.Height / 24));
        var middle = box.Left + box.Width / 2;
        var leftSide = callouts.Where(callout => callout.Anchor.X < middle).ToList();
        var rightSide = callouts.Where(callout => callout.Anchor.X >= middle).ToList();
        while (leftSide.Count > maximumPerSide || leftSide.Count > rightSide.Count + 3)
        {
            var crossing = leftSide.OrderByDescending(callout => callout.Anchor.X).First();
            leftSide.Remove(crossing);
            rightSide.Add(crossing);
        }
        while (rightSide.Count > maximumPerSide || rightSide.Count > leftSide.Count + 3)
        {
            var crossing = rightSide.OrderBy(callout => callout.Anchor.X).First();
            rightSide.Remove(crossing);
            leftSide.Add(crossing);
        }
        var ordered = new List<(string Text, Point Anchor, double LabelY, bool IsLeft)>();
        foreach (var (isLeft, side) in new[] { (true, leftSide), (false, rightSide) })
        {
            var sorted = side.OrderBy(callout => callout.Anchor.Y).ToList();
            var positions = sorted.Select(callout => Math.Clamp(callout.Anchor.Y, rect.Top + 11, rect.Bottom - 11)).ToArray();
            const double spacing = 24;
            for (var index = 1; index < positions.Length; index++)
            {
                if (positions[index] < positions[index - 1] + spacing) { positions[index] = positions[index - 1] + spacing; }
            }
            if (positions.Length > 0 && positions[^1] > rect.Bottom - 11)
            {
                positions[^1] = rect.Bottom - 11;
                for (var index = positions.Length - 2; index >= 0; index--)
                {
                    if (positions[index] > positions[index + 1] - spacing) { positions[index] = positions[index + 1] - spacing; }
                }
            }
            for (var index = 0; index < sorted.Count; index++) { ordered.Add((sorted[index].Text, sorted[index].Anchor, positions[index], isLeft)); }
        }
        Point? pen = null;
        var inkBrush = new SolidColorBrush(Color.FromArgb(140, WhiteboardInk.Ink.R, WhiteboardInk.Ink.G, WhiteboardInk.Ink.B));
        for (var index = 0; index < ordered.Count; index++)
        {
            var share = Math.Clamp(progress * ordered.Count - index, 0, 1);
            if (share <= 0) { break; }
            var callout = ordered[index];
            var text = MakeText(callout.Text, FittingSize(callout.Text, columnWidth - 6, 17), WhiteboardInk.Ink);
            var edgeX = callout.IsLeft ? rect.Left + text.Width + 4 : rect.Right - text.Width - 4;
            pen = DrawPartial(context, new List<Point> { new(edgeX, callout.LabelY), callout.Anchor }, Math.Min(1, share * 1.5), inkBrush.Color, 1);
            if (share > 0.6) { context.DrawEllipse(inkBrush, null, callout.Anchor, 2.5, 2.5); }
            var origin = new Point(callout.IsLeft ? rect.Left + 2 : rect.Right - 2 - text.Width, callout.LabelY - text.Height / 2);
            context.PushOpacity(Math.Min(1, share * 2));
            DrawFormatted(context, text, origin, SpokenLanguageDetector.ContainsPersian(callout.Text));
            context.Pop();
        }
        return pen;
    }

    // ——— Pieces ———

    private static string Digits(int number, bool isPersian) =>
        isPersian ? new string(number.ToString(CultureInfo.InvariantCulture).Select(digit => "۰۱۲۳۴۵۶۷۸۹"[digit - '0']).ToArray()) : number.ToString(CultureInfo.InvariantCulture);

    /// <summary>A curve through every point (Catmull-Rom), for organic shapes like a heart.</summary>
    private static List<Point> SmoothPoints(List<Point> points, bool isClosed)
    {
        var result = new List<Point>();
        var count = points.Count;
        var segments = isClosed ? count : count - 1;
        for (var index = 0; index < segments; index++)
        {
            var p0 = isClosed ? points[(index - 1 + count) % count] : points[Math.Max(index - 1, 0)];
            var p1 = points[index % count];
            var p2 = points[(index + 1) % count];
            var p3 = isClosed ? points[(index + 2) % count] : points[Math.Min(index + 2, count - 1)];
            for (var step = 0; step < 8; step++)
            {
                var t = step / 8.0;
                var t2 = t * t;
                var t3 = t2 * t;
                result.Add(new Point(
                    0.5 * (2 * p1.X + (p2.X - p0.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (3 * p1.X - p0.X - 3 * p2.X + p3.X) * t3),
                    0.5 * (2 * p1.Y + (p2.Y - p0.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (3 * p1.Y - p0.Y - 3 * p2.Y + p3.Y) * t3)));
            }
        }
        result.Add(isClosed ? points[0] : points[^1]);
        return result;
    }

    private static Point? DrawShape(DrawingContext context, List<Point> points, bool isClosed, bool isSmooth, string color, string fill, double width, double progress, ref SeededRandom random)
    {
        if (points.Count < 2) { return null; }
        List<Point> outline;
        if (isSmooth)
        {
            outline = SmoothPoints(points, isClosed);
        }
        else
        {
            outline = new List<Point>(points.Count + 1);
            foreach (var point in points) { outline.Add(new Point(point.X + random.Next(-0.5, 0.5), point.Y + random.Next(-0.5, 0.5))); }
            if (isClosed) { outline.Add(outline[0]); }
        }
        if (isClosed && WhiteboardInk.Fill(fill) is { } fillColor)
        {
            var geometry = new StreamGeometry();
            using (var geometryContext = geometry.Open())
            {
                geometryContext.BeginFigure(outline[0], true, true);
                geometryContext.PolyLineTo(outline.Skip(1).ToList(), true, true);
            }
            context.PushOpacity(Math.Min(1, progress * 1.4));
            context.DrawGeometry(new SolidColorBrush(fillColor), null, geometry);
            context.Pop();
        }
        return DrawPartial(context, outline, progress, WhiteboardInk.Stroke(color), width);
    }

    private Point? DrawBox(DrawingContext context, Rect rect, string text, string color, double progress, ref SeededRandom random)
    {
        if (WhiteboardInk.Fill(color) is { } fillColor)
        {
            context.PushOpacity(progress);
            context.DrawRoundedRectangle(new SolidColorBrush(fillColor), null, rect, 4, 4);
            context.Pop();
        }
        var corners = new[] { rect.TopLeft, rect.TopRight, rect.BottomRight, rect.BottomLeft, rect.TopLeft };
        var outline = new List<Point> { corners[0] };
        for (var cornerIndex = 1; cornerIndex < corners.Length; cornerIndex++)
        {
            var from = outline[^1];
            var to = new Point(corners[cornerIndex].X + random.Next(-0.7, 0.7), corners[cornerIndex].Y + random.Next(-0.7, 0.7));
            var control = new Point((from.X + to.X) / 2 + random.Next(-1.2, 1.2), (from.Y + to.Y) / 2 + random.Next(-1.2, 1.2));
            outline.AddRange(SampleQuad(from, control, to));
        }
        var strokeColor = color == "none" ? Color.FromArgb(140, WhiteboardInk.Ink.R, WhiteboardInk.Ink.G, WhiteboardInk.Ink.B) : WhiteboardInk.Stroke(color);
        var pen = DrawPartial(context, outline, progress, strokeColor, 1.8);
        if (progress > 0.6)
        {
            DrawLabel(context, text, new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2), FittingSize(text, rect.Width - 10, 21), WhiteboardInk.Ink, (progress - 0.6) / 0.4);
        }
        return pen;
    }

    private Point? DrawArrow(DrawingContext context, Point start, Point end, Point? curveControl, string color, string label, double progress, ref SeededRandom random)
    {
        var strokeColor = WhiteboardInk.Stroke(color);
        var control = curveControl ?? new Point((start.X + end.X) / 2 + random.Next(-2, 2), (start.Y + end.Y) / 2 + random.Next(-2, 2));
        var pen = DrawPartial(context, SampleQuad(start, control, end, includeStart: true), Math.Min(1, progress / 0.85), strokeColor, 1.6);
        if (progress > 0.85)
        {
            var angle = Math.Atan2(end.Y - control.Y, end.X - control.X);
            var headPen = new Pen(new SolidColorBrush(strokeColor) { Opacity = (progress - 0.85) / 0.15 }, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            foreach (var side in new[] { -1.0, 1.0 })
            {
                context.DrawLine(headPen, end, new Point(end.X - 9 * Math.Cos(angle + side * 0.45), end.Y - 9 * Math.Sin(angle + side * 0.45)));
            }
        }
        if (label.Length > 0 && progress > 0.6)
        {
            DrawLabel(context, label, new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2 - 13), 16, WhiteboardInk.Gray, (progress - 0.6) / 0.4);
        }
        return pen;
    }

    /// <summary>Draws the first <paramref name="progress"/> share of a polyline; returns the pen tip.</summary>
    private static Point? DrawPartial(DrawingContext context, List<Point> points, double progress, Color color, double thickness)
    {
        if (points.Count < 2 || progress <= 0) { return null; }
        var lengths = new double[points.Count];
        for (var index = 1; index < points.Count; index++) { lengths[index] = lengths[index - 1] + (points[index] - points[index - 1]).Length; }
        var target = lengths[^1] * Math.Min(1, progress);
        var visible = new List<Point> { points[0] };
        for (var index = 1; index < points.Count; index++)
        {
            if (lengths[index] <= target) { visible.Add(points[index]); continue; }
            var segment = lengths[index] - lengths[index - 1];
            var fraction = segment <= 0 ? 0 : (target - lengths[index - 1]) / segment;
            visible.Add(points[index - 1] + (points[index] - points[index - 1]) * fraction);
            break;
        }
        var geometry = new StreamGeometry();
        using (var geometryContext = geometry.Open())
        {
            geometryContext.BeginFigure(visible[0], false, false);
            geometryContext.PolyLineTo(visible.Skip(1).ToList(), true, true);
        }
        var pen = new Pen(new SolidColorBrush(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        context.DrawGeometry(null, pen, geometry);
        return visible[^1];
    }

    private static List<Point> SampleQuad(Point from, Point control, Point to, bool includeStart = false)
    {
        var points = new List<Point>();
        for (var step = includeStart ? 0 : 1; step <= 10; step++)
        {
            var t = step / 10.0;
            points.Add(new Point(
                (1 - t) * (1 - t) * from.X + 2 * (1 - t) * t * control.X + t * t * to.X,
                (1 - t) * (1 - t) * from.Y + 2 * (1 - t) * t * control.Y + t * t * to.Y));
        }
        return points;
    }

    /// <summary>Axes, the exact curve, and its true key points labelled with their values (Mac: drawPlot).</summary>
    private Point? DrawPlot(DrawingContext context, WhiteboardRow row, Rect rect, double progress)
    {
        var analyses = row.Functions.Select(function => MathExpression.Parse(function) is { } expression ? PlotAnalysis.Analyze(expression, row.XLow, row.XHigh, row.PlotMarks.ToHashSet()) : null).OfType<PlotAnalysis>().ToList();
        if (analyses.Count == 0) { return null; }
        double yLow = analyses.Min(analysis => analysis.YLow), yHigh = analyses.Max(analysis => analysis.YHigh);
        var box = new Rect(rect.Left + 30, rect.Top + 12, rect.Width - 60, rect.Height - 24);
        Point ToPoint(double x, double y) => new(box.Left + (x - row.XLow) / (row.XHigh - row.XLow) * box.Width, box.Bottom - (y - yLow) / (yHigh - yLow) * box.Height);
        var axisY = yLow <= 0 && 0 <= yHigh ? ToPoint(0, 0).Y : box.Bottom;
        var axisX = row.XLow <= 0 && 0 <= row.XHigh ? ToPoint(0, 0).X : box.Left;
        var axisPen = new Pen(new SolidColorBrush(Color.FromArgb(180, 43, 43, 43)), 1.2);
        context.PushOpacity(Math.Min(1, progress * 4));
        context.DrawLine(axisPen, new Point(box.Left - 6, axisY), new Point(box.Right + 6, axisY));
        context.DrawLine(axisPen, new Point(axisX, box.Bottom + 6), new Point(axisX, box.Top - 6));
        context.Pop();
        DrawLabel(context, "x", new Point(box.Right + 14, axisY), 15, WhiteboardInk.Gray, progress);
        DrawLabel(context, "y", new Point(axisX, box.Top - 14), 15, WhiteboardInk.Gray, progress);
        foreach (var x in new[] { row.XLow, row.XHigh }) { DrawLabel(context, PlotAnalysis.Format(x), new Point(ToPoint(x, 0).X, axisY + 12), 12, WhiteboardInk.Gray, progress); }
        var colors = new[] { "blue", "red", "green" };
        var curveProgress = Math.Clamp((progress - 0.15) / 0.6, 0, 1);
        Point? pen = null;
        context.PushClip(new RectangleGeometry(new Rect(box.Left - 2, box.Top - 2, box.Width + 4, box.Height + 4)));
        for (var index = 0; index < analyses.Count; index++)
        {
            var visible = analyses[index].Samples.Take((int)(analyses[index].Samples.Count * curveProgress)).ToList();
            var geometry = new StreamGeometry();
            using (var geometryContext = geometry.Open())
            {
                var isDrawing = false;
                foreach (var (x, y) in visible)
                {
                    if (!double.IsFinite(y) || y < yLow - (yHigh - yLow) || y > yHigh + (yHigh - yLow)) { isDrawing = false; continue; }
                    var point = ToPoint(x, Math.Clamp(y, yLow, yHigh));
                    if (isDrawing) { geometryContext.LineTo(point, true, true); } else { geometryContext.BeginFigure(point, false, false); isDrawing = true; }
                    pen = point;
                }
            }
            context.DrawGeometry(null, new Pen(new SolidColorBrush(WhiteboardInk.Stroke(colors[index % 3])), 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geometry);
        }
        context.Pop();
        if (progress <= 0.75) { return curveProgress < 1 ? pen : null; }
        var labelProgress = (progress - 0.75) / 0.25;
        foreach (var point in analyses.SelectMany(analysis => analysis.KeyPoints).Where(point => point.Y >= yLow && point.Y <= yHigh))
        {
            var spot = ToPoint(point.X, point.Y);
            context.PushOpacity(labelProgress);
            context.DrawEllipse(new SolidColorBrush(WhiteboardInk.Ink), null, spot, 3.5, 3.5);
            context.Pop();
            var label = point.Kind == "root" ? $"x = {PlotAnalysis.Format(point.X)}" : $"({PlotAnalysis.Format(point.X)}, {PlotAnalysis.Format(point.Y)})";
            DrawLabel(context, label, new Point(Math.Clamp(spot.X, box.Left + 30, box.Right - 30), spot.Y + (spot.Y > box.Top + box.Height / 2 ? -14 : 14)), 14, WhiteboardInk.Ink, labelProgress);
        }
        return null;
    }

    private void DrawLabel(DrawingContext context, string text, Point center, double size, Color color, double opacity)
    {
        if (text.Length == 0) { return; }
        var formatted = MakeText(text, size, color);
        context.PushOpacity(Math.Clamp(opacity, 0, 1));
        DrawFormatted(context, formatted, new Point(center.X - formatted.Width / 2, center.Y - formatted.Height / 2), SpokenLanguageDetector.ContainsPersian(text));
        context.Pop();
    }

    /// <summary>Right-to-left FormattedText draws leftward from its origin, so anchor it on the right edge.</summary>
    private static void DrawFormatted(DrawingContext context, FormattedText text, Point topLeft, bool isRightToLeft) =>
        context.DrawText(text, isRightToLeft ? new Point(topLeft.X + text.Width, topLeft.Y) : topLeft);

    private FormattedText MakeText(string text, double size, Color color)
    {
        var isPersian = SpokenLanguageDetector.ContainsPersian(text);
        var typeface = new Typeface(isPersian ? Ui.PersianFont : WhiteboardInk.HandFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.CurrentUICulture, isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            typeface, isPersian ? size * 0.82 : size, new SolidColorBrush(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private static double TextWidth(string text, double size) => text.Length * size * 0.45;

    private static double FittingSize(string text, double width, double baseSize)
    {
        var estimated = TextWidth(text, baseSize);
        return estimated > width && width > 0 ? Math.Max(11, baseSize * width / estimated) : baseSize;
    }

    /// <summary>The yellow pen that does the drawing.</summary>
    private static void DrawPen(DrawingContext context, Point point)
    {
        var geometry = new StreamGeometry();
        using (var geometryContext = geometry.Open())
        {
            geometryContext.BeginFigure(point, true, true);
            geometryContext.LineTo(new Point(point.X + 13, point.Y + 5), true, true);
            geometryContext.LineTo(new Point(point.X + 5, point.Y + 13), true, true);
        }
        context.DrawGeometry(new SolidColorBrush(WhiteboardInk.Pen), new Pen(new SolidColorBrush(Theme.Hex("#B8901A")), 0.8), geometry);
    }
}

/// <summary>Deterministic randomness so each row keeps the same wobble every frame.</summary>
internal struct SeededRandom
{
    private ulong state;
    public SeededRandom(ulong seed) => state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;

    public double Next(double minimum, double maximum)
    {
        state = state * 6364136223846793005UL + 1442695040888963407UL;
        var unit = (state >> 11) / (double)(1UL << 53);
        return minimum + unit * (maximum - minimum);
    }
}
