using System.Numerics;
using System.Text.Json.Nodes;
using BB.Agents;
using BB.Infra;

namespace BB.Sketching;

public sealed record ModelPart(string Id, string English, string Persian, string Color, bool IsShell, Vector3? Anchor, IReadOnlyList<JsonObject> Shapes)
{
    /// <summary>A model made from a real picture: its mesh and its skin.</summary>
    public ModelMesh? Mesh { get; init; }
    public ObjectCutout? Cutout { get; init; }
}

/// <summary>
/// A rotatable 3D model (Mac: WhiteboardModelSpec): from shared/models.json, or
/// built by the AI. The AI's copy is checked and capped, so a bad reply can't
/// make anything huge or broken.
/// </summary>
public sealed class WhiteboardModelSpec
{
    public string Name { get; private init; } = "";
    public string Description { get; private init; } = "";
    public string Keywords { get; private init; } = "";
    public float Yaw { get; private init; } = -25;
    public float Pitch { get; private init; } = 18;
    public IReadOnlyList<ModelPart> Parts { get; private init; } = Array.Empty<ModelPart>();

    public static IReadOnlyDictionary<string, WhiteboardModelSpec> Library { get; } = Load();

    /// <summary>One solid object from a real picture, with no parts to pull apart.</summary>
    public bool IsFromPicture => Parts.Count > 0 && Parts[0].Cutout is not null;

    public static WhiteboardModelSpec FromPicture(string name, string title, ObjectCutout cutout) => new()
    {
        Name = name,
        Description = title,
        Yaw = -16,
        Pitch = 6,
        Parts = new[] { new ModelPart("object", title, title, "white", false, null, Array.Empty<JsonObject>()) { Mesh = ReliefBuilder.Mesh(cutout), Cutout = cutout } },
    };

    /// <summary>The list given to the model, in the Mac's exact format.</summary>
    public static string CatalogForPrompt => string.Join("\n", Library.Values.OrderBy(spec => spec.Name, StringComparer.Ordinal)
        .Select(spec => $"- {spec.Name} ({spec.Description}; {spec.Keywords}): " + string.Join(", ", spec.Parts.Select(part => part.Id))));

    /// <summary>A library model by exact name, or by one of its keywords.</summary>
    public static WhiteboardModelSpec? Find(string rawName)
    {
        var name = rawName.Trim().ToLowerInvariant();
        if (Library.TryGetValue(name.Replace(' ', '_'), out var exact)) { return exact; }
        return Library.Values.OrderBy(spec => spec.Name, StringComparer.Ordinal)
            .FirstOrDefault(spec => spec.Keywords.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(name));
    }

    public static WhiteboardModelSpec? FromJson(string name, JsonObject json)
    {
        var parts = new List<ModelPart>();
        var shapeBudget = 400;
        foreach (var raw in (json["parts"] as JsonArray)?.OfType<JsonObject>().Take(24) ?? Enumerable.Empty<JsonObject>())
        {
            var label = raw["en"]?.ToString() ?? raw["label"]?.ToString() ?? raw["id"]?.ToString() ?? "";
            var shapes = (raw["shapes"] as JsonArray)?.OfType<JsonObject>().Where(shape => ModelMesh.KnownShapes.Contains(shape["s"]?.ToString() ?? "")).Take(shapeBudget).ToList() ?? new();
            shapeBudget -= shapes.Count;
            if (shapes.Count == 0) { continue; }
            Vector3? anchor = raw["at"] is JsonArray { Count: 3 } at ? new Vector3(ModelMesh.Number(at[0]), ModelMesh.Number(at[1]), ModelMesh.Number(at[2])) : null;
            parts.Add(new ModelPart((raw["id"]?.ToString() ?? label).ToLowerInvariant(), label, raw["fa"]?.ToString() ?? label,
                (raw["color"]?.ToString() ?? "gray").ToLowerInvariant(), raw["shell"]?.ToString() == "true", anchor, shapes));
        }
        if (parts.Count == 0) { return null; }
        return new WhiteboardModelSpec
        {
            Name = name,
            Description = json["en"]?.ToString() ?? name,
            Keywords = json["keywords"]?.ToString() ?? "",
            Yaw = json["yaw"] is null ? -25 : ModelMesh.Number(json["yaw"]),
            Pitch = json["pitch"] is null ? 18 : ModelMesh.Number(json["pitch"]),
            Parts = parts,
        };
    }

