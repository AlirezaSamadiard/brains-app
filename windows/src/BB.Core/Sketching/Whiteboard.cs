using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BB.Agents;
using BB.Infra;
using BB.Speech;

namespace BB.Sketching;

public enum WhiteboardRowKind { Pair, Chain, Boxes, Flow, Note, Heading, Big, Split, Parts, Sketch, Diagram, Picture, Model, Steps, Cycle, Layers, Bars, Formula, Plot, Table }

public sealed record WhiteboardMark(double X, double Y, string Text);
public sealed record WhiteboardArrow(double X1, double Y1, double X2, double Y2, string Color, string Label);
public sealed record WhiteboardShape(IReadOnlyList<(double X, double Y)> Points, string Color, string Fill, bool IsClosed, bool IsSmooth = false, double Width = 1.8);
public sealed record WhiteboardBar(string Label, double Value, string ValueText);
public sealed record DiagramArrow((double X, double Y) From, (double X, double Y) To, string Color, (double X, double Y)? Control);
public sealed record DiagramPart(string Id, string English, string Persian, (double X, double Y) Anchor);

/// <summary>
/// A hand-drawn teaching picture from shared/diagrams.json (Mac: WhiteboardDiagram).
/// Every part has an exact anchor, so a label always points at the right thing.
/// </summary>
public sealed class WhiteboardDiagram
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Keywords { get; init; } = "";
    public double Height { get; init; } = 100;
    public IReadOnlyList<WhiteboardShape> Shapes { get; init; } = Array.Empty<WhiteboardShape>();
    public IReadOnlyList<DiagramArrow> Arrows { get; init; } = Array.Empty<DiagramArrow>();
    public IReadOnlyList<DiagramPart> Parts { get; init; } = Array.Empty<DiagramPart>();

    public static IReadOnlyDictionary<string, WhiteboardDiagram> Library { get; } = Load();

    /// <summary>The list given to the model, in the Mac's exact format.</summary>
    public static string CatalogForPrompt => string.Join("\n", Library.Values.OrderBy(diagram => diagram.Name, StringComparer.Ordinal)
        .Select(diagram => $"- {diagram.Name} ({diagram.Description}; {diagram.Keywords}): " + string.Join(", ", diagram.Parts.Select(part => part.Id))));

    /// <summary>The parts the model asked to label, matched by name; all of them if none match.</summary>
    public IReadOnlyList<DiagramPart> SelectParts(IReadOnlyList<string> labels)
    {
        var chosen = new List<DiagramPart>();
        foreach (var label in labels)
        {
            var match = Parts.FirstOrDefault(part => part.Id == label)
                ?? Parts.FirstOrDefault(part => part.Id.Contains(label) || label.Contains(part.Id) || part.English.ToLowerInvariant() == label);
            if (match is not null && !chosen.Contains(match)) { chosen.Add(match); }
        }
        return (chosen.Count > 0 ? chosen : Parts).Take(10).ToList();
    }

    private static IReadOnlyDictionary<string, WhiteboardDiagram> Load()
    {
        static double Number(JsonNode? node) => node is JsonValue value && double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;
        static (double X, double Y)? Point(JsonNode? node) => node is JsonArray { Count: >= 2 } pair ? (Number(pair[0]), Number(pair[1])) : null;
        var diagrams = new Dictionary<string, WhiteboardDiagram>();
        if (JsonNode.Parse(PromptLibrary.ReadResource("diagrams.json")) is not JsonObject root) { return diagrams; }
        foreach (var (name, node) in root)
        {
            if (node is not JsonObject value) { continue; }
            var shapes = (value["shapes"] as JsonArray)?.OfType<JsonObject>().Select(raw =>
            {
                var points = (raw["p"] as JsonArray)?.Select(Point).OfType<(double X, double Y)>().ToList() ?? new();
                return new WhiteboardShape(points, raw["color"]?.ToString() ?? "ink", raw["fill"]?.ToString() ?? "none",
                    raw["closed"]?.ToString() == "true", raw["smooth"]?.ToString() == "true", raw["w"] is null ? 1.8 : Number(raw["w"]));
            }).Where(shape => shape.Points.Count >= 2).ToList() ?? new();
            var arrows = (value["arrows"] as JsonArray)?.OfType<JsonObject>().Select(raw =>
                Point(raw["a"]) is { } from && Point(raw["b"]) is { } to ? new DiagramArrow(from, to, raw["color"]?.ToString() ?? "ink", Point(raw["c"])) : null)
                .OfType<DiagramArrow>().ToList() ?? new();
            var parts = (value["parts"] as JsonArray)?.OfType<JsonObject>().Select(raw =>
                raw["id"]?.ToString() is { } id && Point(raw["at"]) is { } anchor ? new DiagramPart(id, raw["en"]?.ToString() ?? id, raw["fa"]?.ToString() ?? id, anchor) : null)
                .OfType<DiagramPart>().ToList() ?? new();
            diagrams[name] = new WhiteboardDiagram
            {
                Name = name,
                Description = value["en"]?.ToString() ?? name,
                Keywords = value["keywords"]?.ToString() ?? "",
                Height = value["h"] is null ? 100 : Number(value["h"]),
                Shapes = shapes,
                Arrows = arrows,
                Parts = parts,
            };
        }
        return diagrams;
    }
}

