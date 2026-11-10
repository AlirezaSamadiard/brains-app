using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using BB.Sketching;
using BB.Speech;
using BB.Windows.UI;
using Vector3 = System.Numerics.Vector3;

namespace BB.Windows.Overlays;

/// <summary>
/// A small rotatable 3D model on the whiteboard card (Mac: WhiteboardModel3DView).
/// Labels follow their parts as you drag. WPF only redraws when something changes,
/// so a model that's just sitting there costs nothing.
/// </summary>
internal sealed class WhiteboardModelView : Grid
{
    private static readonly Dictionary<string, string> palette = new()
    {
        ["red"] = "#D9534A", ["rose"] = "#E88A80", ["blue"] = "#4A7FC9", ["sky"] = "#8CC5E8", ["green"] = "#4E9A5A", ["pcb"] = "#2E7D4F", ["yellow"] = "#EFC94C",
        ["gold"] = "#D9A93A", ["orange"] = "#E58A2F", ["rust"] = "#B5533C", ["purple"] = "#8A6CD8", ["cream"] = "#F2E6C9", ["white"] = "#F4F4F2", ["gray"] = "#9A9A96",
        ["silver"] = "#C4C7CC", ["steel"] = "#9BA6B2", ["metal"] = "#8B8F96", ["graphite"] = "#55585E", ["dark"] = "#2F3136", ["copper"] = "#C97B4A", ["glass"] = "#8FC7E8",
    };
    private const double CameraDistance = 1.05 / 0.2419; // 1.05 / sin(14°)

    private sealed class PartView
    {
        public required BuiltModel.BuiltPart Built { get; init; }
        public required GeometryModel3D Model { get; init; }
        public required TranslateTransform3D Offset { get; init; }
        public required DiffuseMaterial Diffuse { get; init; }
        public required Color BaseColor { get; init; }
        public required byte Alpha { get; init; }
    }

    private readonly Viewport3D viewport = new() { ClipToBounds = true };
    private readonly PerspectiveCamera camera = new() { FieldOfView = 38, NearPlaneDistance = 0.1, FarPlaneDistance = 30, UpDirection = new Vector3D(0, 1, 0) };
    private readonly DirectionalLight headLight = new(Color.FromRgb(205, 205, 205), new Vector3D(0, 0, -1));
    private readonly ModelVisual3D modelVisual = new();
    private readonly AxisAngleRotation3D entranceRotation = new(new Vector3D(0, 1, 0), -40);
    private readonly List<PartView> parts = new();
    private readonly List<(string Id, string Text)> labelTexts;
    private readonly LabelLayer labels;
    private readonly TextBlock explodeText = new();
    private readonly DispatcherTimer animation = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly double startYaw;
    private readonly double startPitch;
    private readonly bool isPersian;
    private double yaw;
    private double pitch;
    private Point dragStart;
    private Point dragLast;
    private bool isDragging;
    private bool didMove;
    private bool isExploded;
    private double explodeAmount;
    private double entranceAmount;
    private string? selectedPart;

    public string ModelName { get; }