    /// <summary>The parts to label: those asked for, or all of them.</summary>
    public IReadOnlyList<ModelPart> SelectedParts(IReadOnlyList<string> labels)
    {
        var chosen = new List<ModelPart>();
        foreach (var label in labels.Select(label => label.ToLowerInvariant()))
        {
            var match = Parts.FirstOrDefault(part => part.Id == label)
                ?? Parts.FirstOrDefault(part => part.Id.Contains(label) || label.Contains(part.Id) || part.English.ToLowerInvariant() == label);
            if (match is not null && !chosen.Contains(match)) { chosen.Add(match); }
        }
        return (chosen.Count > 0 ? chosen : Parts).Take(10).ToList();
    }

    private static IReadOnlyDictionary<string, WhiteboardModelSpec> Load()
    {
        var models = new Dictionary<string, WhiteboardModelSpec>();
        if (JsonNode.Parse(PromptLibrary.ReadResource("models.json")) is not JsonObject root) { return models; }
        foreach (var (name, node) in root)
        {
            if (node is JsonObject value && FromJson(name, value) is { } spec) { models[name] = spec; }
        }
        return models;
    }
}

/// <summary>
/// Turns the simple shapes into triangles. Same code as the Mac's WhiteboardMesh,
/// checked by a test against numbers exported from the Mac.
/// </summary>
public sealed class ModelMesh
{
    public static readonly HashSet<string> KnownShapes = new() { "sphere", "box", "cylinder", "torus", "tube", "lathe", "extrude" };
    public List<Vector3> Positions { get; } = new();
    public List<Vector3> Normals { get; } = new();
    public List<int> Indices { get; } = new();
    public List<Vector2> Uvs { get; } = new();

