using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using BB.Windows.Native;
using BB.Windows.Services;
using BB.Windows.UI;
using Drawing = System.Drawing;

namespace BB.Windows.Overlays;

/// <summary>What the user did with the mouse while holding Talk (Mac: PointerGesture).</summary>
public abstract record PointerGesture
{
    public sealed record CircledArea(Drawing.Rectangle Area) : PointerGesture;
    public sealed record HoveredPoint(Drawing.Point Point) : PointerGesture;
}

/// <summary>
/// "Circle to ask" (Mac: PointerGestureTracker): while Talk is held every
/// mouse movement is recorded; on release a loop or scribble around something
/// becomes the area BB explains, otherwise the spot under the pointer is "this".
/// </summary>
public sealed class PointerGestureTracker
{
    private readonly List<Drawing.Point> trailPoints = new();
    private readonly DispatcherTimer sampler = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly GestureTrailOverlay trailOverlay = new();

    public PointerGestureTracker()
    {
        sampler.Tick += (_, _) => RecordCurrentMouseLocation();
    }

    public void BeginTracking()
    {
        trailPoints.Clear();
        RecordCurrentMouseLocation();
        sampler.Start();
    }

    public PointerGesture EndTracking()
    {
        RecordCurrentMouseLocation();
        sampler.Stop();
        return Classify(trailPoints);
    }

    public void ClearTrail()
    {
        sampler.Stop();
        trailPoints.Clear();
        trailOverlay.Update(trailPoints);
    }

    private void RecordCurrentMouseLocation()
    {
        Win32.GetCursorPos(out var cursor);
        var point = new Drawing.Point(cursor.X, cursor.Y);
        if (trailPoints.Count > 0)
        {
            var last = trailPoints[^1];
            if (Math.Abs(point.X - last.X) + Math.Abs(point.Y - last.Y) < 2) { return; }
        }
        trailPoints.Add(point);
        // A trail of a few hundred points is plenty for any gesture.
        if (trailPoints.Count > 600) { trailPoints.RemoveRange(0, trailPoints.Count - 600); }
        trailOverlay.Update(trailPoints);
    }

    /// <summary>
    /// A circle, box or scribble counts as an area: the trail must cover at
    /// least ~30 pt (×DPI) and travel well beyond a straight line.
    /// </summary>
    public static PointerGesture Classify(IReadOnlyList<Drawing.Point> points)
    {
        Win32.GetCursorPos(out var cursor);
        var restingPoint = points.Count > 0 ? points[^1] : new Drawing.Point(cursor.X, cursor.Y);
        if (points.Count < 6) { return new PointerGesture.HoveredPoint(restingPoint); }

        var minimumX = points.Min(point => point.X);
        var maximumX = points.Max(point => point.X);
        var minimumY = points.Min(point => point.Y);
        var maximumY = points.Max(point => point.Y);
        var scale = Win32.ScaleAt(restingPoint.X, restingPoint.Y);
        var width = (maximumX - minimumX) / scale;
        var height = (maximumY - minimumY) / scale;
        var longestSide = Math.Max(width, height);
        var shortestSide = Math.Min(width, height);
        double pathLength = 0;
        for (var index = 1; index < points.Count; index++)
        {
            pathLength += Math.Sqrt(Math.Pow(points[index].X - points[index - 1].X, 2) + Math.Pow(points[index].Y - points[index - 1].Y, 2)) / scale;
        }
        var isAreaGesture = longestSide >= 30 && shortestSide >= 14 && pathLength >= 1.6 * longestSide;
        if (!isAreaGesture) { return new PointerGesture.HoveredPoint(restingPoint); }
        // Pad a little so things on the edge of the loop are included.
        var padding = (int)(14 * scale);
        return new PointerGesture.CircledArea(Drawing.Rectangle.FromLTRB(minimumX - padding, minimumY - padding, maximumX + padding, maximumY + padding));
    }
}

