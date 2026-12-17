using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Devices.Composed;

/// <summary>
/// The size parameters of an extrinsic network: the names its cell declares to be sized by. <c>N</c> and <c>W</c> are the
/// placed device's finger count and unit gate width, <c>N0</c> and <c>W0</c> those of the device the model was built from.
/// </summary>
public static class NetworkSize
{
    public const string N = "N", W = "W", N0 = "N0", W0 = "W0";

    public static readonly IReadOnlyList<string> Names = [N, W, N0, W0];

    public static bool IsName(string name) => Names.Contains(name, StringComparer.Ordinal);

    /// <summary>True for a name that differs from one placed device to the next; <c>N0</c> and <c>W0</c> are constants of the
    /// model, and an expression in them alone is an ordinary value.</summary>
    public static bool IsPlaced(string name) => name is N or W;

    /// <summary>Each of <paramref name="declared"/> and its value for a device of <paramref name="n"/> × <paramref name="w"/>
    /// on a model built at <paramref name="n0"/> × <paramref name="w0"/>, widths in metres.</summary>
    public static IEnumerable<(string Name, double Value)> Values(IEnumerable<string> declared, int n, double w, int n0, double w0) =>
        declared.Select(name => (name, name switch
        {
            N  => n,
            W  => w,
            N0 => n0,
            W0 => w0,
            _  => throw new ArgumentOutOfRangeException(nameof(declared), name, null),
        }));
}

/// <summary>
/// Which of a network's variables are LAWS of its size, and which are the COEFFICIENTS those laws use.
///
/// <para>A variable whose expression reaches <c>N</c> or <c>W</c>, directly or through another variable, is a law: it is
/// computed at each size and never stated. The other variables a law names are its coefficients: their scaling is the law,
/// so they carry no rule of their own. An element value that names <c>N</c> or <c>W</c> itself is a law without a variable,
/// known by its place (<c>C6.C</c>); the variables it names are coefficients all the same.</para>
///
/// <para>With no declared size parameter there are neither, and every variable is what it always was.</para>
/// </summary>
public sealed class NetworkLaws
{
    /// <summary>The laws, each after the laws it names.</summary>
    public IReadOnlyList<Variable> Laws { get; }

    /// <summary>Each coefficient and the laws that use it, first used first. A law kept on an element is named by the
    /// element and its parameter.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Coefficients { get; }

    /// <summary>The element values that name a placed size themselves: the element, its parameter and the expression.</summary>
    public IReadOnlyList<(string Element, string Parameter, string Expression)> OnElements { get; }

    /// <summary>Every element value that reaches a law or a coefficient, as written, with its site unit: all the circuit ever
    /// sees of them.</summary>
    public IReadOnlyList<(string Expression, string? Unit)> Seen { get; }

    private readonly HashSet<string> _laws;

    private NetworkLaws(IReadOnlyList<Variable> laws, IReadOnlyDictionary<string, IReadOnlyList<string>> coefficients,
                        IReadOnlyList<(string, string, string)> onElements, IReadOnlyList<(string, string?)> seen)
    {
        Seen = seen;
        Laws = laws;
        Coefficients = coefficients;
        OnElements = onElements;
        _laws = laws.Select(l => l.Name).ToHashSet(StringComparer.Ordinal);
    }

    public static NetworkLaws None { get; } = new([], new Dictionary<string, IReadOnlyList<string>>(), [], []);

    public bool IsLaw(string name) => _laws.Contains(name);

    public bool IsCoefficient(string name) => Coefficients.ContainsKey(name);

    /// <param name="sizes">The declared size parameters.</param>
    /// <param name="variables">Every other variable, in the order drawn.</param>
    /// <param name="elements">The network's elements.</param>
    public static NetworkLaws Of(IReadOnlyCollection<string> sizes, IReadOnlyList<Variable> variables, IEnumerable<Instance> elements)
    {
        if (sizes.Count == 0) return None;
        var refs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var v in variables) refs[v.Name] = Refs(v.Expression);

        var state = new Dictionary<string, bool?>(StringComparer.Ordinal);   // null: on the stack (a cycle is the evaluator's to report)
        var laws = new List<Variable>();
        var byName = variables.GroupBy(v => v.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        bool IsLaw(string name)
        {
            if (state.TryGetValue(name, out var known)) return known == true;
            if (!refs.TryGetValue(name, out var names)) return false;
            state[name] = null;
            bool law = false;
            foreach (string r in names) law |= Placed(r) || IsLaw(r);
            state[name] = law;
            if (law) laws.Add(byName[name]);
            return law;
        }
        bool Placed(string r) => NetworkSize.IsPlaced(r) && sizes.Contains(r);

        foreach (var v in variables) IsLaw(v.Name);

        var users = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Use(string law, IEnumerable<string> names)
        {
            foreach (string r in names)
            {
                if (!refs.ContainsKey(r) || IsLaw(r)) continue;
                if (!users.TryGetValue(r, out var list)) users[r] = list = [];
                if (!list.Contains(law)) list.Add(law);
            }
        }
        foreach (var law in laws) Use(law.Name, refs[law.Name]);

        var onElements = new List<(string, string, string)>();
        var values = elements.SelectMany(e => e.Overrides.Select(o => (Element: e, Value: o, Names: Refs(o.Expression)))).ToList();
        foreach (var (inst, ov, names) in values.Where(x => x.Names.Any(Placed)))
        {
            onElements.Add((inst.InstanceName, ov.Name, ov.Expression));
            Use($"{inst.InstanceName}.{ov.Name}", names);
        }
        var seen = values.Where(x => x.Names.Any(n => Placed(n) || users.ContainsKey(n) || IsLaw(n)))
                         .Select(x => (x.Value.Expression, x.Value.Unit)).Distinct().ToList();
        return new NetworkLaws(laws, users.ToDictionary(u => u.Key, u => (IReadOnlyList<string>)u.Value, StringComparer.Ordinal), onElements, seen);
    }

    private static HashSet<string> Refs(string expression)
    {
        try { return AstWalker.CollectRefs(Parser.Parse(expression)); }
        catch (ExpressionException) { return []; }   // an element's text value (a name, a path) names nothing
    }
}
