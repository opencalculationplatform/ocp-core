using OCP.Core.Units;

namespace OCP.Plugin.Abstractions;

/// <summary>Offers functions that worksheets can call, like the built-in <c>sqrt</c>.</summary>
public interface ICalculationFunctionProvider : IPluginContribution
{
    /// <summary>The functions. Called once, when the plugin is enabled.</summary>
    IEnumerable<CalculationFunction> GetFunctions();
}

/// <summary>
/// A function offered to worksheets. Arguments arrive as quantities in SI units with their
/// dimensions; the function checks them itself and says what is wrong with a
/// <see cref="FunctionResult.Fail"/>. It must not keep state between calls: OCP calls it
/// whenever an input changes, and may call it from a background thread.
/// </summary>
/// <param name="Name">How worksheets call it, e.g. <c>Wpl_rect</c>: a letter, then letters, digits or <c>_</c>.</param>
/// <param name="MinArguments">The fewest arguments it takes.</param>
/// <param name="MaxArguments">The most arguments it takes.</param>
/// <param name="Signature">How it is called, e.g. <c>Wpl_rect(b, h)</c>.</param>
/// <param name="Description">What it returns, its formula and assumptions, and the source it follows.</param>
/// <param name="Category">A heading for listing it, e.g. "Sections".</param>
/// <param name="Invoke">The calculation.</param>
public sealed record CalculationFunction(
    string Name,
    int MinArguments,
    int MaxArguments,
    string Signature,
    string Description,
    string Category,
    Func<IReadOnlyList<Quantity>, FunctionResult> Invoke);

/// <summary>What kind of problem made a function call fail.</summary>
public enum FunctionErrorKind
{
    /// <summary>An argument has a value the function cannot take (e.g. zero, or out of range).</summary>
    InvalidArgument,

    /// <summary>An argument has the wrong dimension (e.g. a force where a length is needed).</summary>
    DimensionMismatch,
}

/// <summary>What a <see cref="CalculationFunction"/> returns: a value, or why there is none.</summary>
public readonly record struct FunctionResult
{
    private FunctionResult(Quantity? value, string? error, int? argumentIndex, FunctionErrorKind kind)
    {
        Value = value;
        Error = error;
        ArgumentIndex = argumentIndex;
        Kind = kind;
    }

    /// <summary>What kind of problem it is, when the call failed.</summary>
    public FunctionErrorKind Kind { get; }

    /// <summary>The value; null when the call failed.</summary>
    public Quantity? Value { get; }

    /// <summary>What is wrong, for the user; null when the call succeeded.</summary>
    public string? Error { get; }

    /// <summary>The 0-based argument the error is about, so OCP can point at it; null for the whole call.</summary>
    public int? ArgumentIndex { get; }

    /// <summary>A successful result.</summary>
    public static FunctionResult Ok(Quantity value) => new(value, null, null, default);

    /// <summary>A failed call.</summary>
    /// <param name="error">What is wrong, e.g. "t must be at most half of d."</param>
    /// <param name="argumentIndex">The argument at fault; null for the whole call.</param>
    /// <param name="kind">What kind of problem it is.</param>
    public static FunctionResult Fail(string error, int? argumentIndex = null, FunctionErrorKind kind = FunctionErrorKind.InvalidArgument) =>
        new(null, error, argumentIndex, kind);
}

/// <summary>Offers units that worksheets can use after a number, like <c>kN</c>.</summary>
public interface IUnitProvider : IPluginContribution
{
    /// <summary>The units. A symbol OCP already has, or another plugin registered first, is refused and logged.</summary>
    IEnumerable<UnitDefinition> GetUnits();
}

/// <summary>A unit a plugin adds.</summary>
/// <param name="Symbol">How it is written, e.g. <c>kgf_cm2</c>: letters, digits and <c>_</c>.</param>
/// <param name="Scale">What one of it is in SI base units.</param>
/// <param name="Dimension">What it measures.</param>
/// <param name="Description">Its name and the source of its value.</param>
public sealed record UnitDefinition(string Symbol, double Scale, Dimension Dimension, string Description);
