namespace Framework.Expressions;

public interface IEvalScope
{
    bool TryResolve(string name, out object? value);
}

public sealed class DictionaryScope(IReadOnlyDictionary<string, object?> values, IEvalScope? parent = null) : IEvalScope
{
    public bool TryResolve(string name, out object? value)
    {
        if (values.TryGetValue(name, out value)) return true;
        if (parent is not null) return parent.TryResolve(name, out value);
        value = null;
        return false;
    }
}

public sealed class EvalContext
{
    public required IEvalScope Scope { get; init; }
    public IReadOnlySet<string> Roles { get; init; } = new HashSet<string>();
    public DateOnly Today { get; init; } = DateOnly.FromDateTime(DateTime.Now);
    public ExpressionLimits Limits { get; init; } = ExpressionLimits.Default;
    internal int Steps;
}

public sealed record FunctionDef(string Name, int MinArgs, int MaxArgs, Func<IReadOnlyList<object?>, EvalContext, object?> Invoke);

public sealed class FunctionRegistry
{
    private readonly Dictionary<string, FunctionDef> _fns = new(StringComparer.Ordinal);

    public void Register(FunctionDef fn) => _fns[fn.Name] = fn;
    public bool TryGet(string name, out FunctionDef fn) => _fns.TryGetValue(name, out fn!);
    public IEnumerable<string> Names => _fns.Keys;

    public static FunctionRegistry CreateDefault()
    {
        var r = new FunctionRegistry();
        r.Register(new("empty", 1, 1, (a, _) => Values.IsEmpty(a[0])));
        r.Register(new("len", 1, 1, (a, _) => (decimal)(a[0] switch
        {
            null => 0,
            string s => s.Length,
            IEnumerable<object?> l => l.Count(),
            _ => 1
        })));
        r.Register(new("sum", 1, 1, (a, _) => a[0] is IEnumerable<object?> l
            ? l.Sum(x => Values.ToDecimal(x) ?? 0m)
            : Values.ToDecimal(a[0]) ?? 0m));
        r.Register(new("round", 1, 2, (a, _) =>
        {
            var v = Values.ToDecimal(a[0]) ?? 0m;
            var digits = a.Count > 1 ? (int)(Values.ToDecimal(a[1]) ?? 0) : 0;
            return Math.Round(v, Math.Clamp(digits, 0, 10), MidpointRounding.AwayFromZero);
        }));
        r.Register(new("abs", 1, 1, (a, _) => Math.Abs(Values.ToDecimal(a[0]) ?? 0m)));
        r.Register(new("coalesce", 1, 8, (a, _) => a.FirstOrDefault(x => !Values.IsEmpty(x))));
        r.Register(new("today", 0, 0, (_, c) => c.Today.ToString("yyyy-MM-dd")));
        r.Register(new("has_role", 1, 1, (a, c) => a[0] is string s && c.Roles.Contains(s)));
        return r;
    }
}
