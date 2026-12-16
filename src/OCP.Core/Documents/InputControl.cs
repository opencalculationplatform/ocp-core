using System.Globalization;

namespace OCP.Core.Documents;

/// <summary>What a definition's input control is: a slider over a range of values, or a check box (1 ticked, 0 not).</summary>
public enum ControlKind
{
    Slider,
    CheckBox,
}

/// <summary>
/// An input control for a definition, as Mathcad's: a slider from <see cref="Min"/> to
/// <see cref="Max"/> in steps of <see cref="Step"/>, in <see cref="Unit"/> (as typed after a
/// number, e.g. mm or kN; empty for plain numbers), or a check box that writes 1 or 0. Moving
/// it writes the definition's value, as typing would.
/// </summary>
public sealed record InputControl(ControlKind Kind, double Min = 0, double Max = 10, double Step = 1, string Unit = "")
{
    /// <summary>Most positions a slider may have.</summary>
    public const int MaxPositions = 10_000;

    public static InputControl CheckBox { get; } = new(ControlKind.CheckBox);

    /// <summary>A problem that makes the control unfit to keep; null when it is fine.</summary>
    public string? Validate()
    {
        if (!Enum.IsDefined(Kind))
            return "unknown kind of control";
        if (Kind == ControlKind.CheckBox)
            return null;
        if (!double.IsFinite(Min) || !double.IsFinite(Max) || !double.IsFinite(Step))
            return "a slider's values must be numbers";
        if (Min >= Max)
            return "a slider's first value must be below its last";
        if (Step <= 0)
            return "a slider's step must be more than 0";
        if ((Max - Min) / Step > MaxPositions)
            return $"a slider has at most {MaxPositions:N0} steps";
        if (Unit.Length > 40 || Unit.Any(c => char.IsControl(c) || c is '"' or '\\' or '{' or '}'))
            return "a slider's unit is written as after a number, e.g. mm or kN/m";
        return null;
    }

    /// <summary>The slider's position nearest a value, on its steps and within its ends.</summary>
    public double Snap(double value)
    {
        var steps = Math.Round((Math.Clamp(value, Min, Max) - Min) / Step);
        // Rounded to the step's own decimals, so 0.1 steps give 0.3, not 0.30000000000000004.
        var decimals = Math.Clamp(-(int)Math.Floor(Math.Log10(Step)) + 3, 0, 12);
        return Math.Min(Max, Math.Round(Min + steps * Step, decimals));
    }

    /// <summary>A value as the definition is typed: 12.5 mm.</summary>
    public string Typed(double value) =>
        value.ToString("G15", CultureInfo.InvariantCulture) + (Unit.Length == 0 ? "" : " " + Unit);
}
