using System.Text;
using System.Text.RegularExpressions;

namespace BB.Sketching;

/// <summary>
/// A math expression in x (Mac: MathExpression): + - * / ^, brackets, implicit
/// multiplication (2x, 3(x+1)), sin cos tan asin acos atan sqrt abs ln log exp, pi and e.
/// </summary>
public sealed class MathExpression
{
    private abstract record Node;
    private sealed record Number(double Value) : Node;
    private sealed record Variable : Node;
    private sealed record Negate(Node Operand) : Node;
    private sealed record Binary(char Op, Node Left, Node Right) : Node;
    private sealed record Function(string Name, Node Argument) : Node;

    private readonly Node root;
    private MathExpression(Node root) => this.root = root;

    public static MathExpression? Parse(string text)
    {
        var source = text.ToLowerInvariant().Replace("×", "*").Replace("·", "*").Replace("−", "-").Replace("π", "pi").Replace("√", "sqrt").Replace("**", "^");
        var equals = source.IndexOf('=');
        if (equals >= 0 && Regex.IsMatch(source[..equals].Trim(), @"^(y|f\(x\)|[a-z]\(x\))$")) { source = source[(equals + 1)..]; }
        if (Tokenize(source) is not { } tokens) { return null; }
        var position = 0;
        var node = ParseSum(tokens, ref position);
        return node is not null && position == tokens.Count ? new MathExpression(node) : null;
    }

    public double Value(double x) => Evaluate(root, x);

    private abstract record Token;
    private sealed record NumberToken(double Value) : Token;
    private sealed record NameToken(string Name) : Token;
    private sealed record SymbolToken(char Symbol) : Token;

    private static readonly string[] functionNames = { "asin", "acos", "atan", "sqrt", "sin", "cos", "tan", "abs", "exp", "log", "ln", "pi" };

