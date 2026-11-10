using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using BB.Windows.Native;
using BB.Windows.UI;
using Drawing = System.Drawing;

namespace BB.Windows.Overlays;

public enum BuddyVoiceState { Idle, Listening, Processing, Responding }

/// <summary>
/// The blue triangle that lives next to the mouse (Mac: OverlayWindow /
/// BlueCursorView). A small click-through window follows the cursor at
/// +35, +25 points; when BB points at something it flies there on a curved
/// arc, shows the label, holds for 3 s and flies back. While listening it
/// becomes a waveform, while thinking a spinner.
/// </summary>
public sealed class CursorBuddyWindow : OverlayWindow
{
    private const double TipX = 26;
    private const double TipY = 26;
    private const double FollowOffsetX = 35;
    private const double FollowOffsetY = 25;
    private const double RestingRotation = -35;

    private readonly Canvas canvas = new() { Width = 460, Height = 150 };
    private readonly Path triangle;
    private readonly RotateTransform triangleRotation = new(RestingRotation, 8, 8);
    private readonly ScaleTransform triangleScale = new(1, 1, 8, 8);
    private readonly DropShadowEffect triangleGlow = new() { ShadowDepth = 0, BlurRadius = 16 };
    private readonly StackPanel waveform = new() { Orientation = Orientation.Horizontal, Height = 18 };
    private readonly List<Rectangle> waveformBars = new();
    private readonly Path spinner;
    private readonly RotateTransform spinnerRotation = new(0, 9, 9);
    private readonly Border labelBubble;
    private readonly TextBlock labelText;
    private readonly ScaleTransform labelScale = new(1, 1);
    private readonly DispatcherTimer frameTimer;

    private enum Mode { Following, Flying, Pointing, Returning }
    private Mode mode = Mode.Following;
    private double positionX;
    private double positionY;
    private bool hasPosition;
    private BuddyVoiceState voiceState = BuddyVoiceState.Idle;
    private double audioLevel;
    private DateTime lastMovement = DateTime.UtcNow;

    // Flight
    private Point flightStart, flightControl, flightEnd;
    private DateTime flightStartTime;
    private double flightDuration;
    private Action? onFlightComplete;
    private string pendingLabel = "";
    private DispatcherTimer? pointingTimer;
    private Point returnStartCursor;

    public bool IsEnabledByUser { get; set; } = true;

    private readonly Win32.WinEventDelegate cursorMovedCallback;
    private IntPtr cursorHook;

