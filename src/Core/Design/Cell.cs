namespace CircuitRF.Core.Design;

/// <summary>
/// A reusable circuit definition: ports, parameter interface, cell-scoped variables,
/// and a list of instances (sub-cells or primitives). Cells never contain analyses.
/// </summary>
public sealed class Cell(string name)
{
    public string Name { get; } = name;

    public List<string>               Ports      { get; } = [];
    public List<ParameterDeclaration> Parameters { get; } = [];
    public List<Variable>             Variables  { get; } = [];
    public List<Instance>             Instances  { get; } = [];

    /// <summary>The cell's named parameter sets — <c>corner</c> lines inside its <c>define</c> (brief vendorlib-13).</summary>
    public List<CellCorner>           Corners    { get; } = [];

    /// <summary>
    /// The library part number this definition was placed from (<c>part &lt;number&gt;</c> inside its <c>define</c>),
    /// or null for a cell that is not a placed library model. What a bench corner's <c>part:</c> axis and the
    /// statistics line's held parts find a part's instances by, in a netlist that no longer names the library.
    /// </summary>
    public string? Part { get; set; }

    /// <summary>
    /// brief TRN-6 R-trn6-5 — the SPICE file this definition was translated from (<c>spice "&lt;path&gt;"</c> inside its
    /// <c>define</c>), or null for a cell that is not one. A SPICE deck written for the bench includes this file as it is and
    /// calls the subcircuit by its name, instead of re-translating what circuitRF translated from it.
    /// </summary>
    public string? SpiceSource { get; set; }

    /// <summary>The <c>.lib</c> section of <see cref="SpiceSource"/> it was read from (<c>section=</c>), or null for the whole file.</summary>
    public string? SpiceSection { get; set; }

    /// <summary>Only this definition is taken from <see cref="SpiceSource"/> (<c>block</c>): a library file of thousands of parts.</summary>
    public bool SpiceBlock { get; set; }

    /// <summary>
    /// The cell's device limits — the <c>limits</c> line inside its <c>define</c>, or a <c>.ccell</c>'s <c>Limits</c>:
    /// <c>Vce_max=4 V</c>, <c>Ic_max=60m A</c>, … (<see cref="Elaboration.DeviceLimits"/>). Each value is an expression in
    /// the cell's own scope. A run checks every instance of the cell against them and warns, never refuses.
    /// </summary>
    public List<ParameterAssignment> Limits { get; } = [];

    /// <summary>A copy sharing every list member, with <paramref name="corner"/>'s values as the defaults of the
    /// parameters it binds (a binding without a unit keeps the declaration's).</summary>
    public Cell CopyWith(CellCorner corner)
    {
        var c = CopyShallow(Name);
        c.Parameters.Clear();
        foreach (var p in Parameters)
        {
            var b = corner.Bindings.FirstOrDefault(x => x.Name == p.Name);
            c.Parameters.Add(b is null ? p : new ParameterDeclaration(p.Name, b.Expression, b.Unit ?? p.Unit, p.Hidden));
        }
        return c;
    }

    /// <summary>A copy under <paramref name="name"/> holding the same members (the lists are new, their items shared).</summary>
    public Cell CopyShallow(string name)
    {
        var c = new Cell(name) { Part = Part, SpiceSource = SpiceSource, SpiceSection = SpiceSection, SpiceBlock = SpiceBlock };
        c.Ports.AddRange(Ports);
        c.Parameters.AddRange(Parameters);
        c.Variables.AddRange(Variables);
        c.Instances.AddRange(Instances);
        c.Corners.AddRange(Corners);
        c.Limits.AddRange(Limits);
        return c;
    }
}
