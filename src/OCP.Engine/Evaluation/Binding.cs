using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

/// <summary>What a name means at some point in a worksheet.</summary>
public abstract record Binding;

/// <summary>A variable: a quantity or a matrix.</summary>
public sealed record VariableBinding(Value Value) : Binding;

public sealed record FunctionBinding(UserFunction Function) : Binding;

/// <summary>
/// A user-defined function. <paramref name="Captured"/> is the scope at the point of
/// definition: the body sees the variables and functions defined above it, never ones
/// defined later, so a function cannot call itself.
/// </summary>
public sealed record UserFunction(string Name, IReadOnlyList<string> Parameters, ExpressionNode Body, IScope Captured);

/// <summary>Resolves names during evaluation.</summary>
public interface IScope
{
    Binding? Lookup(string name);
}

public sealed class DictionaryScope(IReadOnlyDictionary<string, Binding> bindings) : IScope
{
    public static DictionaryScope Empty { get; } = new(new Dictionary<string, Binding>());

    public static DictionaryScope FromVariables(IReadOnlyDictionary<string, Quantity> variables) =>
        new(variables.ToDictionary(pair => pair.Key, pair => (Binding)new VariableBinding(pair.Value), StringComparer.Ordinal));

    public Binding? Lookup(string name) => bindings.GetValueOrDefault(name);
}

/// <summary>A function call's parameters on top of the function's captured scope.</summary>
public sealed class LayeredScope(IScope parent, IReadOnlyDictionary<string, Binding> locals) : IScope
{
    public Binding? Lookup(string name) => locals.TryGetValue(name, out var local) ? local : parent.Lookup(name);
}
