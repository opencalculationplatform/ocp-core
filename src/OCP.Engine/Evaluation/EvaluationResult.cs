using OCP.Core.Diagnostics;
using OCP.Core.Units;

namespace OCP.Engine.Evaluation;

/// <summary>A computed value, or the diagnostics explaining why there is none.</summary>
public sealed record EvaluationResult
{
    private EvaluationResult(Value? result, IReadOnlyList<Diagnostic> diagnostics)
    {
        Result = result;
        Diagnostics = diagnostics;
    }

    /// <summary>The value: a quantity or a matrix; null when evaluation failed.</summary>
    public Value? Result { get; }

    /// <summary>The value when it is a quantity; null for a matrix or a failure.</summary>
    public Quantity? Value => (Result as ScalarValue)?.Quantity;

    /// <summary>The value when it is a matrix.</summary>
    public MatrixValue? Matrix => Result as MatrixValue;

    /// <summary>The value when it is a text.</summary>
    public string? Text => (Result as TextValue)?.Text;

    /// <summary>The value when it is a complex number.</summary>
    public ComplexValue? Complex => Result as ComplexValue;

    /// <summary>
    /// Why this is not a single real value, for a caller that needs one: the first diagnostic
    /// of a failure, or what the value is instead (a text, a complex number, a matrix).
    /// </summary>
    public string Problem => Diagnostics.Count > 0 ? Diagnostics[0].Message : Result switch
    {
        TextValue => "it is a text, not a number",
        ComplexValue => "it is a complex number; take Re(…), Im(…) or abs(…) of it for a real value",
        MatrixValue => "it is a matrix, not a single value",
        _ => "it is not a single value",
    };

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public bool IsSuccess => Result is not null;

    public static EvaluationResult Success(Value value) => new(value, []);

    public static EvaluationResult Failure(IReadOnlyList<Diagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
            throw new ArgumentException("A failed evaluation needs at least one diagnostic.", nameof(diagnostics));
        return new(null, diagnostics);
    }

    public static EvaluationResult Failure(Diagnostic diagnostic) => new(null, [diagnostic]);
}
