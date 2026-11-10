using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using BB.Agents;

namespace BB.Windows.UI;

public enum MascotMood { Idle, Listening, Thinking, Talking }

/// <summary>
/// BB's character: the BrainsBalance brain (Mac: BuddyMascotView). The brain
/// glyph is a mask over the brand gradient; it breathes when idle, sends out
/// rings while listening, shows blinking dots while thinking and bounces while
/// talking. Animation runs only while it's on screen.
/// </summary>
public sealed class MascotView : Grid
{
    public static readonly ImageSource BrainGlyph = LoadImage("brain-glyph.png");
    /// <summary>BB's character: head-and-shoulders for the big mascot, the face for small sizes.</summary>
    public static readonly ImageSource CharacterBust = LoadImage("character-bust.png");
    public static readonly ImageSource CharacterFace = LoadImage("character-face.png");
    /// <summary>Head to chest, so the "B" on his shirt shows (buddy avatars).</summary>
    public static readonly ImageSource CharacterAvatar = LoadImage("character-avatar.png");
    /// <summary>Below this size only the face is readable.</summary>
    public const double FaceOnlyBelowSize = 40;

    private static ImageSource LoadImage(string fileName)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Assets/" + fileName);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private readonly double size;
    private readonly Rectangle brain;
    private readonly Rectangle glow;
    private readonly ScaleTransform brainScale = new(1, 1);
    private readonly TranslateTransform brainOffset = new();
    private readonly Ellipse[] rings = new Ellipse[2];
    private readonly Ellipse[] dots = new Ellipse[3];
    private readonly DispatcherTimer frameTimer = new(DispatcherPriority.Render);
    private MascotMood mood = MascotMood.Idle;

    public double AudioLevel { get; set; }

    public MascotMood Mood
    {
        get => mood;
        set
        {
            mood = value;
            frameTimer.Interval = TimeSpan.FromMilliseconds(33);
            // Idle = a still brain (no timer at all) to save battery; moods animate.
            if (mood == MascotMood.Idle)
            {
                frameTimer.Stop();
                brainScale.ScaleX = brainScale.ScaleY = 1;
                brainOffset.Y = 0;
                glow.Opacity = 0.5;
            }
            else if (IsVisible)
            {
                frameTimer.Start();
            }
            foreach (var ring in rings) { ring.Visibility = mood == MascotMood.Listening ? Visibility.Visible : Visibility.Collapsed; }
            foreach (var dot in dots) { dot.Visibility = mood == MascotMood.Thinking ? Visibility.Visible : Visibility.Collapsed; }
        }
    }

    public MascotView(double size)
    {
        this.size = size;
        Width = size * 1.5;
        Height = size * 1.5;
        var mask = new ImageBrush(BrainGlyph) { Stretch = Stretch.Uniform };
        mask.Freeze();

        glow = new Rectangle { Width = size, Height = size, OpacityMask = mask, Effect = new BlurEffect { Radius = size * 0.16 } };
        glow.SetResourceReference(Shape.FillProperty, "BrainGlow");
        brain = new Rectangle
        {
            Width = size,
            Height = size,
            OpacityMask = mask,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { brainScale, brainOffset } },
        };
        // BB's character, with the same moods as before (breathing, bounce, rings, dots).
        if (size < FaceOnlyBelowSize)
        {
            brain.Width = brain.Height = size * 1.25;
            brain.RadiusX = brain.RadiusY = size * 0.625;
            brain.OpacityMask = null;
            brain.Fill = new ImageBrush(CharacterFace) { Stretch = Stretch.UniformToFill };
        }
        else
        {
            brain.Width = brain.Height = size * 1.42;
            brain.OpacityMask = null;
            brain.Fill = new ImageBrush(CharacterBust) { Stretch = Stretch.Uniform };
            brain.Effect = new DropShadowEffect { ShadowDepth = size * 0.03, Direction = 270, BlurRadius = size * 0.12, Opacity = 0.18 };
        }
        glow.Visibility = Visibility.Collapsed;
        Width = Math.Max(Width, brain.Width);
        Height = Math.Max(Height, brain.Height);

