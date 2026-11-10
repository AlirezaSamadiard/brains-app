using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using BB.Windows.Services;
using BB.Windows.UI;
using Drawing = System.Drawing;

namespace BB.Windows.Overlays;

/// <summary>
/// Drag-to-select (Mac: FocusRegionSelection): the screen dims, the user
/// drags a box and BB only looks there for the next questions. Esc cancels;
/// stray clicks don't. A dashed outline with "BB is looking here" stays on
/// screen while an area is active.
/// </summary>
public sealed class FocusRegionSelection
{
    private readonly List<SelectionWindow> selectionWindows = new();
    private OverlayWindow? indicatorWindow;
    private Action<Drawing.Rectangle?>? onFinished;

    public void BeginSelection(Action<Drawing.Rectangle?> completion)
    {
        EndSelection();
        onFinished = completion;
        foreach (var bounds in ScreenCapture.MonitorBounds())
        {
            var window = new SelectionWindow(bounds, Finish);
            window.ShowOnMonitor();
            selectionWindows.Add(window);
        }
        var firstWindow = selectionWindows.FirstOrDefault();
        firstWindow?.Activate();
        firstWindow?.Focus();
    }

    private void Finish(Drawing.Rectangle? selectedArea)
    {
        var completion = onFinished;
        EndSelection();
        // Ignore accidental clicks — a real selection is at least 24×24 pt.
        if (selectedArea is { } area)
        {
            var scale = Native.Win32.ScaleAt(area.Left, area.Top);
            if (area.Width / scale >= 24 && area.Height / scale >= 24)
            {
                completion?.Invoke(area);
                return;
            }
        }
        completion?.Invoke(null);
    }

    private void EndSelection()
    {
        foreach (var window in selectionWindows) { window.Close(); }
        selectionWindows.Clear();
        onFinished = null;
    }

    public void ShowIndicator(Drawing.Rectangle area)
    {
        HideIndicator();
        var scale = Native.Win32.ScaleAt(area.Left, area.Top);
        var inset = (int)(4 * scale);
        var labelSpace = (int)(12 * scale);
        var bounds = Drawing.Rectangle.FromLTRB(area.Left - inset, area.Top - inset - labelSpace, area.Right + inset, area.Bottom + inset);
        var color = CursorColors.ColorOf(CursorColors.Current);
        var glow = CursorColors.GlowOf(CursorColors.Current);

        var outline = new Rectangle
        {
            RadiusX = 10,
            RadiusY = 10,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 3.5, 2.5 },
            Margin = new Thickness(0, 12, 0, 0),
            Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Color = glow, Opacity = 0.7 },
        };
        var tagText = Ui.Text("Brains is looking here", 10, FontWeights.SemiBold, "TextPrimary");
        tagText.Foreground = Brushes.White;
        var tag = new Border
        {
            Child = tagText,
            Background = new SolidColorBrush(color),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 3, 7, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, 2, 0, 0),
        };
        var window = new OverlayWindow
        {
            Width = bounds.Width / scale,
            Height = bounds.Height / scale,
            Content = new Grid { Children = { outline, tag } },
        };
        window.PlacePhysical(bounds);
        window.ShowWithoutActivating();
        window.PlacePhysical(bounds);
        indicatorWindow = window;
    }

    public void HideIndicator()
    {
        indicatorWindow?.Close();
        indicatorWindow = null;
    }

    private sealed class SelectionWindow : MonitorOverlayWindow
    {
        protected override bool IsClickThrough => false;
        private readonly Action<Drawing.Rectangle?> onFinished;
        private readonly Canvas canvas = new() { Background = Brushes.Transparent };
        private readonly Path dimPath = new() { Fill = new SolidColorBrush(Color.FromArgb(89, 0, 0, 0)) };
        private readonly Rectangle outline;
        private readonly TextBlock sizeLabel;
        private readonly TextBlock hint;
        private Point? dragStart;

        public SelectionWindow(Drawing.Rectangle bounds, Action<Drawing.Rectangle?> onFinished) : base(bounds)
        {
            this.onFinished = onFinished;
            ShowActivated = true;
            Focusable = true;
            Cursor = Cursors.Cross;
            var color = CursorColors.ColorOf(CursorColors.Current);
            outline = new Rectangle { RadiusX = 6, RadiusY = 6, Stroke = new SolidColorBrush(color), StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3.5, 2.5 }, Visibility = Visibility.Hidden };
            sizeLabel = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = Ui.LatinFont };
            hint = new TextBlock { Text = "Drag a box around the area Brains should focus on  ·  Esc to cancel", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = Ui.LatinFont };
            canvas.Children.Add(dimPath);
            canvas.Children.Add(outline);
            canvas.Children.Add(sizeLabel);
            canvas.Children.Add(hint);
            Content = canvas;
            Loaded += (_, _) => Redraw(null);
            MouseLeftButtonDown += (_, eventArgs) =>
            {
                dragStart = eventArgs.GetPosition(canvas);
                CaptureMouse();
            };
            MouseMove += (_, eventArgs) =>
            {
                if (dragStart is { } start) { Redraw(new Rect(start, eventArgs.GetPosition(canvas))); }
            };
            MouseLeftButtonUp += (_, eventArgs) =>
            {
                ReleaseMouseCapture();
                if (dragStart is not { } start) { return; }
                dragStart = null;
                var rect = new Rect(start, eventArgs.GetPosition(canvas));
                onFinished(Drawing.Rectangle.FromLTRB(
                    MonitorBounds.Left + (int)(rect.Left * Scale), MonitorBounds.Top + (int)(rect.Top * Scale),
                    MonitorBounds.Left + (int)(rect.Right * Scale), MonitorBounds.Top + (int)(rect.Bottom * Scale)));
            };
            KeyDown += (_, eventArgs) =>
            {
                if (eventArgs.Key == Key.Escape) { onFinished(null); }
            };
        }

        private void Redraw(Rect? selection)
        {
            var full = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
            if (selection is { } rect)
            {
                dimPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(rect, 6, 6));
                outline.Visibility = Visibility.Visible;
                outline.Width = rect.Width;
                outline.Height = rect.Height;
                Canvas.SetLeft(outline, rect.Left);
                Canvas.SetTop(outline, rect.Top);
                sizeLabel.Text = $"{(int)rect.Width} × {(int)rect.Height}";
                Canvas.SetLeft(sizeLabel, rect.Left + 4);
                Canvas.SetTop(sizeLabel, rect.Top - 18);
                hint.Visibility = Visibility.Hidden;
            }
            else
            {
                dimPath.Data = full;
                outline.Visibility = Visibility.Hidden;
                sizeLabel.Text = "";
                hint.Visibility = Visibility.Visible;
                hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(hint, (ActualWidth - hint.DesiredSize.Width) / 2);
                Canvas.SetTop(hint, (ActualHeight - hint.DesiredSize.Height) / 2);
            }
        }
    }
}