/// <summary>The glowing stroke drawn while circling (4 px, round caps, cursor color 55% → 100%).</summary>
public sealed class GestureTrailOverlay
{
    private readonly List<(MonitorOverlayWindow Window, Polyline Line)> windows = new();

    public void Update(IReadOnlyList<Drawing.Point> points)
    {
        if (points.Count < 2)
        {
            foreach (var (window, _) in windows) { window.Hide(); }
            return;
        }
        if (windows.Count == 0) { Build(); }
        foreach (var (window, line) in windows)
        {
            var localPoints = new PointCollection(points.Where(point => window.MonitorBounds.Contains(point)).Select(window.ToLocal));
            line.Points = localPoints;
            if (localPoints.Count >= 2 && !window.IsVisible) { window.ShowOnMonitor(); }
            else if (localPoints.Count < 2 && window.IsVisible) { window.Hide(); }
        }
    }

    private void Build()
    {
        var color = CursorColors.ColorOf(CursorColors.Current);
        var glow = CursorColors.GlowOf(CursorColors.Current);
        foreach (var bounds in ScreenCapture.MonitorBounds())
        {
            var window = new MonitorOverlayWindow(bounds);
            var line = new Polyline
            {
                StrokeThickness = 4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stroke = new LinearGradientBrush(Color.FromArgb(140, color.R, color.G, color.B), color, 0),
                Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Color = glow, Opacity = 0.8 },
            };
            window.Content = new Canvas { Children = { line } };
            windows.Add((window, line));
        }
    }

    public void Reset()
    {
        foreach (var (window, _) in windows) { window.Close(); }
        windows.Clear();
    }
}

public abstract record ScreenAnnotation(string Label)
{
    public sealed record Highlight(Drawing.Rectangle Area, string Label) : ScreenAnnotation(Label);
    public sealed record Step(int Number, Drawing.Point Point, string Label) : ScreenAnnotation(Label);
    /// <summary>Hand-drawn yellow ring around a spot.</summary>
    public sealed record Ring(Drawing.Rectangle Area) : ScreenAnnotation("");
    /// <summary>A small handwritten label pinned to a point.</summary>
    public sealed record Callout(Drawing.Point Point, string Label) : ScreenAnnotation(Label);
}

/// <summary>
/// BB's on-screen guidance from [BOX] and [STEP] tags (Mac:
/// AnnotationOverlay): glowing highlight boxes and numbered step markers, one
/// click-through window per monitor, only while there's something to show.
/// </summary>
public sealed class AnnotationOverlay
{
    private readonly List<MonitorOverlayWindow> windows = new();

