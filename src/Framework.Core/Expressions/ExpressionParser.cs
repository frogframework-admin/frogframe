using System.Globalization;

namespace Framework.Expressions;

public sealed class ExpressionParser
{
    private readonly FunctionRegistry _functions;
    private readonly ExpressionLimits _limits;
    private List<Token> _t = [];
    private int _p, _nodes;
    private readonly HashSet<string> _paths = new(StringComparer.Ordinal);

    public ExpressionParser(FunctionRegistry functions, ExpressionLimits? limits = null)
    {
        _functions = functions;
        _limits = limits ?? ExpressionLimits.Default;
    }

    public ParsedExpression Parse(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new ExpressionException("Expression is empty");
        if (source.Length > _limits.MaxLength) throw new ExpressionException($"Expression exceeds {_limits.MaxLength} characters");
        _t = Lexer.Tokenize(source); _p = 0; _nodes = 0; _paths.Clear();
        var root = Or(0);
        if (Peek.Kind != TokKind.End) throw new ExpressionException($"Unexpected token '{Peek.Text}'", Peek.Pos);
        return new ParsedExpression { Source = source, Root = root, Paths = new HashSet<string>(_paths) };
    }

    private Token Peek => _t[_p];
    private Token Next() => _t[_p++];
    private bool IsOp(string op) => Peek.Kind == TokKind.Op && Peek.Text == op;

    private T Track<T>(T node, int depth) where T : Node
    {
        if (++_nodes > _limits.MaxNodes) throw new ExpressionException($"Expression exceeds {_limits.MaxNodes} nodes");
        if (depth > _limits.MaxDepth) throw new ExpressionException($"Expression depth exceeds {_limits.MaxDepth}");
        return node;
    }

    private Node Or(int d) { var l = And(d + 1); while (IsOp("||")) { Next(); l = Track(new Binary("||", l, And(d + 1)), d); } return l; }
    private Node And(int d) { var l = Eq(d + 1); while (IsOp("&&")) { Next(); l = Track(new Binary("&&", l, Eq(d + 1)), d); } return l; }
    private Node Eq(int d) { var l = Cmp(d + 1); while (IsOp("==") || IsOp("!=")) { var o = Next().Text; l = Track(new Binary(o, l, Cmp(d + 1)), d); } return l; }
    private Node Cmp(int d)
    {
        var l = Add(d + 1);
        while (IsOp("<") || IsOp("<=") || IsOp(">") || IsOp(">=") || IsOp("in"))
        { var o = Next().Text; l = Track(new Binary(o, l, Add(d + 1)), d); }
        return l;
    }
    private Node Add(int d) { var l = Mul(d + 1); while (IsOp("+") || IsOp("-")) { var o = Next().Text; l = Track(new Binary(o, l, Mul(d + 1)), d); } return l; }
    private Node Mul(int d) { var l = Un(d + 1); while (IsOp("*") || IsOp("/") || IsOp("%")) { var o = Next().Text; l = Track(new Binary(o, l, Un(d + 1)), d); } return l; }
    private Node Un(int d)
    {
        if (IsOp("!") || IsOp("-")) { var o = Next().Text; return Track(new Unary(o, Un(d + 1)), d); }
        return Primary(d + 1);
    }

    private Node Primary(int d)
    {
        var tok = Next();
        switch (tok.Kind)
        {
            case TokKind.Number:
                if (!decimal.TryParse(tok.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var num))
                    throw new ExpressionException($"Invalid number '{tok.Text}'", tok.Pos);
                return Track(new Literal(num), d);
            case TokKind.String:
                return Track(new Literal(tok.Text), d);
            case TokKind.LParen:
                var inner = Or(d + 1);
                Expect(TokKind.RParen, ")");
                return inner;
            case TokKind.LBracket:
                var items = new List<Node>();
                if (Peek.Kind != TokKind.RBracket)
                    do { items.Add(Or(d + 1)); } while (TryConsume(TokKind.Comma));
                Expect(TokKind.RBracket, "]");
                return Track(new ListLit(items), d);
            case TokKind.Ident:
                switch (tok.Text)
                {
                    case "true": return Track(new Literal(true), d);
                    case "false": return Track(new Literal(false), d);
                    case "null": return Track(new Literal(null), d);
                }
                if (Peek.Kind == TokKind.LParen)
                {
                    Next();
                    if (!_functions.TryGet(tok.Text, out var fn))
                        throw new ExpressionException($"Function '{tok.Text}' is not allowed", tok.Pos);
                    var args = new List<Node>();
                    if (Peek.Kind != TokKind.RParen)
                        do { args.Add(Or(d + 1)); } while (TryConsume(TokKind.Comma));
                    Expect(TokKind.RParen, ")");
                    if (args.Count < fn.MinArgs || args.Count > fn.MaxArgs)
                        throw new ExpressionException($"Function '{tok.Text}' takes {fn.MinArgs}-{fn.MaxArgs} arguments", tok.Pos);
                    return Track(new Call(tok.Text, args), d);
                }
                if (tok.Text.StartsWith('$') || tok.Text.Contains("..") || tok.Text.EndsWith('.'))
                    throw new ExpressionException($"Invalid name '{tok.Text}'", tok.Pos);
                _paths.Add(tok.Text);
                return Track(new PathRef(tok.Text.Split('.')), d);
            default:
                throw new ExpressionException(tok.Kind == TokKind.End ? "Incomplete expression" : $"Unexpected token '{tok.Text}'", tok.Pos);
        }
    }

    private bool TryConsume(TokKind k) { if (Peek.Kind != k) return false; _p++; return true; }
    private void Expect(TokKind k, string text)
    {
        if (Peek.Kind != k) throw new ExpressionException($"Expected '{text}'", Peek.Pos);
        _p++;
    }
}
