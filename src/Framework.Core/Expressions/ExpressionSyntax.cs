namespace Framework.Expressions;

// Restricted expression language (RFC §9). No eval, Roslyn, SQL, or reflection:
// source text -> tokens -> AST -> evaluated by a small interpreter with an allowlisted set of functions.

public sealed class ExpressionException(string message, int position = -1) : Exception(message)
{
    public int Position { get; } = position;
}

public sealed record ExpressionLimits(int MaxLength = 500, int MaxDepth = 24, int MaxNodes = 200, int MaxSteps = 5_000)
{
    public static readonly ExpressionLimits Default = new();
}

public enum TokKind { Number, String, Ident, Op, LParen, RParen, LBracket, RBracket, Comma, End }

public readonly record struct Token(TokKind Kind, string Text, int Pos);

public static class Lexer
{
    private static readonly string[] Ops = ["==", "!=", ">=", "<=", "&&", "||", ">", "<", "!", "+", "-", "*", "/", "%"];

    public static List<Token> Tokenize(string src)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < src.Length)
        {
            var c = src[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (char.IsDigit(c))
            {
                var start = i;
                while (i < src.Length && (char.IsDigit(src[i]) || src[i] == '.' || src[i] == '_')) i++;
                tokens.Add(new Token(TokKind.Number, src[start..i].Replace("_", ""), start));
                continue;
            }

            if (c is '\'' or '"')
            {
                var start = i++;
                var sb = new System.Text.StringBuilder();
                while (i < src.Length && src[i] != c)
                {
                    if (src[i] == '\\' && i + 1 < src.Length) { sb.Append(src[i + 1]); i += 2; continue; }
                    sb.Append(src[i++]);
                }
                if (i >= src.Length) throw new ExpressionException("Unterminated string literal", start);
                i++;
                tokens.Add(new Token(TokKind.String, sb.ToString(), start));
                continue;
            }

            if (char.IsLetter(c) || c == '_' || c == '$')
            {
                var start = i;
                while (i < src.Length && (char.IsLetterOrDigit(src[i]) || src[i] is '_' or '.' or '$')) i++;
                var text = src[start..i];
                tokens.Add(text is "in" or "and" or "or" or "not"
                    ? new Token(TokKind.Op, text switch { "and" => "&&", "or" => "||", "not" => "!", _ => "in" }, start)
                    : new Token(TokKind.Ident, text, start));
                continue;
            }

            switch (c)
            {
                case '(': tokens.Add(new Token(TokKind.LParen, "(", i++)); continue;
                case ')': tokens.Add(new Token(TokKind.RParen, ")", i++)); continue;
                case '[': tokens.Add(new Token(TokKind.LBracket, "[", i++)); continue;
                case ']': tokens.Add(new Token(TokKind.RBracket, "]", i++)); continue;
                case ',': tokens.Add(new Token(TokKind.Comma, ",", i++)); continue;
            }

            var op = Ops.FirstOrDefault(o => string.CompareOrdinal(src, i, o, 0, o.Length) == 0);
            if (op is null) throw new ExpressionException($"Unrecognized character '{c}'", i);
            tokens.Add(new Token(TokKind.Op, op, i));
            i += op.Length;
        }
        tokens.Add(new Token(TokKind.End, "", src.Length));
        return tokens;
    }
}

public abstract record Node;
public sealed record Literal(object? Value) : Node;
public sealed record PathRef(string[] Segments) : Node { public string Path => string.Join('.', Segments); }
public sealed record Unary(string Op, Node Operand) : Node;
public sealed record Binary(string Op, Node Left, Node Right) : Node;
public sealed record Call(string Function, IReadOnlyList<Node> Args) : Node;
public sealed record ListLit(IReadOnlyList<Node> Items) : Node;

public sealed class ParsedExpression
{
    public const int LanguageVersion = 1;
    public required string Source { get; init; }
    public required Node Root { get; init; }
    /// <summary>Paths referenced by the expression, e.g. "total" or "items.amount".</summary>
    public required IReadOnlySet<string> Paths { get; init; }
    public IEnumerable<string> RootNames => Paths.Select(p => p.Split('.')[0]).Distinct();
}