        for (var index = 0; index < rings.Length; index++)
        {
            rings[index] = new Ellipse { StrokeThickness = Math.Max(1, size * 0.03), Visibility = Visibility.Collapsed };
            rings[index].SetResourceReference(Shape.StrokeProperty, "BrainGlow");
            Children.Add(rings[index]);
        }
        Children.Add(glow);
        Children.Add(brain);

        var dotRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        for (var index = 0; index < dots.Length; index++)
        {
            var dotSize = Math.Max(2, size * 0.08);
            dots[index] = new Ellipse { Width = dotSize, Height = dotSize, Margin = new Thickness(dotSize * 0.35, 0, 0, 0), Visibility = Visibility.Collapsed };
            dots[index].SetResourceReference(Shape.FillProperty, "BrainGlow");
            dotRow.Children.Add(dots[index]);
        }
        Children.Add(dotRow);

        frameTimer.Interval = TimeSpan.FromMilliseconds(66);
        frameTimer.Tick += (_, _) => Animate();
        glow.Opacity = 0.5;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && mood != MascotMood.Idle) { frameTimer.Start(); } else { frameTimer.Stop(); }
        };
    }

    private void Animate()
    {
        var time = Environment.TickCount64 / 1000.0;
        var breathingScale = 1 + 0.03 * Math.Sin(time * 2.0);
        var talkingBounce = mood == MascotMood.Talking ? 0.06 * Math.Abs(Math.Sin(time * 9)) * (0.6 + 0.4 * Math.Abs(Math.Sin(time * 3.7))) : 0;
        var listeningBoost = mood == MascotMood.Listening ? Math.Min(0.12, AudioLevel * 0.35) : 0;
        brainScale.ScaleX = brainScale.ScaleY = breathingScale + talkingBounce * 0.5 + listeningBoost * 0.5;
        brainOffset.Y = -talkingBounce * size * 0.25;
        glow.Opacity = mood switch
        {
            MascotMood.Idle => 0.45 + 0.15 * Math.Sin(time * 2.0),
            MascotMood.Listening => 0.75,
            MascotMood.Thinking => 0.55 + 0.3 * Math.Sin(time * 5),
            _ => 0.8,
        };

        if (mood == MascotMood.Listening)
        {
            for (var index = 0; index < rings.Length; index++)
            {
                var phase = (time * 0.8 + index * 0.5) % 1.0;
                var ringSize = size * (0.9 + 0.55 * phase + Math.Min(0.2, AudioLevel * 0.6));
                rings[index].Width = ringSize;
                rings[index].Height = ringSize;
                rings[index].Opacity = 0.7 * (1 - phase);
            }
        }
        if (mood == MascotMood.Thinking)
        {
            for (var index = 0; index < dots.Length; index++)
            {
                dots[index].Opacity = 0.3 + 0.7 * Math.Max(0, Math.Sin(time * 6 - index * 0.9));
            }
        }
    }
}

/// <summary>
/// A buddy's face (Mac: BBAgentAvatarView): the BB brain in white on the
/// buddy's color, with a white job badge for specialists.
/// </summary>
public static class AgentAvatar
{
    public static FrameworkElement Create(BBAgent agent, double size)
    {
        var details = BBAgentInfo.Details(agent);
        var color = Theme.Hex(details.AccentHex);
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Fill = new LinearGradientBrush(Color.FromArgb(191, color.R, color.G, color.B), color, new Point(0, 0), new Point(1, 1)),
        });
        // Every buddy is the BB character (head to chest, "B" shirt) on its own color.
        grid.Children.Add(new Ellipse { Width = size, Height = size, Fill = new ImageBrush(MascotView.CharacterAvatar) { Stretch = Stretch.UniformToFill } });
        if (agent != BBAgent.BB)
        {
            var badgeSize = size * 0.42;
            var badge = new Border
            {
                Width = badgeSize,
                Height = badgeSize,
                CornerRadius = new CornerRadius(badgeSize / 2),
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -size * 0.06, -size * 0.06),
                Child = new TextBlock
                {
                    Text = BBAgentInfo.BadgeGlyph(agent),
                    FontFamily = Ui.IconFont,
                    FontSize = size * 0.2,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(color),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            grid.Children.Add(badge);
        }
        return grid;
    }
}