    private void OnCursorMoved(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject == Win32.OBJID_CURSOR) { WakeUp(); }
    }

    /// <summary>Runs the 60 fps loop only while something is moving or animating.</summary>
    private void WakeUp()
    {
        if (!IsVisible) { return; }
        if (!frameTimer.IsEnabled) { frameTimer.Start(); }
    }
    public bool IsPointing => mode != Mode.Following;

    public CursorBuddyWindow()
    {
        Width = canvas.Width;
        Height = canvas.Height;
        Content = canvas;

        triangle = new Path
        {
            Data = TriangleGeometry(16),
            Width = 16,
            Height = 16,
            RenderTransform = new TransformGroup { Children = { triangleScale, triangleRotation } },
            Effect = triangleGlow,
        };
        Canvas.SetLeft(triangle, TipX - 8);
        Canvas.SetTop(triangle, TipY - 8);
        canvas.Children.Add(triangle);

        for (var index = 0; index < 5; index++)
        {
            var bar = new Rectangle
            {
                Width = 2.5,
                Height = 3,
                RadiusX = 1.25,
                RadiusY = 1.25,
                Margin = new Thickness(index == 0 ? 0 : 2, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new LinearGradientBrush(Theme.Hex("#F3FBFF"), Theme.Hex("#8FD2FF"), 90),
            };
            waveformBars.Add(bar);
            waveform.Children.Add(bar);
        }
        waveform.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 10, Color = Theme.Hex("#AEE3FF") };
        Canvas.SetLeft(waveform, TipX - 9);
        Canvas.SetTop(waveform, TipY - 9);
        canvas.Children.Add(waveform);

        spinner = new Path
        {
            Data = Geometry.Parse("M 9,1.5 A 7.5,7.5 0 1 1 1.5,9"),
            StrokeThickness = 2.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 18,
            Height = 18,
            RenderTransform = spinnerRotation,
        };
        Canvas.SetLeft(spinner, TipX - 9);
        Canvas.SetTop(spinner, TipY - 9);
        canvas.Children.Add(spinner);

        labelText = new TextBlock { FontSize = 11, FontWeight = FontWeights.Medium, FontFamily = Ui.LatinFont };
        labelBubble = new Border
        {
            Child = labelText,
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(6),
            RenderTransform = labelScale,
            Opacity = 0,
        };
        Canvas.SetLeft(labelBubble, TipX + 12);
        Canvas.SetTop(labelBubble, TipY + 8);
        canvas.Children.Add(labelBubble);

        ApplyColors();
        ApplyVoiceStateVisuals();

        frameTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        frameTimer.Tick += (_, _) => OnFrame();
        cursorMovedCallback = OnCursorMoved;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                // Event-driven: Windows tells us when the mouse moves; no polling while it rests.
                if (cursorHook == IntPtr.Zero)
                {
                    cursorHook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_LOCATIONCHANGE, Win32.EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, cursorMovedCallback, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
                }
                WakeUp();
            }
            else
            {
                frameTimer.Stop();
                if (cursorHook != IntPtr.Zero) { Win32.UnhookWinEvent(cursorHook); cursorHook = IntPtr.Zero; }
            }
        };
    }

    private static Geometry TriangleGeometry(double size)
    {
        var height = size * Math.Sqrt(3) / 2;
        var center = size / 2;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(center, center - height / 1.5), true, true);
            context.LineTo(new Point(center - size / 2, center + height / 3), true, false);
            context.LineTo(new Point(center + size / 2, center + height / 3), true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    public void ApplyColors()
    {
        var cursorColor = CursorColors.Current;
        var color = CursorColors.ColorOf(cursorColor);
        triangle.Fill = new SolidColorBrush(color);
        triangleGlow.Color = CursorColors.GlowOf(cursorColor);
        spinner.Stroke = new SolidColorBrush(color);
        labelBubble.Background = new SolidColorBrush(color);
        labelBubble.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Color = CursorColors.GlowOf(cursorColor), Opacity = 0.5 };
        labelText.Foreground = new SolidColorBrush(CursorColors.LabelOf(cursorColor));
    }

    public void SetVoiceState(BuddyVoiceState state)
    {
        voiceState = state;
        ApplyVoiceStateVisuals();
        UpdateVisibility();
        WakeUp();
    }

    public void SetAudioLevel(double level) => audioLevel = level;

    private void ApplyVoiceStateVisuals()
    {
        triangle.Visibility = voiceState is BuddyVoiceState.Idle or BuddyVoiceState.Responding || mode != Mode.Following ? Visibility.Visible : Visibility.Hidden;
        waveform.Visibility = voiceState == BuddyVoiceState.Listening && mode == Mode.Following ? Visibility.Visible : Visibility.Hidden;
        spinner.Visibility = voiceState == BuddyVoiceState.Processing && mode == Mode.Following ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>Shown while enabled, and always while BB is busy or pointing.</summary>
    public void UpdateVisibility()
    {
        var shouldShow = IsEnabledByUser || voiceState != BuddyVoiceState.Idle || mode != Mode.Following;
        if (shouldShow && !IsVisible)
        {
            SnapToCursor();
            ShowWithoutActivating();
        }
        else if (!shouldShow && IsVisible)
        {
            Hide();
        }
    }

    private Point FollowTarget()
    {
        Win32.GetCursorPos(out var cursor);
        var scale = Win32.ScaleAt(cursor.X, cursor.Y);
        return new Point(cursor.X + FollowOffsetX * scale, cursor.Y + FollowOffsetY * scale);
    }

    private void SnapToCursor()
    {
        var target = FollowTarget();
        positionX = target.X;
        positionY = target.Y;
        hasPosition = true;
        PlaceAtPosition();
    }

    private void PlaceAtPosition()
    {
        var scale = Win32.ScaleAt((int)positionX, (int)positionY);
        MovePhysical((int)Math.Round(positionX - TipX * scale), (int)Math.Round(positionY - TipY * scale));
    }

    private void OnFrame()
    {
        if (!hasPosition) { SnapToCursor(); }
        switch (mode)
        {
            case Mode.Following:
                var target = FollowTarget();
                var deltaX = target.X - positionX;
                var deltaY = target.Y - positionY;
                if (Math.Abs(deltaX) < 0.3 && Math.Abs(deltaY) < 0.3)
                {
                    // At rest: sleep until the mouse moves again (unless the waveform/spinner is animating).
                    var isAnimating = voiceState is BuddyVoiceState.Listening or BuddyVoiceState.Processing;
                    if (!isAnimating && (DateTime.UtcNow - lastMovement).TotalMilliseconds > 250) { frameTimer.Stop(); }
                }
                else
                {
                    lastMovement = DateTime.UtcNow;
                    // Spring-like follow (Mac: spring response 0.2, damping 0.6).
                    positionX += deltaX * 0.45;
                    positionY += deltaY * 0.45;
                    PlaceAtPosition();
                }
                if (voiceState == BuddyVoiceState.Listening) { AnimateWaveform(); }
                if (voiceState == BuddyVoiceState.Processing) { spinnerRotation.Angle = (spinnerRotation.Angle + 12) % 360; }
                break;
            case Mode.Flying:
            case Mode.Returning:
                AdvanceFlight();
                if (mode == Mode.Returning)
                {
                    // Moving the mouse a lot during the return cancels it.
                    Win32.GetCursorPos(out var cursor);
                    if (Math.Abs(cursor.X - returnStartCursor.X) + Math.Abs(cursor.Y - returnStartCursor.Y) > 120)
                    {
                        FinishFlight();
                        mode = Mode.Following;
                        ResetPose();
                    }
                }
                break;
        }
    }

    private void AnimateWaveform()
    {
        var time = Environment.TickCount64 / 1000.0;
        for (var index = 0; index < waveformBars.Count; index++)
        {
            var wobble = 0.55 + 0.45 * Math.Abs(Math.Sin(time * 9 + index * 1.3));
            waveformBars[index].Height = 3 + Math.Min(1, audioLevel * 3) * 13 * wobble;
        }
    }

    /// <summary>Flies to a physical screen point and shows a label there (Mac: element pointing).</summary>
    public void PointAt(Drawing.Point physicalTarget, string? label)
    {
        pointingTimer?.Stop();
        pendingLabel = string.IsNullOrWhiteSpace(label) || label == "none" ? "" : label!;
        HideLabel(immediately: true);
        if (!IsVisible)
        {
            SnapToCursor();
            ShowWithoutActivating();
        }
        mode = Mode.Flying;
        WakeUp();
        ApplyVoiceStateVisuals();
        StartFlight(new Point(physicalTarget.X, physicalTarget.Y), ArrivedAtTarget);
    }

    private void ArrivedAtTarget()
    {
        mode = Mode.Pointing;
        triangleRotation.Angle = RestingRotation;
        if (pendingLabel.Length > 0) { ShowLabelTyped(pendingLabel); }
        pointingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        pointingTimer.Tick += (_, _) =>
        {
            pointingTimer!.Stop();
            HideLabel(immediately: false);
            var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            delay.Tick += (_, _) =>
            {
                delay.Stop();
                FlyBack();
            };
            delay.Start();
        };
        pointingTimer.Start();
    }

    private void FlyBack()
    {
        if (mode != Mode.Pointing) { return; }
        Win32.GetCursorPos(out var cursor);
        returnStartCursor = new Point(cursor.X, cursor.Y);
        mode = Mode.Returning;
        WakeUp();
        StartFlight(FollowTarget(), () =>
        {
            mode = Mode.Following;
            ResetPose();
            UpdateVisibility();
        });
    }

    /// <summary>Stop pointing right away (Esc / Stop / new question).</summary>
    public void ClearPoint()
    {
        pointingTimer?.Stop();
        HideLabel(immediately: true);
        if (mode == Mode.Following) { return; }
        FinishFlight();
        mode = Mode.Following;
        ResetPose();
        UpdateVisibility();
    }

    private void ResetPose()
    {
        triangleRotation.Angle = RestingRotation;
        triangleScale.ScaleX = triangleScale.ScaleY = 1;
        triangleGlow.BlurRadius = 16;
        ApplyVoiceStateVisuals();
    }

    private void StartFlight(Point end, Action onComplete)
    {
        flightStart = new Point(positionX, positionY);
        flightEnd = end;
        var scale = Win32.ScaleAt((int)end.X, (int)end.Y);
        var distanceInPoints = Math.Sqrt(Math.Pow(end.X - flightStart.X, 2) + Math.Pow(end.Y - flightStart.Y, 2)) / scale;
        // Short hops are quick, long flights more dramatic: 0.6 s – 1.4 s.
        flightDuration = Math.Clamp(distanceInPoints / 800.0, 0.6, 1.4);
        var arcHeight = Math.Min(distanceInPoints * 0.2, 80) * scale;
        flightControl = new Point((flightStart.X + end.X) / 2, (flightStart.Y + end.Y) / 2 - arcHeight);
        flightStartTime = DateTime.UtcNow;
        onFlightComplete = onComplete;
    }

    private void AdvanceFlight()
    {
        var linearProgress = Math.Min(1, (DateTime.UtcNow - flightStartTime).TotalSeconds / flightDuration);
        // Smoothstep easing: 3t² − 2t³.
        var t = linearProgress * linearProgress * (3 - 2 * linearProgress);
        var oneMinusT = 1 - t;
        positionX = oneMinusT * oneMinusT * flightStart.X + 2 * oneMinusT * t * flightControl.X + t * t * flightEnd.X;
        positionY = oneMinusT * oneMinusT * flightStart.Y + 2 * oneMinusT * t * flightControl.Y + t * t * flightEnd.Y;
        PlaceAtPosition();

        // Face the direction of travel (tangent of the curve), +90° because the tip points up.
        var tangentX = 2 * oneMinusT * (flightControl.X - flightStart.X) + 2 * t * (flightEnd.X - flightControl.X);
        var tangentY = 2 * oneMinusT * (flightControl.Y - flightStart.Y) + 2 * t * (flightEnd.Y - flightControl.Y);
        if (Math.Abs(tangentX) + Math.Abs(tangentY) > 0.01) { triangleRotation.Angle = Math.Atan2(tangentY, tangentX) * 180 / Math.PI + 90; }

        // Grows to ~1.3× at the apex; the glow intensifies in flight.
        var flightScale = 1 + Math.Sin(linearProgress * Math.PI) * 0.3;
        triangleScale.ScaleX = triangleScale.ScaleY = flightScale;
        triangleGlow.BlurRadius = 16 + (flightScale - 1) * 40;

        if (linearProgress >= 1) { FinishFlight(); }
    }

    private void FinishFlight()
    {
        var completion = onFlightComplete;
        onFlightComplete = null;
        triangleScale.ScaleX = triangleScale.ScaleY = 1;
        triangleGlow.BlurRadius = 16;
        completion?.Invoke();
    }

    private void ShowLabelTyped(string label)
    {
        labelText.Text = "";
        labelBubble.BeginAnimation(OpacityProperty, null);
        labelBubble.Opacity = 1;
        labelScale.ScaleX = labelScale.ScaleY = 0.5;
        var popIn = new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(400)) { EasingFunction = new ElasticEase { Oscillations = 1, Springiness = 6 } };
        labelScale.BeginAnimation(ScaleTransform.ScaleXProperty, popIn);
        labelScale.BeginAnimation(ScaleTransform.ScaleYProperty, popIn);
        var characterIndex = 0;
        var typingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        typingTimer.Tick += (_, _) =>
        {
            if (characterIndex >= label.Length || mode != Mode.Pointing)
            {
                typingTimer.Stop();
                return;
            }
            characterIndex++;
            Ui.SetMixedText(labelText, label[..characterIndex]);
        };
        typingTimer.Start();
    }

    private void HideLabel(bool immediately)
    {
        if (immediately)
        {
            labelBubble.BeginAnimation(OpacityProperty, null);
            labelBubble.Opacity = 0;
            return;
        }
        labelBubble.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(500)));
    }
}