/// <summary>
/// One row of a sketch (Mac: WhiteboardElement). The model says what to draw;
/// the card lays it out, so nothing ever overlaps.
/// </summary>
public sealed class WhiteboardRow
{
    public WhiteboardRowKind Kind { get; set; }
    public string Text { get; init; } = "";
    public string Left { get; init; } = "";
    public string Right { get; init; } = "";
    public string Label { get; init; } = "";
    public IReadOnlyList<string> Items { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> Colors { get; init; } = Array.Empty<string>();
    public string LeftTitle { get; init; } = "";
    public string RightTitle { get; init; } = "";
    public IReadOnlyList<string> LeftItems { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> RightItems { get; init; } = Array.Empty<string>();
    public IReadOnlyList<WhiteboardShape> Shapes { get; init; } = Array.Empty<WhiteboardShape>();
    public IReadOnlyList<WhiteboardMark> Marks { get; init; } = Array.Empty<WhiteboardMark>();
    public IReadOnlyList<WhiteboardArrow> Arrows { get; init; } = Array.Empty<WhiteboardArrow>();
    public IReadOnlyList<WhiteboardBar> Bars { get; init; } = Array.Empty<WhiteboardBar>();
    public string DiagramName { get; init; } = "";
    public IReadOnlyList<string> DiagramLabels { get; init; } = Array.Empty<string>();
    /// <summary>A picture: what it shows. Its labels are in Items.</summary>
    public string PictureSubject { get; init; } = "";
    public IReadOnlyList<string> PictureWords { get; init; } = Array.Empty<string>();
    public WhiteboardDrawing? Drawing { get; set; }
    /// <summary>The encoded file of a real photo.</summary>
    public byte[]? Photo { get; set; }
    /// <summary>They asked what it really looks like: a photo beats an icon.</summary>
    public bool WantsPhoto { get; init; }
    /// <summary>Nothing more is coming for this row.</summary>
    public bool IsDrawingFailed { get; set; }
    public WhiteboardModelSpec? ModelSpec { get; set; }
    /// <summary>A 3D model still being built from a real photo.</summary>
    public bool IsBuildingModel { get; set; }
    /// <summary>A formula's LaTeX (shown as readable plain math on Windows).</summary>
    public string Latex { get; init; } = "";
    /// <summary>A plot: the functions of x, the x range, which key points to mark.</summary>
    public IReadOnlyList<string> Functions { get; init; } = Array.Empty<string>();
    public double XLow { get; init; } = -10;
    public double XHigh { get; init; } = 10;
    public IReadOnlySet<string> PlotMarks { get; init; } = new HashSet<string>();
    /// <summary>A table: its header, then its rows.</summary>
    public IReadOnlyList<IReadOnlyList<string>> TableRows { get; init; } = Array.Empty<IReadOnlyList<string>>();

    /// <summary>A 3D model made from what the user pointed at.</summary>
    public static WhiteboardRow ForModel(WhiteboardModelSpec spec) => new() { Kind = WhiteboardRowKind.Model, ModelSpec = spec };
    /// <summary>Small pictures inside chain and box rows, one per item.</summary>
    public IReadOnlyList<WhiteboardDrawing?> ItemIcons { get; init; } = Array.Empty<WhiteboardDrawing?>();

    /// <summary>Height of this row on the card, in points (same as the Mac).</summary>
    public double RowHeight => Kind switch
    {
        WhiteboardRowKind.Pair => 46,
        WhiteboardRowKind.Chain => ItemIcons.Count == 0 ? 46 : 84,
        WhiteboardRowKind.Boxes => ItemIcons.Count == 0 ? 42 : 80,
        WhiteboardRowKind.Flow => 34,
        WhiteboardRowKind.Note => 24,
        WhiteboardRowKind.Heading => 30,
        WhiteboardRowKind.Big => 40,
        WhiteboardRowKind.Split => 34 + Math.Max(Math.Max(LeftItems.Count, RightItems.Count), 1) * 24,
        WhiteboardRowKind.Parts => Math.Max(3, (Items.Count + 1) / 2) * 40 + 10,
        WhiteboardRowKind.Diagram => 270,
        WhiteboardRowKind.Picture => 220,
        WhiteboardRowKind.Model => 330,
        WhiteboardRowKind.Steps => Items.Count * 32,
        WhiteboardRowKind.Cycle => 190,
        WhiteboardRowKind.Layers => Items.Count * 34,
        WhiteboardRowKind.Bars => Bars.Count * 30,
        WhiteboardRowKind.Formula => 56,
        WhiteboardRowKind.Plot => 230,
        WhiteboardRowKind.Table => TableRows.Count * 28 + 4,
        _ => 200,
    };

    public static WhiteboardRow? FromJson(JsonObject json)
    {
        var typeName = (json["t"] ?? json["type"])?.ToString().ToLowerInvariant();
        if (typeName is null || !Enum.TryParse<WhiteboardRowKind>(typeName, ignoreCase: true, out var kind)) { return null; }
        string Text(string key) => json[key] is JsonValue value ? value.ToString() : "";
        List<string> Strings(JsonNode? node) => node is JsonArray array ? array.Select(item => item?.ToString() ?? "").ToList() : new();
        static double Number(JsonNode? node) => node is JsonValue value && double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;
        static List<(double, double)> Points(JsonNode? node) => node is JsonArray array
            ? array.OfType<JsonArray>().Where(pair => pair.Count >= 2).Select(pair => (Number(pair[0]), Number(pair[1]))).ToList()
            : new();

        var colors = Strings(json["colors"]).Select(color => color.ToLowerInvariant()).ToList();
        if (json["color"] is JsonValue singleColor) { colors.Insert(0, singleColor.ToString().ToLowerInvariant()); }
        if (json["leftColor"] is JsonValue leftColor) { colors = new() { leftColor.ToString().ToLowerInvariant(), (json["rightColor"]?.ToString() ?? "red").ToLowerInvariant() }; }
        var leftSide = (json["leftSide"] ?? json["l"]) as JsonObject;
        var rightSide = (json["rightSide"] ?? json["r"]) as JsonObject;
        var shapes = (json["shapes"] as JsonArray)?.OfType<JsonObject>()
            .Select(shape => new WhiteboardShape(Points(shape["points"]), (shape["color"]?.ToString() ?? "ink").ToLowerInvariant(),
                (shape["fill"]?.ToString() ?? "none").ToLowerInvariant(), shape["closed"]?.ToString() == "true", shape["smooth"]?.ToString() == "true"))
            .Where(shape => shape.Points.Count >= 2).ToList() ?? new();
        var marks = (json["labels"] as JsonArray)?.OfType<JsonObject>()
            .Where(mark => mark["text"] is not null)
            .Select(mark => new WhiteboardMark(Number(mark["x"]), Number(mark["y"]), mark["text"]!.ToString())).ToList() ?? new();
        var arrows = (json["arrows"] as JsonArray)?.OfType<JsonObject>()
            .Select(arrow => new WhiteboardArrow(Number(arrow["x1"]), Number(arrow["y1"]), Number(arrow["x2"]), Number(arrow["y2"]),
                (arrow["color"]?.ToString() ?? "ink").ToLowerInvariant(), arrow["label"]?.ToString() ?? "")).ToList() ?? new();

        var bars = kind == WhiteboardRowKind.Bars
            ? (json["items"] as JsonArray)?.OfType<JsonObject>().Where(bar => bar["label"] is not null)
                .Select(bar => new WhiteboardBar(bar["label"]!.ToString(), Number(bar["value"]), bar["text"]?.ToString() ?? bar["value"]?.ToString() ?? "")).ToList() ?? new()
            : new List<WhiteboardBar>();
        var diagramName = kind == WhiteboardRowKind.Diagram ? Text("name").ToLowerInvariant().Replace(' ', '_') : "";
        // A diagram that isn't in the library still gets a picture.
        if (kind == WhiteboardRowKind.Diagram && !WhiteboardDiagram.Library.ContainsKey(diagramName)) { kind = WhiteboardRowKind.Picture; }
        var pictureSubject = "";
        WhiteboardDrawing? drawing = null;
        var pictureLabels = Strings(json["labels"]);
        if (kind == WhiteboardRowKind.Picture)
        {
            pictureSubject = Text("name").Length > 0 ? Text("name") : Text("text");
            var libraryName = pictureSubject.ToLowerInvariant().Replace(' ', '_');
            if (WhiteboardDiagram.Library.ContainsKey(libraryName))
            {
                kind = WhiteboardRowKind.Diagram;
                diagramName = libraryName;
            }
            else
            {
                drawing = WhiteboardIcons.Drawing(new[] { pictureSubject }.Concat(Strings(json["words"])));
                if (pictureSubject.Length == 0 && drawing is null) { return null; }
            }
        }
        WhiteboardModelSpec? modelSpec = null;
        var modelLabels = new List<string>();
        var isBuildingModel = false;
        if (kind == WhiteboardRowKind.Model)
        {
            modelLabels = pictureLabels;
            pictureSubject = Text("name");
            if (WhiteboardModelSpec.Find(pictureSubject) is { } fromLibrary) { modelSpec = fromLibrary; }
            else if (pictureSubject.Length == 0) { return null; }
            // Not in the library: it gets built from a real photo.
            else { isBuildingModel = true; }
        }
        // "\frac" written with one backslash arrives as a form feed and "rac": put the commands back.
        var latex = kind == WhiteboardRowKind.Formula ? (Text("latex").Length > 0 ? Text("latex") : Text("text")).Replace("\f", "\\f").Replace("\t", "\\t").Replace("\b", "\\b").Replace("\r", "\\r").Replace("\n", "\\n").Trim('$', ' ').Replace("\\[", "").Replace("\\]", "") : "";
        var functions = new List<string>();
        double xLow = -10, xHigh = 10;
        var plotMarks = new HashSet<string>();
        if (kind == WhiteboardRowKind.Plot)
        {
            functions = (json["fn"] is JsonValue single ? new List<string> { single.ToString() } : Strings(json["fn"])).Concat(Strings(json["functions"]))
                .Where(function => MathExpression.Parse(function) is not null).Take(3).ToList();
            if (json["x"] is JsonArray { Count: 2 } range && Number(range[1]) > Number(range[0])) { xLow = Number(range[0]); xHigh = Number(range[1]); }
            plotMarks = Strings(json["mark"]).Select(mark => mark.ToLowerInvariant()).ToHashSet();
            if (plotMarks.Count == 0) { plotMarks = new HashSet<string> { "roots", "min", "max" }; }
        }
        var tableRows = new List<IReadOnlyList<string>>();
        if (kind == WhiteboardRowKind.Table)
        {
            if (json["header"] is JsonArray header) { tableRows.Add(header.Take(5).Select(cell => cell?.ToString() ?? "").ToList()); }
            foreach (var tableRow in (json["rows"] as JsonArray)?.OfType<JsonArray>().Take(10) ?? Enumerable.Empty<JsonArray>()) { tableRows.Add(tableRow.Take(5).Select(cell => cell?.ToString() ?? "").ToList()); }
        }
        var itemNames = Strings(json["items"]);
        var itemIcons = new List<WhiteboardDrawing?>();
        if (kind is WhiteboardRowKind.Chain or WhiteboardRowKind.Boxes && json["icons"] is JsonArray iconNames)
        {
            itemIcons = iconNames.Take(itemNames.Count).Select(name => WhiteboardIcons.Drawing(new[] { name?.ToString() ?? "" })).ToList();
            if (itemIcons.All(icon => icon is null)) { itemIcons = new(); }
        }

        var row = new WhiteboardRow
        {
            Bars = bars,
            DiagramName = diagramName,
            DiagramLabels = kind == WhiteboardRowKind.Diagram ? pictureLabels.Select(label => label.ToLowerInvariant()).ToList() : modelLabels,
            PictureSubject = pictureSubject,
            PictureWords = Strings(json["words"]),
            WantsPhoto = json["real"]?.ToString() == "true",
            IsBuildingModel = isBuildingModel,
            Latex = latex,
            Functions = functions,
            XLow = xLow,
            XHigh = xHigh,
            PlotMarks = plotMarks,
            TableRows = tableRows,
            Drawing = drawing,
            ModelSpec = modelSpec,
            ItemIcons = itemIcons,
            Kind = kind,
            Text = Text("text").Length > 0 ? Text("text") : Text("name"),
            Left = Text("left"),
            Right = Text("right"),
            Label = Text("label"),
            Items = kind == WhiteboardRowKind.Bars ? Array.Empty<string>() : kind == WhiteboardRowKind.Picture ? pictureLabels : itemNames,
            Colors = colors,
            LeftTitle = leftSide?["title"]?.ToString() ?? "",
            RightTitle = rightSide?["title"]?.ToString() ?? "",
            LeftItems = Strings(leftSide?["items"]),
            RightItems = Strings(rightSide?["items"]),
            Shapes = shapes,
            Marks = marks,
            Arrows = arrows,
        };
        var isValid = kind switch
        {
            WhiteboardRowKind.Pair => row.Left.Length > 0 || row.Right.Length > 0,
            WhiteboardRowKind.Chain or WhiteboardRowKind.Boxes or WhiteboardRowKind.Flow or WhiteboardRowKind.Parts
                or WhiteboardRowKind.Steps or WhiteboardRowKind.Cycle or WhiteboardRowKind.Layers => row.Items.Count > 0,
            WhiteboardRowKind.Bars => row.Bars.Count > 0,
            WhiteboardRowKind.Diagram or WhiteboardRowKind.Picture or WhiteboardRowKind.Model => true,
            WhiteboardRowKind.Formula => row.Latex.Length > 0,
            WhiteboardRowKind.Plot => row.Functions.Count > 0,
            WhiteboardRowKind.Table => row.TableRows.Count >= 2,
            WhiteboardRowKind.Note or WhiteboardRowKind.Heading or WhiteboardRowKind.Big => row.Text.Length > 0,
            WhiteboardRowKind.Split => row.LeftItems.Count > 0 || row.RightItems.Count > 0,
            _ => row.Shapes.Count > 0 || row.Marks.Count > 0,
        };
        return isValid ? row : null;
    }
}

/// <summary>
/// Reads a sketch while it streams (Mac: WhiteboardStreamParser): the header
/// fields and every row whose JSON object is complete, so drawing starts long
/// before the model is done.
/// </summary>
public sealed class WhiteboardStreamParser
{
    public string WindowTitle { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string Subtitle { get; private set; } = "";
    public List<WhiteboardRow> Rows { get; } = new();
    public bool DeclinedToDraw { get; private set; }
    private int scannedCharacterCount;

    private static readonly Regex declinedPattern = new(@"""draw""\s*:\s*false", RegexOptions.Compiled);
    private static readonly Regex rowsKeyPattern = new(@"""(?:rows|elements)""\s*:\s*\[", RegexOptions.Compiled);

    public void Update(string text)
    {
        if (declinedPattern.IsMatch(text)) { DeclinedToDraw = true; return; }
        WindowTitle = StringField("window", text) ?? WindowTitle;
        Title = StringField("title", text) ?? Title;
        Subtitle = StringField("subtitle", text) ?? Subtitle;
        var rowsKey = rowsKeyPattern.Match(text);
        if (!rowsKey.Success) { return; }
        var arrayText = text[(rowsKey.Index + rowsKey.Length)..];
        var index = scannedCharacterCount;
        while (index < arrayText.Length)
        {
            var objectStart = arrayText.IndexOf('{', index);
            if (objectStart < 0) { return; }
            int depth = 0, objectEnd = -1;
            bool isInString = false, isEscaped = false;
            for (var position = objectStart; position < arrayText.Length; position++)
            {
                var character = arrayText[position];
                if (isInString)
                {
                    if (isEscaped) { isEscaped = false; }
                    else if (character == '\\') { isEscaped = true; }
                    else if (character == '"') { isInString = false; }
                    continue;
                }
                if (character == '"') { isInString = true; }
                else if (character == '{') { depth++; }
                else if (character == '}' && --depth == 0) { objectEnd = position; break; }
            }
            if (objectEnd < 0) { return; } // incomplete — wait for more text
            try
            {
                if (JsonNode.Parse(arrayText[objectStart..(objectEnd + 1)]) is JsonObject json && WhiteboardRow.FromJson(json) is { } row && Rows.Count < 10)
                {
                    Rows.Add(row);
                }
            }
            catch (Exception) { }
            index = objectEnd + 1;
            scannedCharacterCount = index;
        }
    }

    private static string? StringField(string name, string text)
    {
        var match = Regex.Match(text, $"\"{name}\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        return match.Success ? match.Groups[1].Value.Replace("\\\"", "\"") : null;
    }
}

/// <summary>
/// Real-time graphics (Mac: RealtimeGraphics): a second, parallel request for a
/// sketch of what Brains is explaining, streamed so each row can be drawn the
/// moment it arrives. Races the free models; a stuck queue gets a second wave
/// after 5 s.
/// </summary>
public sealed class SketchClient
{
    private static readonly Uri chatCompletionsUri = new("https://api.z.ai/api/paas/v4/chat/completions");
    private static readonly string[] modelIds = { "glm-4.7-flash", "glm-4.5-flash" };
    private static readonly HttpClient httpClient = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(90) };

    public static string SystemPrompt { get; } = PromptLibrary.ReadResource("whiteboard.txt")
        .Replace("{{DIAGRAMS}}", WhiteboardDiagram.CatalogForPrompt).Replace("{{MODELS}}", WhiteboardModelSpec.CatalogForPrompt);

    /// <summary>Asked for 3D, in english or persian.</summary>
    public static bool AsksFor3D(string question) => Regex.IsMatch(question.ToLowerInvariant(), @"\b3\s?-?\s?d\b|\bthree[\s-]?d\b|سه[\s\u200C]*بعد|[3۳][\s\u200C]*بعد");

    /// <summary>The request is about something on the screen, not a thing named out loud.</summary>
    public static bool PointsAtScreen(string question) => Regex.IsMatch(question.ToLowerInvariant(), @"\b(this|that|it|these|those|here|screen|logo|image|picture|photo)\b|این|اون|اینو|اونو|عکس|لوگو|تصویر|صفحه");

    private static readonly HashSet<string> ignoredWords = new() { "a", "an", "the", "me", "my", "i", "you", "can", "could", "please", "make", "show", "draw", "give", "build", "create", "want", "need", "to", "of", "in", "on", "for", "with", "and", "3d", "3", "d", "three", "model", "version", "picture", "photo", "image", "what", "does", "do", "really", "look", "looks", "like", "how", "is", "it", "real", "see", "let", "us", "some", "nice", "good", "little", "small", "rotate", "rotatable", "turn", "around" };

    /// <summary>A check on the AI: in an english question, the thing must be something they actually said. If it isn't, what they said wins.</summary>
    public static IReadOnlyList<string> CheckedSubjects(IReadOnlyList<string> subjects, string question)
    {
        if (SpokenLanguageDetector.ContainsPersian(question)) { return subjects; }
        static string[] Words(string text) => Regex.Split(text.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(word => word.Length > 0).ToArray();
        var spoken = Words(question);
        var isMentioned = subjects.Any(subject => Words(subject).Any(word => spoken.Any(said => said == word || said == word + "s" || said + "s" == word)));
        if (isMentioned) { return subjects; }
        var named = string.Join(" ", spoken.Where(word => !ignoredWords.Contains(word)));
        return named.Length == 0 ? subjects : new[] { named };
    }

    /// <summary>Asks the model that can see what the object is, just for the card's title.</summary>
    public static async Task<string?> NameObjectAsync(string apiKey, byte[] jpegData, bool isPersian, CancellationToken cancellationToken)
    {
        try
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(TimeSpan.FromSeconds(20));
            var body = new JsonObject
            {
                ["model"] = "glm-4.6v-flash",
                ["max_tokens"] = 40,
                ["temperature"] = 0.1,
                ["thinking"] = new JsonObject { ["type"] = "disabled" },
                ["messages"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = new JsonArray
                        {
                            new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpegData) } },
                            new JsonObject { ["type"] = "text", ["text"] = $"name this object in 1 to 4 words, in {(isPersian ? "persian" : "english")}. reply with only the name, no punctuation. if unsure, reply with nothing." },
                        },
                    },
                },
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, chatCompletionsUri) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var response = await httpClient.SendAsync(request, attempt.Token);
            var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(attempt.Token));
            var name = BBPrivacy.Scrub(payload?["choices"]?[0]?["message"]?["content"]?.ToString() ?? "").Trim();
            return name.Length == 0 || name.Length > 40 ? null : name;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) { return null; }
    }

    public static bool IsEnabled
    {
        get => Settings.Shared.GetBool("bbRealtimeGraphics", true);
        set => Settings.Shared.Set("bbRealtimeGraphics", value);
    }

    /// <summary>The user message for a sketch (same wording as the Mac).</summary>
    public static string UserMessage(string question, string? screenText, string? lastSketchSummary, string? previousQuestion, BBAgent agent = BBAgent.BB)
    {
        var isPersian = SpokenLanguageDetector.ContainsPersian(question);
        var message = "";
        if (agent != BBAgent.BB)
        {
            message = $"IMPORTANT: you are drawing for {BBAgentInfo.Details(agent).DisplayName}, whose only job is {JobSummary(agent)}. this question may be outside that job. if it is (for example biology or travel for an engineer), reply exactly {{\"draw\":false}} and nothing else.\n\n";
        }
        message += $"the user asked out loud: {question}";
        message += isPersian
            ? "\n\ncard language: persian. write the window, title, subtitle and every row and label in natural persian (فارسی), even if the screen is in english."
            : "\n\ncard language: english.";
        if (lastSketchSummary is not null)
        {
            message += $"\n\nthe card currently shows: {lastSketchSummary}. if this is a follow-up, draw the next, deeper picture that builds on it.";
        }
        if (previousQuestion is not null)
        {
            message += "\n\nearlier in this conversation they asked: " + (previousQuestion.Length > 300 ? previousQuestion[..300] : previousQuestion);
        }
        if (!string.IsNullOrEmpty(screenText))
        {
            message += "\n\nwhat's on their screen (text read on-device, positions on a 0-1000 grid):\n" + (screenText.Length > 3500 ? screenText[..3500] : screenText);
        }
        return message;
    }

    private static string JobSummary(BBAgent agent) => agent switch
    {
        BBAgent.Marketing => "marketing only — positioning, copy, social posts, ads, emails, campaigns and launch plans",
        BBAgent.Engineer => "software engineering only — writing, reviewing and debugging code, architecture and technical planning",
        BBAgent.Research => "research only — product, competitor, market and user research and analysis",
        _ => "",
    };

    /// <summary>True when a specialist's reply sends the user to another buddy.</summary>
    public static bool IsHandOff(string reply, BBAgent agent)
    {
        if (reply.Length >= 400) { return false; }
        return BBAgentInfo.All.Any(other => other != agent && other != BBAgent.BB && reply.Contains(BBAgentInfo.Details(other).DisplayName, StringComparison.OrdinalIgnoreCase))
            || reply.Contains("دکمه +") || reply.Contains("+ button", StringComparison.OrdinalIgnoreCase);
    }

    private const string LocatorPrompt = """
    you locate things in a screenshot. reply with ONLY a json array, no other text:
    [{"text":"name, 1-3 words","box":[x1,y1,x2,y2]}]
    box is the tight bounding box of that exact thing, on a 0-1000 grid of the whole image (0,0 top-left, 1000,1000 bottom-right). only include things you can clearly see, at most 8. look carefully at the image before answering. if you can't find something, leave it out. if the question is in persian, write the names in persian.
    """;

    /// <summary>
    /// Things the user asked to label or circle: a locate-only request to the
    /// model that can see, far more accurate than asking while it also chats.
    /// </summary>
    public static async Task<List<(string Text, double X1, double Y1, double X2, double Y2)>> LocateThingsAsync(string apiKey, string question, byte[] jpegData, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = "glm-4.6v-flash",
            ["max_tokens"] = 700,
            ["temperature"] = 0.1,
            ["thinking"] = new JsonObject { ["type"] = "disabled" },
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = LocatorPrompt },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpegData) } },
                        new JsonObject { ["type"] = "text", ["text"] = $"the user asked: {question}\nfind those things." },
                    },
                },
            },
        };
        var bodyText = body.ToJsonString();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                using var request = new HttpRequestMessage(HttpMethod.Post, chatCompletionsUri) { Content = new StringContent(bodyText, Encoding.UTF8, "application/json") };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using var response = await httpClient.SendAsync(request, timeout.Token);
                var responseText = await response.Content.ReadAsStringAsync(timeout.Token);
                if (JsonNode.Parse(responseText)?["choices"]?[0]?["message"]?["content"]?.ToString() is { } content) { return ParseLocatedThings(content); }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { }
            await Task.Delay(TimeSpan.FromSeconds(1.5 * (attempt + 1)), cancellationToken);
        }
        return new();
    }

    public static List<(string Text, double X1, double Y1, double X2, double Y2)> ParseLocatedThings(string text)
    {
        var found = new List<(string, double, double, double, double)>();
        var start = text.IndexOf('[');
        var end = text.LastIndexOf(']');
        if (start < 0 || end <= start) { return found; }
        try
        {
            if (JsonNode.Parse(text[start..(end + 1)]) is not JsonArray array) { return found; }
            foreach (var item in array.OfType<JsonObject>().Take(8))
            {
                if (item["text"]?.ToString() is not { } name || item["box"] is not JsonArray { Count: 4 } box) { continue; }
                var numbers = box.Select(value => double.TryParse(value?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : -1).ToArray();
                if (numbers[2] > numbers[0] && numbers[3] > numbers[1] && numbers[0] >= 0 && numbers[1] >= 0 && numbers[2] <= 1000 && numbers[3] <= 1000)
                {
                    found.Add((name, numbers[0], numbers[1], numbers[2], numbers[3]));
                }
            }
        }
        catch (Exception) { }
        return found;
    }

    /// <summary>Streams the fastest model's sketch; <paramref name="onText"/> gets the text so far.</summary>
    public static async Task StreamAsync(string apiKey, string userMessage, Action<string> onText, CancellationToken cancellationToken)
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = SystemPrompt },
            new JsonObject { ["role"] = "user", ["content"] = userMessage },
        };
        using var raceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var winner = -1;
        var attempts = new List<Task<bool>>();
        for (var wave = 0; wave < 2; wave++)
        {
            for (var modelIndex = 0; modelIndex < modelIds.Length; modelIndex++)
            {
                var attemptIndex = wave * modelIds.Length + modelIndex;
                var modelId = modelIds[modelIndex];
                var delay = wave == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(5);
                attempts.Add(Task.Run(async () =>
                {
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, raceCancellation.Token);
                        if (Volatile.Read(ref winner) != -1) { return false; }
                    }
                    return await StreamOneAsync(modelId, messages, apiKey,
                        () => Interlocked.CompareExchange(ref winner, attemptIndex, -1) is var previous && (previous == -1 || previous == attemptIndex),
                        onText, raceCancellation.Token);
                }, raceCancellation.Token));
            }
        }
        while (attempts.Count > 0)
        {
            var finished = await Task.WhenAny(attempts);
            attempts.Remove(finished);
            try
            {
                if (await finished)
                {
                    raceCancellation.Cancel();
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception) { }
        }
    }

    private static async Task<bool> StreamOneAsync(string modelId, JsonArray messages, string apiKey, Func<bool> claim, Action<string> onText, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = modelId,
            ["messages"] = messages.DeepClone(),
            ["max_tokens"] = 3500,
            ["temperature"] = 0.4,
            ["stream"] = true,
            ["thinking"] = new JsonObject { ["type"] = "disabled" },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, chatCompletionsUri)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        var accumulated = new StringBuilder();
        var hasClaimed = false;
        var lastDelivery = DateTime.MinValue;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) { continue; }
            var payload = line[5..].Trim();
            if (payload == "[DONE]") { break; }
            JsonNode? chunk;
            try { chunk = JsonNode.Parse(payload); } catch (Exception) { continue; }
            if (chunk?["choices"]?[0]?["delta"]?["content"]?.ToString() is not { Length: > 0 } text) { continue; }
            if (!hasClaimed)
            {
                hasClaimed = true;
                if (!claim()) { return false; }
            }
            accumulated.Append(text);
            // Only a finished row or a little time can change what's drawn; don't rebuild the text for every word.
            if (text.Contains('}') || (DateTime.UtcNow - lastDelivery).TotalMilliseconds > 150)
            {
                lastDelivery = DateTime.UtcNow;
                onText(accumulated.ToString());
            }
        }
        if (hasClaimed) { onText(accumulated.ToString()); }
        return hasClaimed;
    }
}