    /// <summary>Normals for a mesh built from triangles, averaged at shared corners.</summary>
    public void ComputeSmoothNormals()
    {
        var totals = new Vector3[Positions.Count];
        for (var triangle = 0; triangle + 2 < Indices.Count; triangle += 3)
        {
            int a = Indices[triangle], b = Indices[triangle + 1], c = Indices[triangle + 2];
            var face = Vector3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]);
            totals[a] += face; totals[b] += face; totals[c] += face;
        }
        for (var index = 0; index < totals.Length; index++)
        {
            Normals[index] = totals[index].Length() > 0.0000001f ? Vector3.Normalize(totals[index]) : Vector3.UnitZ;
        }
    }

    public static float Number(JsonNode? node) => node is JsonValue value && float.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;
    private static float NumberOr(JsonNode? node, float fallback) => node is null ? fallback : Number(node);
    private static float ClampSize(float value) => Math.Max(0.0005f, Math.Min(1000f, Math.Abs(value)));
    private static float[] Floats(JsonNode? node) => node is JsonArray array ? array.Select(Number).ToArray() : Array.Empty<float>();
    private static List<float[]> Rows(JsonNode? node, int size) => node is JsonArray array ? array.OfType<JsonArray>().Where(row => row.Count == size).Select(row => row.Select(Number).ToArray()).ToList() : new();

    public void Add(JsonObject shape)
    {
        var piece = new ModelMesh();
        switch (shape["s"]?.ToString())
        {
            case "sphere": piece.AddSphere(ClampSize(NumberOr(shape["r"], 1))); break;
            case "box":
                var size = Floats(shape["size"]);
                if (size.Length != 3) { return; }
                piece.AddBox(new Vector3(ClampSize(size[0]), ClampSize(size[1]), ClampSize(size[2])), Number(shape["round"]));
                break;
            case "cylinder":
                var radius = ClampSize(NumberOr(shape["r"], 1));
                piece.AddCylinder(radius, Math.Abs(NumberOr(shape["r2"], radius)), ClampSize(NumberOr(shape["h"], 1)));
                break;
            case "torus": piece.AddTorus(ClampSize(NumberOr(shape["r"], 1)), ClampSize(NumberOr(shape["tube"], 0.1f))); break;
            case "tube":
                var points = Rows(shape["points"], 3).Take(64).Select(p => new Vector3(p[0], p[1], p[2])).ToList();
                if (points.Count < 2) { return; }
                piece.AddTube(points, ClampSize(NumberOr(shape["r"], 0.1f)));
                break;
            case "lathe":
                var profile = Rows(shape["profile"], 2).Take(64).Select(p => new Vector2(p[0], p[1])).ToList();
                if (profile.Count < 2) { return; }
                piece.AddLathe(profile, NumberOr(shape["sweep"], 360));
                break;
            case "extrude":
                var outline = Rows(shape["outline"], 2).Take(64).Select(p => new Vector2(p[0], p[1])).ToList();
                if (outline.Count < 3) { return; }
                piece.AddExtrusion(outline, ClampSize(NumberOr(shape["depth"], 0.2f)));
                break;
            default: return;
        }
        var scale = Floats(shape["scale"]);
        var rotation = Floats(shape["rot"]);
        var offset = Floats(shape["p"]);
        piece.Transform(scale.Length == 3 ? new Vector3(scale[0], scale[1], scale[2]) : Vector3.One,
            rotation.Length == 3 ? new Vector3(rotation[0], rotation[1], rotation[2]) : Vector3.Zero,
            offset.Length == 3 ? new Vector3(offset[0], offset[1], offset[2]) : Vector3.Zero);
        Append(piece);
    }

    private void Append(ModelMesh other)
    {
        var start = Positions.Count;
        Positions.AddRange(other.Positions);
        Normals.AddRange(other.Normals);
        Indices.AddRange(other.Indices.Select(index => index + start));
    }

    private void Transform(Vector3 scale, Vector3 rotationDegrees, Vector3 offset)
    {
        var radians = rotationDegrees * MathF.PI / 180;
        Vector3 Rotate(Vector3 v)
        {
            var (cx, sx) = (MathF.Cos(radians.X), MathF.Sin(radians.X));
            v = new Vector3(v.X, cx * v.Y - sx * v.Z, sx * v.Y + cx * v.Z);
            var (cy, sy) = (MathF.Cos(radians.Y), MathF.Sin(radians.Y));
            v = new Vector3(cy * v.X + sy * v.Z, v.Y, -sy * v.X + cy * v.Z);
            var (cz, sz) = (MathF.Cos(radians.Z), MathF.Sin(radians.Z));
            return new Vector3(cz * v.X - sz * v.Y, sz * v.X + cz * v.Y, v.Z);
        }
        for (var index = 0; index < Positions.Count; index++)
        {
            Positions[index] = Rotate(Positions[index] * scale) + offset;
            Normals[index] = Vector3.Normalize(Rotate(Normals[index] / scale));
        }
    }

    private void AddGrid(int rows, int columns, Func<int, int, (Vector3 Position, Vector3 Normal)> vertex)
    {
        var start = Positions.Count;
        for (var row = 0; row <= rows; row++)
        {
            for (var column = 0; column <= columns; column++)
            {
                var (position, normal) = vertex(row, column);
                Positions.Add(position);
                Normals.Add(normal);
            }
        }
        var stride = columns + 1;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var a = start + row * stride + column;
                int b = a + 1, c = a + stride, d = c + 1;
                Indices.AddRange(new[] { a, c, b, b, c, d });
            }
        }
    }

    private void AddSphere(float radius) => AddGrid(16, 28, (row, column) =>
    {
        float theta = row / 16f * MathF.PI, phi = column / 28f * 2 * MathF.PI;
        var normal = new Vector3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Cos(theta), MathF.Sin(theta) * MathF.Sin(phi));
        return (normal * radius, normal);
    });

    private void AddBox(Vector3 size, float round)
    {
        var half = size / 2;
        var corner = Math.Max(0, Math.Min(round, Math.Min(half.X, Math.Min(half.Y, half.Z))));
        (Vector3 N, Vector3 U, Vector3 V)[] axes =
        {
            (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX), (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
            (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX),
        };
        float[] Stops(float extent)
        {
            if (corner <= 0) { return new[] { -extent, extent }; }
            float[] edge = { 0, 0.35f, 0.7f, 1 };
            return edge.Select(t => -extent + corner * t).Concat(edge.Reverse().Select(t => extent - corner * t)).ToArray();
        }
        foreach (var (normal, u, v) in axes)
        {
            float uExtent = Vector3.Dot(Vector3.Abs(u), half), vExtent = Vector3.Dot(Vector3.Abs(v), half), nExtent = Vector3.Dot(Vector3.Abs(normal), half);
            float[] uStops = Stops(uExtent), vStops = Stops(vExtent);
            AddGrid(uStops.Length - 1, vStops.Length - 1, (row, column) =>
            {
                var point = u * uStops[row] + v * vStops[column] + normal * nExtent;
                if (corner <= 0) { return (point, normal); }
                var inner = Vector3.Clamp(point, -(half - new Vector3(corner)), half - new Vector3(corner));
                var direction = Vector3.Normalize(point - inner);
                return (inner + direction * corner, direction);
            });
        }
    }

    private void AddDisc(Vector3 center, float radius, Vector3 normal, int segments = 36)
    {
        var start = Positions.Count;
        Positions.Add(center);
        Normals.Add(normal);
        for (var index = 0; index <= segments; index++)
        {
            var angle = index / (float)segments * 2 * MathF.PI;
            Positions.Add(center + new Vector3(MathF.Cos(angle) * radius, 0, MathF.Sin(angle) * radius));
            Normals.Add(normal);
        }
        for (var index = 0; index < segments; index++) { Indices.AddRange(new[] { start, start + 1 + index, start + 2 + index }); }
    }

    private void AddCylinder(float bottomRadius, float topRadius, float height)
    {
        var half = height / 2;
        var slope = (bottomRadius - topRadius) / Math.Max(height, 0.0001f);
        AddGrid(1, 36, (row, column) =>
        {
            var angle = column / 36f * 2 * MathF.PI;
            var radius = row == 0 ? topRadius : bottomRadius;
            var y = row == 0 ? half : -half;
            return (new Vector3(MathF.Cos(angle) * radius, y, MathF.Sin(angle) * radius), Vector3.Normalize(new Vector3(MathF.Cos(angle), slope, MathF.Sin(angle))));
        });
        AddDisc(new Vector3(0, half, 0), topRadius, Vector3.UnitY);
        AddDisc(new Vector3(0, -half, 0), bottomRadius, -Vector3.UnitY);
    }

    private void AddTorus(float radius, float tube) => AddGrid(72, 12, (row, column) =>
    {
        float around = row / 72f * 2 * MathF.PI, across = column / 12f * 2 * MathF.PI;
        var ringCenter = new Vector3(MathF.Cos(around), 0, MathF.Sin(around));
        var normal = ringCenter * MathF.Cos(across) + new Vector3(0, MathF.Sin(across), 0);
        return (ringCenter * radius + normal * tube, normal);
    });

    /// <summary>A round pipe through the points, smoothed into a curve.</summary>
    private void AddTube(List<Vector3> points, float radius)
    {
        var path = new List<Vector3>();
        var count = points.Count;
        if (count == 2) { path.AddRange(points); }
        else
        {
            for (var index = 0; index < count - 1; index++)
            {
                Vector3 p0 = points[Math.Max(index - 1, 0)], p1 = points[index], p2 = points[index + 1], p3 = points[Math.Min(index + 2, count - 1)];
                for (var step = 0; step < 8; step++)
                {
                    float t = step / 8f, t2 = t * t, t3 = t2 * t;
                    var a = 2 * p1 + (p2 - p0) * t;
                    var b = (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2;
                    var c = (3 * p1 - p0 - 3 * p2 + p3) * t3;
                    path.Add((a + b + c) * 0.5f);
                }
            }
            path.Add(points[count - 1]);
        }
        var tangent = Vector3.Normalize(path[1] - path[0]);
        var side = Vector3.Normalize(Vector3.Cross(tangent, Math.Abs(tangent.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var frames = new List<(Vector3, Vector3)>();
        for (var index = 0; index < path.Count; index++)
        {
            var next = index + 1 < path.Count ? path[index + 1] : path[index];
            var previous = index > 0 ? path[index - 1] : path[index];
            var direction = next - previous;
            if (direction.Length() > 0.00001f) { tangent = Vector3.Normalize(direction); }
            side = Vector3.Normalize(side - tangent * Vector3.Dot(side, tangent));
            frames.Add((side, Vector3.Cross(tangent, side)));
        }
        AddGrid(path.Count - 1, 14, (row, column) =>
        {
            var angle = column / 14f * 2 * MathF.PI;
            var normal = frames[row].Item1 * MathF.Cos(angle) + frames[row].Item2 * MathF.Sin(angle);
            return (path[row] + normal * radius, normal);
        });
        foreach (var end in new[] { path[0], path[^1] })
        {
            var cap = new ModelMesh();
            cap.AddSphere(radius);
            for (var index = 0; index < cap.Positions.Count; index++) { cap.Positions[index] += end; }
            Append(cap);
        }
    }

    /// <summary>A profile of (radius, height) spun around the vertical axis.</summary>
    private void AddLathe(List<Vector2> profile, float sweepDegrees)
    {
        var sweep = Math.Max(1, Math.Min(360, sweepDegrees)) * MathF.PI / 180;
        var columns = Math.Max(6, (int)(44 * sweep / (2 * MathF.PI)));
        AddGrid(profile.Count - 1, columns, (row, column) =>
        {
            var angle = column / (float)columns * sweep;
            Vector2 previous = profile[Math.Max(row - 1, 0)], next = profile[Math.Min(row + 1, profile.Count - 1)];
            var along = next - previous;
            var normal2D = along.Length() > 0.00001f ? Vector2.Normalize(new Vector2(along.Y, -along.X)) : Vector2.UnitX;
            var point = profile[row];
            return (new Vector3(MathF.Cos(angle) * point.X, point.Y, MathF.Sin(angle) * point.X),
                new Vector3(MathF.Cos(angle) * normal2D.X, normal2D.Y, MathF.Sin(angle) * normal2D.X));
        });
    }

    private void AddExtrusion(List<Vector2> outline, float depth)
    {
        var polygon = outline.ToList();
        float area = 0;
        for (var index = 0; index < polygon.Count; index++)
        {
            Vector2 a = polygon[index], b = polygon[(index + 1) % polygon.Count];
            area += a.X * b.Y - b.X * a.Y;
        }
        if (area < 0) { polygon.Reverse(); }
        var half = depth / 2;
        var triangles = Triangulate(polygon);
        foreach (var (z, normal, flips) in new[] { (half, Vector3.UnitZ, false), (-half, -Vector3.UnitZ, true) })
        {
            var start = Positions.Count;
            foreach (var point in polygon)
            {
                Positions.Add(new Vector3(point.X, point.Y, z));
                Normals.Add(normal);
            }
            foreach (var (a, b, c) in triangles)
            {
                Indices.AddRange(flips ? new[] { start + a, start + c, start + b } : new[] { start + a, start + b, start + c });
            }
        }
        for (var index = 0; index < polygon.Count; index++)
        {
            Vector2 a = polygon[index], b = polygon[(index + 1) % polygon.Count];
            var edge = b - a;
            if (edge.Length() <= 0.00001f) { continue; }
            var normal = Vector3.Normalize(new Vector3(edge.Y, -edge.X, 0));
            var start = Positions.Count;
            Positions.AddRange(new[] { new Vector3(a.X, a.Y, half), new Vector3(b.X, b.Y, half), new Vector3(a.X, a.Y, -half), new Vector3(b.X, b.Y, -half) });
            Normals.AddRange(new[] { normal, normal, normal, normal });
            Indices.AddRange(new[] { start, start + 2, start + 1, start + 1, start + 2, start + 3 });
        }
    }

    /// <summary>Ear clipping; the outlines are small and counter-clockwise.</summary>
    private static List<(int, int, int)> Triangulate(List<Vector2> polygon)
    {
        var remaining = Enumerable.Range(0, polygon.Count).ToList();
        var triangles = new List<(int, int, int)>();
        static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        var guardCount = polygon.Count * polygon.Count;
        while (remaining.Count > 3 && guardCount-- > 0)
        {
            var clipped = false;
            for (var position = 0; position < remaining.Count; position++)
            {
                int previous = remaining[(position + remaining.Count - 1) % remaining.Count], current = remaining[position], next = remaining[(position + 1) % remaining.Count];
                Vector2 a = polygon[previous], b = polygon[current], c = polygon[next];
                if (Cross(a, b, c) <= 0) { continue; }
                var containsOther = remaining.Any(index => index != previous && index != current && index != next
                    && Cross(a, b, polygon[index]) >= 0 && Cross(b, c, polygon[index]) >= 0 && Cross(c, a, polygon[index]) >= 0);
                if (containsOther) { continue; }
                triangles.Add((previous, current, next));
                remaining.RemoveAt(position);
                clipped = true;
                break;
            }
            if (!clipped) { break; }
        }
        for (var index = 1; index + 1 < remaining.Count; index++) { triangles.Add((remaining[0], remaining[index], remaining[index + 1])); }
        return triangles;
    }
}

/// <summary>A model turned into meshes, scaled to fit a sphere of radius 1 at the origin.</summary>
public sealed class BuiltModel
{
    public sealed record BuiltPart(ModelPart Part, ModelMesh Mesh, Vector3 Anchor, Vector3 ExplodeDirection);
    public IReadOnlyList<BuiltPart> Parts { get; private init; } = Array.Empty<BuiltPart>();

    public static BuiltModel Build(WhiteboardModelSpec spec)
    {
        var meshes = new List<(ModelPart Part, ModelMesh Mesh)>();
        foreach (var part in spec.Parts)
        {
            var mesh = part.Mesh ?? new ModelMesh();
            foreach (var shape in part.Shapes) { mesh.Add(shape); }
            if (mesh.Positions.Count > 0) { meshes.Add((part, mesh)); }
        }
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var position in meshes.SelectMany(item => item.Mesh.Positions))
        {
            minimum = Vector3.Min(minimum, position);
            maximum = Vector3.Max(maximum, position);
        }
        var center = (minimum + maximum) / 2;
        var scale = 1 / Math.Max((maximum - minimum).Length() / 2, 0.0001f);
        var built = new List<BuiltPart>();
        foreach (var (part, mesh) in meshes)
        {
            for (var index = 0; index < mesh.Positions.Count; index++) { mesh.Positions[index] = (mesh.Positions[index] - center) * scale; }
            var centroid = mesh.Positions.Aggregate(Vector3.Zero, (sum, position) => sum + position) / mesh.Positions.Count;
            var anchor = part.Anchor is { } given ? (given - center) * scale : centroid;
            var length = centroid.Length();
            built.Add(new BuiltPart(part, mesh, anchor, length > 0.02f ? centroid / length : Vector3.Zero));
        }
        return new BuiltModel { Parts = built };
    }
}