    public WhiteboardModelView(WhiteboardModelSpec spec, IReadOnlyList<string> labelNames, bool isPersian)
    {
        ModelName = spec.Name;
        this.isPersian = isPersian;
        labelTexts = spec.IsFromPicture ? new() : spec.SelectedParts(labelNames).Select(part => (part.Id, isPersian ? part.Persian : part.English)).ToList();
        startYaw = yaw = spec.Yaw * Math.PI / 180;
        startPitch = pitch = spec.Pitch * Math.PI / 180;

        var built = BuiltModel.Build(spec);
        var group = new Model3DGroup();
        group.Children.Add(new AmbientLight(Color.FromRgb(174, 174, 174)));
        // See-through parts go last so what's inside them still draws.
        foreach (var part in built.Parts.OrderBy(part => part.Part.IsShell || part.Part.Color == "glass" ? 1 : 0))
        {
            var hex = palette.TryGetValue(part.Part.Color, out var named) ? named : part.Part.Color.StartsWith('#') && part.Part.Color.Length == 7 ? part.Part.Color : palette["gray"];
            var color = Theme.Hex(hex);
            var alpha = part.Part.IsShell ? (byte)66 : part.Part.Color == "glass" ? (byte)158 : (byte)255;
            var diffuse = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)));
            if (part.Part.Cutout is { } cutout)
            {
                // A real picture: its true colors are the skin.
                var skin = BitmapSource.Create(cutout.SkinWidth, cutout.SkinHeight, 96, 96, PixelFormats.Bgra32, null, cutout.Skin, cutout.SkinWidth * 4);
                skin.Freeze();
                var skinBrush = new ImageBrush(skin) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1), Stretch = Stretch.Fill };
                skinBrush.Freeze();
                diffuse = new DiffuseMaterial(skinBrush);
            }
            var material = new MaterialGroup();
            material.Children.Add(diffuse);
            material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(70, 70, 70)), 30));
            var mesh = new MeshGeometry3D
            {
                Positions = new Point3DCollection(part.Mesh.Positions.Select(p => new Point3D(p.X, p.Y, p.Z))),
                Normals = new Vector3DCollection(part.Mesh.Normals.Select(n => new Vector3D(n.X, n.Y, n.Z))),
                TriangleIndices = new Int32Collection(part.Mesh.Indices),
                TextureCoordinates = new PointCollection(part.Mesh.Uvs.Select(uv => new Point(uv.X, uv.Y))),
            };
            mesh.Freeze();
            var offset = new TranslateTransform3D();
            var model = new GeometryModel3D(mesh, material) { BackMaterial = material, Transform = offset };
            group.Children.Add(model);
            parts.Add(new PartView { Built = part, Model = model, Offset = offset, Diffuse = diffuse, BaseColor = color, Alpha = alpha });
        }
        modelVisual.Content = group;
        modelVisual.Transform = new RotateTransform3D(entranceRotation);
        viewport.Camera = camera;
        viewport.Children.Add(new ModelVisual3D { Content = headLight });
        viewport.Children.Add(modelVisual);
        Children.Add(viewport);

        labels = new LabelLayer(isPersian) { IsHitTestVisible = false };
        Children.Add(labels);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
        explodeText.Text = isPersian ? "باز کن" : "Explode";
        if (!spec.IsFromPicture) { buttons.Children.Add(MakeButton(explodeText, ToggleExploded)); }
        buttons.Children.Add(MakeButton(new TextBlock { Text = isPersian ? "بازنشانی" : "Reset" }, ResetView));
        var hint = new TextBlock
        {
            Text = spec.IsFromPicture ? (isPersian ? "بکش تا بچرخه" : "drag to rotate") : (isPersian ? "بکش تا بچرخه · روی قطعه کلیک کن" : "drag to rotate · click a part"),
            Foreground = new SolidColorBrush(WhiteboardInk.Gray),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        ApplyFont(hint, 14);
        buttons.Children.Add(hint);
        Children.Add(buttons);

        // Grabbing the model rotates it; it must not drag the whole card.
        Background = Brushes.Transparent;
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += (_, _) => isDragging = false;
        SizeChanged += (_, _) => UpdateCamera();
        animation.Tick += OnAnimationTick;
        Unloaded += (_, _) => animation.Stop();
        UpdateCamera();
        animation.Start();
    }

    private void ApplyFont(TextBlock text, double size)
    {
        text.FontFamily = isPersian ? Ui.PersianFont : WhiteboardInk.HandFont;
        text.FontSize = isPersian ? size * 0.82 : size;
        if (isPersian) { text.FlowDirection = FlowDirection.RightToLeft; }
    }

    private Border MakeButton(TextBlock text, Action action)
    {
        ApplyFont(text, 14);
        text.Foreground = new SolidColorBrush(WhiteboardInk.Ink);
        var button = new Border
        {
            Child = text,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 8, 0),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(WhiteboardInk.TitleBar),
            BorderBrush = new SolidColorBrush(Color.FromArgb(77, 43, 43, 43)),
            BorderThickness = new Thickness(0.8),
            Cursor = Cursors.Hand,
        };
        button.MouseLeftButtonDown += (_, eventArgs) => eventArgs.Handled = true;
        button.MouseLeftButtonUp += (_, eventArgs) => { eventArgs.Handled = true; action(); };
        return button;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        dragStart = dragLast = eventArgs.GetPosition(this);
        isDragging = true;
        didMove = false;
        CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs eventArgs)
    {
        if (!isDragging) { return; }
        var point = eventArgs.GetPosition(this);
        if (!didMove && (point - dragStart).Length < 4) { return; }
        didMove = true;
        yaw += (point.X - dragLast.X) * 0.01;
        pitch = Math.Clamp(pitch + (point.Y - dragLast.Y) * 0.01, -1.45, 1.45);
        dragLast = point;
        UpdateCamera();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs eventArgs)
    {
        if (!isDragging) { return; }
        isDragging = false;
        ReleaseMouseCapture();
        eventArgs.Handled = true;
        if (didMove) { return; }
        // A click, not a drag: select the part under the mouse.
        var position = eventArgs.GetPosition(viewport);
        string? hitPart = null;
        VisualTreeHelper.HitTest(viewport, null, result =>
        {
            if (result is RayMeshGeometry3DHitTestResult hit && parts.FirstOrDefault(part => ReferenceEquals(part.Model, hit.ModelHit)) is { } found)
            {
                hitPart = found.Built.Part.Id;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(position));
        Select(hitPart);
    }

    private void Select(string? id)
    {
        selectedPart = id == selectedPart ? null : id;
        foreach (var part in parts)
        {
            var isChosen = part.Built.Part.Id == selectedPart;
            if (part.Built.Part.Cutout is not null) { continue; }
            var color = part.BaseColor;
            byte Lift(byte value) => isChosen ? (byte)Math.Min(255, value + 50) : value;
            part.Diffuse.Brush = new SolidColorBrush(Color.FromArgb(part.Alpha, Lift(color.R), Lift(color.G), Lift(color.B)));
        }
        UpdateLabels();
    }

    private void ToggleExploded()
    {
        isExploded = !isExploded;
        explodeText.Text = isPersian ? (isExploded ? "جمع کن" : "باز کن") : (isExploded ? "Assemble" : "Explode");
        animation.Start();
    }

    private void ResetView()
    {
        yaw = startYaw;
        pitch = startPitch;
        if (isExploded) { ToggleExploded(); }
        selectedPart = "";
        Select("");
        UpdateCamera();
    }

    /// <summary>The one short turn on arrival and the explode motion; stops as soon as nothing moves.</summary>
    private void OnAnimationTick(object? sender, EventArgs eventArgs)
    {
        var isMoving = false;
        if (entranceAmount < 1)
        {
            entranceAmount = Math.Min(1, entranceAmount + 0.016);
            var eased = 1 - Math.Pow(1 - entranceAmount, 3);
            entranceRotation.Angle = -40 * (1 - eased);
            isMoving = entranceAmount < 1;
        }
        var target = isExploded ? 1.0 : 0.0;
        if (Math.Abs(explodeAmount - target) > 0.001)
        {
            explodeAmount += Math.Sign(target - explodeAmount) * Math.Min(Math.Abs(target - explodeAmount), 0.03);
            var eased = explodeAmount * explodeAmount * (3 - 2 * explodeAmount);
            foreach (var part in parts)
            {
                var direction = part.Built.ExplodeDirection;
                part.Offset.OffsetX = direction.X * 0.34 * eased;
                part.Offset.OffsetY = direction.Y * 0.34 * eased;
                part.Offset.OffsetZ = direction.Z * 0.34 * eased;
            }
            isMoving = true;
        }
        UpdateLabels();
        if (!isMoving) { animation.Stop(); }
    }

    private void UpdateCamera()
    {
        var position = new Vector3D(Math.Sin(-yaw) * Math.Cos(pitch) * CameraDistance, Math.Sin(pitch) * CameraDistance, Math.Cos(-yaw) * Math.Cos(pitch) * CameraDistance);
        camera.Position = (Point3D)position;
        camera.LookDirection = -position;
        var look = -position;
        look.Normalize();
        var right = Vector3D.CrossProduct(look, new Vector3D(0, 1, 0));
        right.Normalize();
        var up = Vector3D.CrossProduct(right, look);
        // The main light rides with the camera, up and to the left, so the side you see is lit.
        headLight.Direction = look - up * 0.5 + right * 0.35;
        UpdateLabels();
    }

    /// <summary>Works out where each labelled part is on screen.</summary>
    private void UpdateLabels()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) { return; }
        var position = camera.Position;
        var toCamera = new Vector3D(position.X, position.Y, position.Z);
        toCamera.Normalize();
        var forward = -toCamera;
        var right = Vector3D.CrossProduct(forward, new Vector3D(0, 1, 0));
        right.Normalize();
        var up = Vector3D.CrossProduct(right, forward);
        var focal = ActualWidth / 2 / Math.Tan(camera.FieldOfView * Math.PI / 360);
        var eased = explodeAmount * explodeAmount * (3 - 2 * explodeAmount);
        var angle = entranceRotation.Angle * Math.PI / 180;
        var callouts = new List<LabelLayer.Callout>();
        var texts = labelTexts.ToList();
        if (selectedPart is { Length: > 0 } selected && texts.All(item => item.Id != selected) && parts.FirstOrDefault(part => part.Built.Part.Id == selected) is { } selectedView)
        {
            texts.Add((selected, isPersian ? selectedView.Built.Part.Persian : selectedView.Built.Part.English));
        }
        foreach (var (id, text) in texts)
        {
            if (parts.FirstOrDefault(part => part.Built.Part.Id == id) is not { } part) { continue; }
            Vector3 anchor = part.Built.Anchor + part.Built.ExplodeDirection * (float)(0.34 * eased);
            var world = new Vector3D(anchor.X * Math.Cos(angle) + anchor.Z * Math.Sin(angle), anchor.Y, -anchor.X * Math.Sin(angle) + anchor.Z * Math.Cos(angle));
            var relative = world - new Vector3D(position.X, position.Y, position.Z);
            var depth = Vector3D.DotProduct(relative, forward);
            if (depth <= 0.01) { continue; }
            var screen = new Point(ActualWidth / 2 + Vector3D.DotProduct(relative, right) / depth * focal, ActualHeight / 2 - Vector3D.DotProduct(relative, up) / depth * focal);
            callouts.Add(new LabelLayer.Callout(id, text, screen, Vector3D.DotProduct(world, toCamera) < -0.2));
        }
        labels.Show(callouts, selectedPart);
    }

    /// <summary>Labels in the two margins, each with a line to its part. A part on the far side keeps a faint label.</summary>
    private sealed class LabelLayer : FrameworkElement
    {
        public sealed record Callout(string Id, string Text, Point Point, bool IsBehind);
        private List<Callout> callouts = new();
        private string? selected;
        private readonly bool isPersian;

        public LabelLayer(bool isPersian) => this.isPersian = isPersian;

        public void Show(List<Callout> newCallouts, string? newSelected)
        {
            callouts = newCallouts;
            selected = newSelected;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext context)
        {
            if (callouts.Count == 0) { return; }
            const double spacing = 23, top = 12;
            var bottom = ActualHeight - 34;
            var left = callouts.Where(item => item.Point.X < ActualWidth / 2).OrderBy(item => item.Point.Y).ToList();
            var right = callouts.Where(item => item.Point.X >= ActualWidth / 2).OrderBy(item => item.Point.Y).ToList();
            var maximum = Math.Max(1, (int)((bottom - top) / spacing));
            while (left.Count > maximum || left.Count > right.Count + 3) { right.Add(left[^1]); left.RemoveAt(left.Count - 1); }
            while (right.Count > maximum || right.Count > left.Count + 3) { left.Add(right[^1]); right.RemoveAt(right.Count - 1); }
            foreach (var (isLeft, unsorted) in new[] { (true, left), (false, right) })
            {
                var side = unsorted.OrderBy(item => item.Point.Y).ToList();
                var positions = side.Select(item => Math.Clamp(item.Point.Y, top, bottom)).ToList();
                for (var index = 1; index < positions.Count; index++) { positions[index] = Math.Max(positions[index], positions[index - 1] + spacing); }
                if (positions.Count > 0 && positions[^1] > bottom)
                {
                    positions[^1] = bottom;
                    for (var index = positions.Count - 2; index >= 0; index--) { positions[index] = Math.Min(positions[index], positions[index + 1] - spacing); }
                }
                for (var index = 0; index < side.Count; index++)
                {
                    var callout = side[index];
                    var isChosen = callout.Id == selected;
                    var textColor = isChosen ? Theme.Hex("#C24E3A") : WhiteboardInk.Ink;
                    var isTextPersian = SpokenLanguageDetector.ContainsPersian(callout.Text);
                    var size = callout.Text.Length > 16 ? 14.0 : 16.0;
                    var formatted = new FormattedText(callout.Text, CultureInfo.CurrentUICulture, isTextPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                        new Typeface(isTextPersian ? Ui.PersianFont : WhiteboardInk.HandFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                        isTextPersian ? size * 0.82 : size, new SolidColorBrush(textColor), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    var y = positions[index];
                    var edgeX = isLeft ? formatted.Width + 6 : ActualWidth - formatted.Width - 6;
                    context.PushOpacity(callout.IsBehind && !isChosen ? 0.4 : 1);
                    context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(153, 43, 43, 43)), 1), new Point(edgeX, y), callout.Point);
                    context.DrawEllipse(new SolidColorBrush(textColor), null, callout.Point, 2.5, 2.5);
                    var pillLeft = isLeft ? 0 : ActualWidth - formatted.Width - 6;
                    context.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(217, WhiteboardInk.Paper.R, WhiteboardInk.Paper.G, WhiteboardInk.Paper.B)), null,
                        new Rect(pillLeft, y - formatted.Height / 2, formatted.Width + 6, formatted.Height), 3, 3);
                    // Right-to-left text draws leftward from its origin.
                    var textLeft = pillLeft + 3;
                    context.DrawText(formatted, new Point(isTextPersian ? textLeft + formatted.Width : textLeft, y - formatted.Height / 2));
                    context.Pop();
                }
            }
        }
    }
}
