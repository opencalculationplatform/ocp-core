using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Solving;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

// d/dx f, as Mathcad's derivative operator: the slope of f at x's value above, exact where OCP
// can differentiate f (as the solver does), else by a central difference. With → it is shown
// symbolically instead (see Symbolic.SymbolicEngine). expand(e) is e's value (it matters to →).
public sealed partial class Evaluator
{
    private Value VisitDerivative(FunctionCall call, IScope scope)
    {
        if (call.Arguments is not [VariableReference variable, var body])
            return Fail(DiagnosticCode.InvalidArgument, "A derivative is written d/dx f: the variable, then what is differentiated.", call.Span);
        if (scope.Lookup(variable.Name) is not VariableBinding { Value: ScalarValue { Quantity: var x } })
            return Fail(DiagnosticCode.InvalidArgument,
                $"d/d{variable.Name} needs a value of {variable.Name} above to give a slope at; or end the line with → for the derivative as a formula.", call.Span);

        if (SymbolicDerivative.Differentiate(body, variable.Name) is { } exact)
            return Visit(exact, scope);
        // A worksheet's own functions opened up first (d/dx y(x) with y defined above), then exactly.
        try
        {
            var opened = Symbolic.SymbolicEngine.Simplify(body, scope, [variable.Name]);
            if (SymbolicDerivative.Differentiate(opened, variable.Name) is { } inlined)
                return Visit(inlined, scope);
        }
        catch (Symbolic.SymbolicError)
        {
        }

        // f(x + h) and f(x − h), with h a millionth of x (or of 1 in x's unit).
        var h = 1e-6 * Math.Max(Math.Abs(x.Magnitude), 1);
        Quantity? At(double offset)
        {
            var at = new LayeredScope(scope, new Dictionary<string, Binding>(StringComparer.Ordinal) { [variable.Name] = new VariableBinding(new Quantity(x.Magnitude + offset, x.Dimension)) });
            return Visit(body, at) is ScalarValue { Quantity: var q } ? q : null;
        }
        var errorsBefore = _diagnostics.Count;
        if (At(h) is not { } above || At(-h) is not { } below)
            return _diagnostics.Count > errorsBefore ? Failed : Fail(DiagnosticCode.InvalidArgument, "A derivative needs a single value either side of x.", call.Span);
        if (above.Dimension != below.Dimension)
            return Fail(DiagnosticCode.DimensionMismatch, "What is differentiated changes unit near x.", call.Span);
        return new Quantity((above.Magnitude - below.Magnitude) / (2 * h), above.Dimension.Divide(x.Dimension));
    }
}
