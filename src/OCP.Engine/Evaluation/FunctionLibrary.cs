using OCP.Core.Diagnostics;
using OCP.Core.Units;

namespace OCP.Engine.Evaluation;

/// <summary>The outcome of a native function: a value, or a message saying what is wrong with the arguments.</summary>
/// <param name="ArgumentIndex">The argument the error is about, so the diagnostic can point at it; null for the whole call.</param>
public readonly record struct NativeResult(Quantity? Value, DiagnosticCode Code, string? Error, int? ArgumentIndex)
{
    public static NativeResult Ok(Quantity value) => new(value, default, null, null);

    public static NativeResult Fail(DiagnosticCode code, string error, int? argumentIndex = null) =>
        new(null, code, error, argumentIndex);
}

/// <summary>
/// A function implemented in C# and offered to worksheets, e.g. by OCP.Engineering.
/// Arguments arrive as quantities in SI units; the function checks their dimensions itself.
/// </summary>
/// <param name="Signature">How it is called, e.g. "I_rect(b, h)".</param>
/// <param name="Description">What it returns, its formula and its assumptions, shown to users.</param>
/// <param name="Category">A heading for listing functions, e.g. "Sections".</param>
public sealed record NativeFunction(
    string Name,
    int MinArguments,
    int MaxArguments,
    string Signature,
    string Description,
    string Category,
    Func<IReadOnlyList<Quantity>, NativeResult> Invoke);

public sealed record NativeFunctionBinding(NativeFunction Function) : Binding;

/// <summary>
/// A set of native functions. It is a scope, so it sits beneath the worksheet's own
/// definitions: a user definition with the same name hides it from that line on.
/// </summary>
public sealed class FunctionLibrary : IScope
{
    private readonly Dictionary<string, NativeFunction> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TableFunction> _tables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PythonFunction> _python = new(StringComparer.Ordinal);

    public static FunctionLibrary Empty { get; } = new();

    public IEnumerable<NativeFunction> All => _functions.Values;

    /// <summary>The user's tables, called like functions: IPE("IPE 300", "A").</summary>
    public IEnumerable<TableFunction> Tables => _tables.Values;

    /// <summary>The user's Python functions: moment(10 kN/m, 6 m).</summary>
    public IEnumerable<PythonFunction> Python => _python.Values;

    /// <summary>Adds a table, called by its name.</summary>
    /// <exception cref="ArgumentException">The name is a built-in's or already in the library.</exception>
    public FunctionLibrary AddTable(TableFunction table)
    {
        if (BuiltIns.IsBuiltIn(table.Name))
            throw new ArgumentException($"'{table.Name}' is a built-in function's name; a table needs another.", nameof(table));
        if (_functions.ContainsKey(table.Name) || !_tables.TryAdd(table.Name, table))
            throw new ArgumentException($"'{table.Name}' is already in the library.", nameof(table));
        return this;
    }

    /// <summary>
    /// A library with these functions and the tables given (those whose names are free): plugins'
    /// functions and the user's tables, together for a calculation.
    /// </summary>
    public FunctionLibrary With(IEnumerable<TableFunction> tables)
    {
        var library = new FunctionLibrary();
        foreach (var function in _functions.Values)
            library._functions[function.Name] = function;
        foreach (var table in _tables.Values.Concat(tables))
        {
            if (!BuiltIns.IsBuiltIn(table.Name) && !library._functions.ContainsKey(table.Name))
                library._tables.TryAdd(table.Name, table);
        }
        foreach (var function in _python.Values)
            library._python[function.Name] = function;
        return library;
    }

    /// <summary>A library with these functions and the Python functions given (those whose names are free).</summary>
    public FunctionLibrary With(IEnumerable<PythonFunction> python)
    {
        var library = With(Enumerable.Empty<TableFunction>());
        foreach (var function in python)
        {
            if (!BuiltIns.IsBuiltIn(function.Name) && !library._functions.ContainsKey(function.Name) && !library._tables.ContainsKey(function.Name))
                library._python.TryAdd(function.Name, function);
        }
        return library;
    }

    public FunctionLibrary Add(NativeFunction function)
    {
        if (BuiltIns.IsBuiltIn(function.Name))
            throw new ArgumentException($"'{function.Name}' is already a built-in.", nameof(function));
        if (!_functions.TryAdd(function.Name, function))
            throw new ArgumentException($"'{function.Name}' is already in the library.", nameof(function));
        return this;
    }

    public bool Contains(string name) => _functions.ContainsKey(name) || _tables.ContainsKey(name) || _python.ContainsKey(name);

    public Binding? Lookup(string name) =>
        _functions.TryGetValue(name, out var function) ? new NativeFunctionBinding(function)
        : _tables.TryGetValue(name, out var table) ? new TableBinding(table)
        : _python.TryGetValue(name, out var python) ? new PythonBinding(python)
        : null;
}