    public void Show(IReadOnlyList<ScreenAnnotation> annotations)
    {
        Clear();
        if (annotations.Count == 0) { return; }
        var cursorColor = CursorColors.Current;
        var color = CursorColors.ColorOf(cursorColor);
        var glow = CursorColors.GlowOf(cursorColor);
        foreach (var bounds in ScreenCapture.MonitorBounds())
        {
            var onThisScreen = annotations.Where(annotation => annotation switch
            {
                ScreenAnnotation.Highlight highlight => bounds.IntersectsWith(highlight.Area),
                ScreenAnnotation.Step step => bounds.Contains(step.Point),
                ScreenAnnotation.Ring ring => bounds.IntersectsWith(ring.Area),
                ScreenAnnotation.Callout callout => bounds.Contains(callout.Point),
                _ => false,
            }).ToList();
            if (onThisScreen.Count == 0) { continue; }

            var window = new MonitorOverlayWindow(bounds);
            var canvas = new Canvas();
            var placedLabels = new List<Rect>();
            foreach (var annotation in onThisScreen)
            {
                if (annotation is ScreenAnnotation.Highlight highlight)
                {
                    var rect = window.ToLocal(highlight.Area);
                    canvas.Children.Add(HighlightBox(rect, highlight.Label, color, glow));
                }
                else if (annotation is ScreenAnnotation.Ring ring)
                {
                    canvas.Children.Add(HandDrawnRing(window.ToLocal(ring.Area), ring.GetHashCode()));
                }
                else if (annotation is ScreenAnnotation.Callout callout)
                {
                    canvas.Children.Add(CalloutLabel(window.ToLocal(callout.Point), callout.Label, bounds.Width / window.Scale, placedLabels));
                }
                else if (annotation is ScreenAnnotation.Step step)
                {
                    var point = window.ToLocal(step.Point);
                    var marker = StepMarker(step.Number, step.Label, color, glow);
                    Canvas.SetLeft(marker, point.X - 13);
                    Canvas.SetTop(marker, point.Y - 13);
                    canvas.Children.Add(marker);
                }
            }
            canvas.RenderTransformOrigin = new Point(0.5, 0.5);
            var appearScale = new ScaleTransform(0.98, 0.98);
            canvas.RenderTransform = appearScale;
            canvas.Opacity = 0;
            window.Content = canvas;
            window.ShowOnMonitor();
            var appear = TimeSpan.FromMilliseconds(220);
            canvas.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, appear) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            appearScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, appear));
            appearScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, appear));
            windows.Add(window);
        }
    }

    private static FrameworkElement HighlightBox(Rect rect, string label, Color color, Color glow)
    {
        var container = new Canvas();
        var glowEffect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 10, Color = glow, Opacity = 0.4 };
        var box = new Border
        {
            Width = rect.Width + 12,
            Height = rect.Height + 12,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(26, color.R, color.G, color.B)),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(3),
            Effect = glowEffect,
        };
        Canvas.SetLeft(box, rect.Left - 6);
        Canvas.SetTop(box, rect.Top - 6);
        container.Children.Add(box);
        var pulse = new DoubleAnimation(0.4, 0.95, TimeSpan.FromSeconds(0.9)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        glowEffect.BeginAnimation(DropShadowEffect.OpacityProperty, pulse);
        glowEffect.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(10, 24, TimeSpan.FromSeconds(0.9)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

        if (!string.IsNullOrWhiteSpace(label))
        {
            var labelText = Ui.Text(label, 11, FontWeights.SemiBold, "TextPrimary");
            labelText.Foreground = Brushes.White;
            var tag = new Border { Child = labelText, Background = new SolidColorBrush(color), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 3, 7, 3) };
            Canvas.SetLeft(tag, rect.Left);
            Canvas.SetTop(tag, rect.Top - 28);
            container.Children.Add(tag);
        }
        return container;
    }

    /// <summary>A teacher's yellow pen circling something: an uneven ring that draws itself.</summary>
    private static FrameworkElement HandDrawnRing(Rect area, int seed)
    {
        var random = new Random(seed);
        var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        var radiusX = area.Width / 2 + 12;
        var radiusY = area.Height / 2 + 9;
        var startAngle = -2.4 + random.NextDouble() * 0.8;
        var points = new List<Point>();
        const int steps = 48;
        for (var step = 0; step <= steps + 5; step++)
        {
            var angle = startAngle + step / (double)steps * 2 * Math.PI;
            var wobble = 1 + (random.NextDouble() - 0.5) * 0.07;
            points.Add(new Point(center.X + Math.Cos(angle) * radiusX * wobble, center.Y + Math.Sin(angle) * radiusY * wobble));
        }
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(points.Skip(1).ToList(), true, true);
        }
        var path = new System.Windows.Shapes.Path
        {
            Data = geometry,
            Stroke = new SolidColorBrush(Color.FromArgb(230, 0xE8, 0xB9, 0x23)),
            StrokeThickness = 3.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Effect = new DropShadowEffect { ShadowDepth = 1, BlurRadius = 2, Opacity = 0.15 },
        };
        // Draw itself: dash length = whole path, offset animates to zero.
        var length = 0.0;
        for (var index = 1; index < points.Count; index++) { length += (points[index] - points[index - 1]).Length; }
        var dashUnits = length / path.StrokeThickness;
        path.StrokeDashArray = new DoubleCollection { dashUnits, dashUnits };
        path.StrokeDashOffset = dashUnits;
        path.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, new DoubleAnimation(dashUnits, 0, TimeSpan.FromMilliseconds(550)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        return path;
    }

    /// <summary>
    /// A handwritten label on a cream card, with a leader line to a yellow dot on
    /// the part it names. Flips to the left near the screen edge and steps up
    /// out of the way of labels already placed.
    /// </summary>
    private static FrameworkElement CalloutLabel(Point point, string text, double screenWidth, List<Rect> placedLabels)
    {
        var container = new Canvas();
        var isPersian = text.Any(character => character >= '\u0600' && character <= '\u06FF');
        var labelWidth = text.Length * 8.0 + 20;
        var flipsLeft = point.X + 28 + labelWidth > screenWidth - 8;
        var lift = 0.0;
        Rect labelRect;
        do
        {
            labelRect = new Rect(flipsLeft ? point.X - 28 - labelWidth : point.X + 28, point.Y - 44 - lift, labelWidth, 26);
            var overlaps = placedLabels.Any(placed => placed.IntersectsWith(labelRect));
            if (!overlaps) { break; }
            lift += 28;
        }
        while (lift < 300);
        // Near the top of the screen, hang it below the dot instead.
        if (labelRect.Top < 30) { labelRect = new Rect(labelRect.Left, point.Y + 18, labelWidth, 26); }
        placedLabels.Add(labelRect);

        var leader = new Line
        {
            X1 = point.X, Y1 = point.Y,
            X2 = flipsLeft ? labelRect.Right : labelRect.Left, Y2 = labelRect.Top + 13,
            Stroke = Brushes.White, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 2, Opacity = 0.6 },
        };
        container.Children.Add(leader);
        var dot = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0xB9, 0x23)), Stroke = Brushes.White, StrokeThickness = 1.5 };
        Canvas.SetLeft(dot, point.X - 5);
        Canvas.SetTop(dot, point.Y - 5);
        container.Children.Add(dot);
        var label = new TextBlock
        {
            Text = text,
            FontFamily = isPersian ? Ui.PersianFont : new FontFamily(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Patrick Hand"),
            FontSize = isPersian ? 13 : 16,
            Foreground = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)),
            FlowDirection = isPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        var card = new Border
        {
            Child = label,
            Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xF8, 0xEF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, 0x2B, 0x2B, 0x2B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 1, 7, 2),
            Effect = new DropShadowEffect { ShadowDepth = 1, BlurRadius = 4, Opacity = 0.18 },
        };
        Canvas.SetLeft(card, labelRect.Left);
        Canvas.SetTop(card, labelRect.Top);
        container.Children.Add(card);
        container.Opacity = 0;
        container.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(350)));
        return container;
    }

    private static FrameworkElement StepMarker(int number, string label, Color color, Color glow)
    {
        var numberText = new TextBlock
        {
            Text = number.ToString(),
            FontSize = 13,
            FontWeight = FontWeights.Heavy,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = Ui.LatinFont,
        };
        var circle = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = new LinearGradientBrush(Color.FromArgb(191, color.R, color.G, color.B), color, 90),
            BorderBrush = new SolidColorBrush(Color.FromArgb(217, 255, 255, 255)),
            BorderThickness = new Thickness(2),
            Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Color = glow, Opacity = 0.8 },
            Child = numberText,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(circle);
        if (!string.IsNullOrWhiteSpace(label))
        {
            var labelText = Ui.Text(label, 12, FontWeights.SemiBold, "TextPrimary");
            labelText.Foreground = Brushes.White;
            row.Children.Add(new Border
            {
                Child = labelText,
                Background = new SolidColorBrush(Color.FromArgb(191, 0, 0, 0)),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        return row;
    }

    public void Clear()
    {
        foreach (var window in windows) { window.Close(); }
        windows.Clear();
    }
}
