using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

// Random numbers, as Mathcad's rnd, runif and rnorm. A worksheet's random values must not
// change each time something else is recalculated, so each line draws from its own sequence,
// seeded by the line as written (and SEED when the worksheet defines it): the values stay the
// same until the line is edited or SEED changes, and are the same each time the file is opened.
public sealed partial class Evaluator
{
    /// <summary>Defined in a worksheet (SEED := 2), it gives every line other random values.</summary>
    public const string SeedName = "SEED";

    public static IReadOnlySet<string> RandomFunctions { get; } = new HashSet<string>(StringComparer.Ordinal) { "rnd", "runif", "rnorm" };

    // What seeds this line's random numbers: the line as written, or the expression when no text is given.
    private string? _randomKey;
    private Random? _random;

    private Random RandomFor(IScope scope, ExpressionNode root)
    {
        if (_random is null)
        {
            var seed = scope.Lookup(SeedName) is VariableBinding { Value: ScalarValue { Quantity: var q } } ? q.Magnitude : 0;
            _random = new Random(StableHash($"{_randomKey ?? root.ToString()}|{seed:R}"));
        }
        return _random;
    }

    // FNV-1a: the same number for the same text on every run (string.GetHashCode is not).
    private static int StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash ^= c;
            hash *= 16777619u;
        }
        return (int)(hash & 0x7FFFFFFF);
    }

    private Value CallRandomFunction(FunctionCall call, Value[] arguments, IScope scope)
    {
        switch (call.Name)
        {
            case "rnd":
            {
                // rnd(x): a number from 0 up to x, in x's unit.
                if (!Count(call, arguments, 1, 1))
                    return Failed;
                if (arguments[0] is not ScalarValue { Quantity: var x })
                    return Fail(DiagnosticCode.InvalidArgument, "rnd takes one number: rnd(10) is a random number from 0 up to 10.", call.Arguments[0].Span);
                return new Quantity(RandomFor(scope, call).NextDouble() * x.Magnitude, x.Dimension);
            }
            case "runif" or "rnorm":
            {
                // runif(m, a, b): m numbers spread evenly from a to b; rnorm(m, μ, σ): m numbers of
                // a normal distribution of mean μ and standard deviation σ.
                if (!Count(call, arguments, 3, 3))
                    return Failed;
                var errorsBefore = _diagnostics.Count;
                var m = WholeNumber(arguments[0], call.Arguments[0], "How many");
                if (_diagnostics.Count > errorsBefore)
                    return Failed;
                if (m < 1 || m > MatrixValue.MaxElements)
                    return Fail(DiagnosticCode.InvalidArgument, $"How many must be from 1 to {MatrixValue.MaxElements}.", call.Arguments[0].Span);
                if (arguments[1] is not ScalarValue { Quantity: var p } || arguments[2] is not ScalarValue { Quantity: var q })
                    return Fail(DiagnosticCode.InvalidArgument, call.Name == "runif"
                        ? "runif takes how many, then the lowest and highest values: runif(5, 0, 10)."
                        : "rnorm takes how many, then the mean and the standard deviation: rnorm(5, 0, 1).", call.Span);
                if (p.Dimension != q.Dimension)
                    return Fail(DiagnosticCode.DimensionMismatch, $"'{call.Name}': both values must have the same unit.", call.Span);
                if (call.Name == "rnorm" && q.Magnitude < 0)
                    return Fail(DiagnosticCode.InvalidArgument, "The standard deviation cannot be negative.", call.Arguments[2].Span);
                var random = RandomFor(scope, call);
                var values = new Quantity[(int)m];
                for (var i = 0; i < values.Length; i++)
                {
                    var value = call.Name == "runif"
                        ? p.Magnitude + random.NextDouble() * (q.Magnitude - p.Magnitude)
                        : p.Magnitude + q.Magnitude * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                    values[i] = new Quantity(value, p.Dimension);
                }
                _steps += values.Length;
                return new MatrixValue(values.Length, 1, values);
            }
        }
        return Fail(DiagnosticCode.UndefinedFunction, $"Unknown function '{call.Name}'.", call.NameSpan);
    }
}