    private static List<Token>? Tokenize(string text)
    {
        var tokens = new List<Token>();
        var index = 0;
        while (index < text.Length)
        {
            var c = text[index];
            if (char.IsWhiteSpace(c)) { index++; continue; }
            if (char.IsDigit(c) || c == '.')
            {
                var end = index;
                while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '.')) { end++; }
                if (!double.TryParse(text[index..end], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)) { return null; }
                tokens.Add(new NumberToken(value));
                index = end;
            }
            else if (char.IsLetter(c))
            {
                var end = index;
                while (end < text.Length && char.IsLetter(text[end])) { end++; }
                var word = text[index..end];
                while (word.Length > 0)
                {
                    if (functionNames.FirstOrDefault(name => word.StartsWith(name, StringComparison.Ordinal)) is { } name) { tokens.Add(new NameToken(name)); word = word[name.Length..]; }
                    else if (word[0] is 'x' or 'e') { tokens.Add(new NameToken(word[0].ToString())); word = word[1..]; }
                    else { return null; }
                }
                index = end;
            }
            else if ("+-*/^(),".Contains(c)) { tokens.Add(new SymbolToken(c)); index++; }
            else if (c is '[' or '{') { tokens.Add(new SymbolToken('(')); index++; }
            else if (c is ']' or '}') { tokens.Add(new SymbolToken(')')); index++; }
            else { return null; }
        }
        // Implicit multiplication: 2x, 2(x), x(x), )(, )x.
        var result = new List<Token>();
        foreach (var token in tokens)
        {
            if (result.Count > 0)
            {
                var last = result[^1];
                var lastEnds = last is NumberToken || last is NameToken { Name: "x" or "e" or "pi" } || last is SymbolToken { Symbol: ')' };
                var nextStarts = token is NumberToken || token is NameToken || token is SymbolToken { Symbol: '(' };
                if (lastEnds && nextStarts) { result.Add(new SymbolToken('*')); }
            }
            result.Add(token);
        }
        return result;
    }

    private static Node? ParseSum(List<Token> tokens, ref int position)
    {
        var left = ParseProduct(tokens, ref position);
        while (left is not null && position < tokens.Count && tokens[position] is SymbolToken { Symbol: '+' or '-' } op)
        {
            position++;
            if (ParseProduct(tokens, ref position) is not { } right) { return null; }
            left = new Binary(op.Symbol, left, right);
        }
        return left;
    }

    private static Node? ParseProduct(List<Token> tokens, ref int position)
    {
        var left = ParseUnary(tokens, ref position);
        while (left is not null && position < tokens.Count && tokens[position] is SymbolToken { Symbol: '*' or '/' } op)
        {
            position++;
            if (ParseUnary(tokens, ref position) is not { } right) { return null; }
            left = new Binary(op.Symbol, left, right);
        }
        return left;
    }

    private static Node? ParseUnary(List<Token> tokens, ref int position)
    {
        if (position < tokens.Count && tokens[position] is SymbolToken { Symbol: '-' or '+' } op)
        {
            position++;
            var operand = ParseUnary(tokens, ref position);
            return operand is null ? null : op.Symbol == '-' ? new Negate(operand) : operand;
        }
        return ParsePower(tokens, ref position);
    }

    private static Node? ParsePower(List<Token> tokens, ref int position)
    {
        var baseNode = ParseAtom(tokens, ref position);
        if (baseNode is not null && position < tokens.Count && tokens[position] is SymbolToken { Symbol: '^' })
        {
            position++;
            var exponent = ParseUnary(tokens, ref position);
            return exponent is null ? null : new Binary('^', baseNode, exponent);
        }
        return baseNode;
    }

    private static Node? ParseAtom(List<Token> tokens, ref int position)
    {
        if (position >= tokens.Count) { return null; }
        var token = tokens[position++];
        switch (token)
        {
            case NumberToken number: return new Number(number.Value);
            case NameToken { Name: "x" }: return new Variable();
            case NameToken { Name: "e" }: return new Number(Math.E);
            case NameToken { Name: "pi" }: return new Number(Math.PI);
            case NameToken function:
                var argument = ParseAtom(tokens, ref position);
                return argument is null ? null : new Function(function.Name, argument);
            case SymbolToken { Symbol: '(' }:
                var inner = ParseSum(tokens, ref position);
                if (inner is null || position >= tokens.Count || tokens[position] is not SymbolToken { Symbol: ')' }) { return null; }
                position++;
                return inner;
            default: return null;
        }
    }

    private static double Evaluate(Node node, double x) => node switch
    {
        Number number => number.Value,
        Variable => x,
        Negate negate => -Evaluate(negate.Operand, x),
        Binary { Op: '+' } b => Evaluate(b.Left, x) + Evaluate(b.Right, x),
        Binary { Op: '-' } b => Evaluate(b.Left, x) - Evaluate(b.Right, x),
        Binary { Op: '*' } b => Evaluate(b.Left, x) * Evaluate(b.Right, x),
        Binary { Op: '/' } b => Evaluate(b.Left, x) / Evaluate(b.Right, x),
        Binary b => Math.Pow(Evaluate(b.Left, x), Evaluate(b.Right, x)),
        Function f => f.Name switch
        {
            "sin" => Math.Sin(Evaluate(f.Argument, x)), "cos" => Math.Cos(Evaluate(f.Argument, x)), "tan" => Math.Tan(Evaluate(f.Argument, x)),
            "asin" => Math.Asin(Evaluate(f.Argument, x)), "acos" => Math.Acos(Evaluate(f.Argument, x)), "atan" => Math.Atan(Evaluate(f.Argument, x)),
            "sqrt" => Math.Sqrt(Evaluate(f.Argument, x)), "abs" => Math.Abs(Evaluate(f.Argument, x)), "exp" => Math.Exp(Evaluate(f.Argument, x)),
            "ln" => Math.Log(Evaluate(f.Argument, x)), "log" => Math.Log10(Evaluate(f.Argument, x)), _ => double.NaN,
        },
        _ => double.NaN,
    };
}

