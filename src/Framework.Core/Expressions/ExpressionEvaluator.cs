using System.Globalization;

namespace Framework.Expressions;

public static class Values
{
    public static bool IsEmpty(object? v) => v switch
    {
        null => true,
        string s => string.IsNullOrWhiteSpace(s),
        IEnumerable<object?> l => !l.Any(),
        _ => false
    };

    public static decimal? ToDecimal(object? v) => v switch
    {
        null => null,
        decimal d => d,
        int i => i,
        long l => l,
        double db => (decimal)db,
        float f => (decimal)f,
        bool b => b ? 1 : 0,
        string s when decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var r) => r,
        _ => null
    };

    public static bool IsNumber(object? v) => v is decimal or int or long or double or float;

    public static bool Truthy(object? v) => v switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0,
        IEnumerable<object?> l => l.Any(),
        _ when IsNumber(v) => ToDecimal(v) != 0,
        _ => true
    };

    public static bool AreEqual(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (IsNumber(a) || IsNumber(b))
        {
            var x = ToDecimal(a); var y = ToDecimal(b);
            return x is not null && y is not null && x == y;
        }
        if (a is bool ba && b is bool bb) return ba == bb;
        return string.Equals(Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    public static int Compare(object? a, object? b)
    {
        if (a is null || b is null) throw new ExpressionException("Cannot compare null values");
        if (IsNumber(a) || IsNumber(b))
        {
            var x = ToDecimal(a) ?? throw new ExpressionException("Comparison between numeric and non-numeric value");
            var y = ToDecimal(b) ?? throw new ExpressionException("Comparison between numeric and non-numeric value");
            return x.CompareTo(y);
        }
        // Dates are stored as yyyy-MM-dd, so ordinal comparison remains valid.
        return string.CompareOrdinal(Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture));
    }
}

public sealed class ExpressionEvaluator(FunctionRegistry functions)
{
    public object? Evaluate(ParsedExpression expr, EvalContext ctx) => Eval(expr.Root, ctx);

    public bool EvaluateBool(ParsedExpression expr, EvalContext ctx) => Values.Truthy(Evaluate(expr, ctx));

    private object? Eval(Node n, EvalContext c)
    {
        if (++c.Steps > c.Limits.MaxSteps) throw new ExpressionException("Evaluation step limit exceeded");
        switch (n)
        {
            case Literal l: return l.Value;
            case PathRef p: return Resolve(p, c);
            case ListLit list: return list.Items.Select(i => Eval(i, c)).ToList();
            case Unary u:
                var v = Eval(u.Operand, c);
                return u.Op == "!" ? !Values.Truthy(v) : -(Values.ToDecimal(v) ?? throw new ExpressionException("Unary '-' operator requires a numeric value"));
            case Binary b: return EvalBinary(b, c);
            case Call call:
                functions.TryGet(call.Function, out var fn);
                return fn.Invoke(call.Args.Select(a => Eval(a, c)).ToList(), c);
            default: throw new ExpressionException("Unknown expression node");
        }
    }

    private object? EvalBinary(Binary b, EvalContext c)
    {
        // Short-circuit
        if (b.Op == "&&") return Values.Truthy(Eval(b.Left, c)) && Values.Truthy(Eval(b.Right, c));
        if (b.Op == "||") return Values.Truthy(Eval(b.Left, c)) || Values.Truthy(Eval(b.Right, c));

        var l = Eval(b.Left, c);
        var r = Eval(b.Right, c);
        switch (b.Op)
        {
            case "==": return Values.AreEqual(l, r);
            case "!=": return !Values.AreEqual(l, r);
            case "<": return Values.Compare(l, r) < 0;
            case "<=": return Values.Compare(l, r) <= 0;
            case ">": return Values.Compare(l, r) > 0;
            case ">=": return Values.Compare(l, r) >= 0;
            case "in":
                return r is IEnumerable<object?> list ? list.Any(x => Values.AreEqual(l, x))
                     : r is string s && l is string sub && s.Contains(sub, StringComparison.Ordinal);
            case "+" when l is string || r is string:
                return Convert.ToString(l, CultureInfo.InvariantCulture) + Convert.ToString(r, CultureInfo.InvariantCulture);
        }

        var x = Values.ToDecimal(l) ?? 0m;
        var y = Values.ToDecimal(r) ?? 0m;
        return b.Op switch
        {
            "+" => x + y,
            "-" => x - y,
            "*" => x * y,
            "/" => y == 0 ? throw new ExpressionException("Division by zero") : x / y,
            "%" => y == 0 ? throw new ExpressionException("Division by zero") : x % y,
            _ => throw new ExpressionException($"Unknown operator '{b.Op}'")
        };
    }

    private static object? Resolve(PathRef p, EvalContext c)
    {
        if (!c.Scope.TryResolve(p.Segments[0], out var current)) return null;
        foreach (var seg in p.Segments.Skip(1))
            current = Step(current, seg);
        return current;
    }

    private static object? Step(object? current, string seg) => current switch
    {
        null => null,
        IReadOnlyDictionary<string, object?> d => d.TryGetValue(seg, out var v) ? v : null,
        IDictionary<string, object?> d => d.TryGetValue(seg, out var v) ? v : null,
        // List projection: items.amount -> [amount from row 1, amount from row 2, ...]
        IEnumerable<object?> list when current is not string => list.Select(x => Step(x, seg)).ToList(),
        _ => null
    };
}