/// <summary>A function's curve and its key points, found numerically (Mac: PlotAnalysis).</summary>
public sealed class PlotAnalysis
{
    public sealed record KeyPoint(double X, double Y, string Kind);
    public IReadOnlyList<(double X, double Y)> Samples { get; }
    public double YLow { get; }
    public double YHigh { get; }
    public IReadOnlyList<KeyPoint> KeyPoints { get; }

    private PlotAnalysis(List<(double, double)> samples, double low, double high, List<KeyPoint> keyPoints)
    {
        Samples = samples; YLow = low; YHigh = high; KeyPoints = keyPoints;
    }

    public static PlotAnalysis? Analyze(MathExpression expression, double xLow, double xHigh, ISet<string> marks)
    {
        const int count = 400;
        var step = (xHigh - xLow) / count;
        var points = Enumerable.Range(0, count + 1).Select(index => { var x = xLow + index * step; return (X: x, Y: expression.Value(x)); }).ToList();
        var finite = points.Select(point => point.Y).Where(double.IsFinite).OrderBy(value => value).ToList();
        if (finite.Count <= 10) { return null; }
        double low = finite[finite.Count / 50], high = finite[finite.Count * 49 / 50];
        if (high - low < 1e-9) { low -= 1; high += 1; }
        var padding = (high - low) * 0.12;
        double F(double x) => expression.Value(x);
        double Slope(double x) => (F(x + 1e-6) - F(x - 1e-6)) / 2e-6;
        static double Refine(double a, double b, Func<double, double> f)
        {
            for (var i = 0; i < 60; i++) { var m = (a + b) / 2; if ((f(a) < 0) == (f(m) < 0)) { a = m; } else { b = m; } }
            return (a + b) / 2;
        }
        var found = new List<KeyPoint>();
        for (var index = 1; index < points.Count; index++)
        {
            var (x0, y0) = points[index - 1];
            var (x1, y1) = points[index];
            if (!double.IsFinite(y0) || !double.IsFinite(y1) || Math.Abs(y1 - y0) >= (high - low) * 2 + 1) { continue; }
            if (marks.Contains("roots") && ((y0 < 0) != (y1 < 0) || y1 == 0)) { found.Add(new KeyPoint(y1 == 0 ? x1 : Refine(x0, x1, F), 0, "root")); }
            if ((marks.Contains("min") || marks.Contains("max")) && index + 1 < points.Count)
            {
                double s0 = Slope(x0), s1 = Slope(x1);
                if ((s0 < 0) != (s1 < 0))
                {
                    var turn = Refine(x0, x1, Slope);
                    var isMinimum = s0 < 0;
                    if (marks.Contains(isMinimum ? "min" : "max")) { found.Add(new KeyPoint(turn, F(turn), isMinimum ? "min" : "max")); }
                }
            }
        }
        if (marks.Contains("y-intercept") && xLow <= 0 && 0 <= xHigh && double.IsFinite(F(0))) { found.Add(new KeyPoint(0, F(0), "y-intercept")); }
        var unique = new List<KeyPoint>();
        foreach (var point in found)
        {
            if (!unique.Any(other => Math.Abs(other.X - point.X) < step * 2 && other.Kind == point.Kind)) { unique.Add(point); }
        }
        return new PlotAnalysis(points, low - padding, high + padding, unique.Take(8).ToList());
    }

    public static string Format(double value)
    {
        var rounded = Math.Round(value * 1000) / 1000;
        return Math.Abs(rounded - Math.Round(rounded)) < 1e-9
            ? ((long)Math.Round(rounded)).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : rounded.ToString("G3", System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>LaTeX as readable plain text where it can't be typeset (Mac: LatexText): \frac{a}{b} → a/b, x^{2} → x².</summary>
public static class LatexText
{
    private static readonly Dictionary<char, char> superscripts = new() { ['0'] = '⁰', ['1'] = '¹', ['2'] = '²', ['3'] = '³', ['4'] = '⁴', ['5'] = '⁵', ['6'] = '⁶', ['7'] = '⁷', ['8'] = '⁸', ['9'] = '⁹', ['+'] = '⁺', ['-'] = '⁻', ['n'] = 'ⁿ', ['i'] = 'ⁱ', ['x'] = 'ˣ' };
    private static readonly Dictionary<char, char> subscripts = new() { ['0'] = '₀', ['1'] = '₁', ['2'] = '₂', ['3'] = '₃', ['4'] = '₄', ['5'] = '₅', ['6'] = '₆', ['7'] = '₇', ['8'] = '₈', ['9'] = '₉', ['+'] = '₊', ['-'] = '₋' };
    private static readonly (string Latex, string Symbol)[] symbols =
    {
        ("\\times", "×"), ("\\cdot", "·"), ("\\div", "÷"), ("\\pm", "±"), ("\\le", "≤"), ("\\leq", "≤"), ("\\ge", "≥"), ("\\geq", "≥"), ("\\neq", "≠"), ("\\ne", "≠"),
        ("\\approx", "≈"), ("\\infty", "∞"), ("\\pi", "π"), ("\\theta", "θ"), ("\\alpha", "α"), ("\\beta", "β"), ("\\gamma", "γ"), ("\\delta", "δ"), ("\\Delta", "Δ"),
        ("\\lambda", "λ"), ("\\mu", "μ"), ("\\sigma", "σ"), ("\\omega", "ω"), ("\\Omega", "Ω"), ("\\phi", "φ"), ("\\rightarrow", "→"), ("\\to", "→"), ("\\Rightarrow", "⇒"),
        ("\\implies", "⇒"), ("\\leftarrow", "←"), ("\\int", "∫"), ("\\sum", "∑"), ("\\degree", "°"), ("^\\circ", "°"), ("\\circ", "°"), ("\\quad", "  "), ("\\,", " "), ("\\;", " "),
        ("\\left", ""), ("\\right", ""), ("\\displaystyle", ""), ("\\ln", "ln"), ("\\log", "log"), ("\\sin", "sin"), ("\\cos", "cos"), ("\\tan", "tan"), ("\\%", "%"), ("\\in", "∈"),
    };

    public static string Plain(string text)
    {
        var result = Regex.Replace(text, @"\$\$|\\\[|\\\]|\\\(|\\\)", "");
        result = Regex.Replace(result, @"(?<!\\)\$", "");
        for (var pass = 0; pass < 3; pass++)
        {
            result = Regex.Replace(result, @"\\[dt]?frac\{([^{}]*)\}\{([^{}]*)\}", "($1)/($2)");
            result = Regex.Replace(result, @"\\sqrt\{([^{}]*)\}", "√($1)");
            result = Regex.Replace(result, @"\\(?:text|mathrm|mathbf|operatorname|boxed)\{([^{}]*)\}", "$1");
        }
        result = Regex.Replace(result, @"\((\w)\)/\((\w)\)", "$1/$2");
        foreach (var (latex, symbol) in symbols.OrderByDescending(pair => pair.Latex.Length)) { result = result.Replace(latex, symbol); }
        result = Scripts(result, '^', superscripts);
        result = Scripts(result, '_', subscripts);
        return Regex.Replace(result, @"\*\*(.+?)\*\*", "$1");
    }

    private static string Scripts(string text, char marker, Dictionary<char, char> table)
    {
        var output = new StringBuilder();
        var index = 0;
        while (index < text.Length)
        {
            if (text[index] != marker) { output.Append(text[index++]); continue; }
            var next = index + 1;
            string content = "";
            var end = next;
            if (next < text.Length && text[next] == '{')
            {
                var close = text.IndexOf('}', next);
                if (close > next) { content = text[(next + 1)..close]; end = close + 1; }
            }
            else if (next < text.Length) { content = text[next].ToString(); end = next + 1; }
            if (content.Length > 0 && content.All(table.ContainsKey)) { output.Append(string.Concat(content.Select(c => table[c]))); }
            else { output.Append(marker).Append(content.Length > 1 ? $"({content})" : content); }
            index = end;
        }
        return output.ToString();
    }
}
