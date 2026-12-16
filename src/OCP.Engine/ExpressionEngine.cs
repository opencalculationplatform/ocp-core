using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine;

/// <summary>Entry point for evaluating a single expression from text.</summary>
public static class ExpressionEngine
{
    public static EvaluationResult Evaluate(string text, IReadOnlyDictionary<string, Quantity>? variables = null, FunctionLibrary? library = null)
    {
        var parsed = Parser.ParseExpression(text);
        if (!parsed.IsSuccess)
            return EvaluationResult.Failure(parsed.Error!);

        var scope = variables is null ? DictionaryScope.Empty : DictionaryScope.FromVariables(variables);
        return Evaluator.Evaluate(parsed.Node!, library is null ? scope : new LayeredScope(library, ToBindings(variables)));
    }

    /// <summary>A unit written as after '=' in a formula ("mm", "kN*m", "m/s^2"); null when it is not one.</summary>
    public static Unit? ParseUnit(string text) =>
        text.Trim().Length > 0 && Parser.ParseExpression("1 " + text.Trim()).Node is QuantityLiteral { Number: 1 } literal ? literal.Unit : null;

    private static IReadOnlyDictionary<string, Binding> ToBindings(IReadOnlyDictionary<string, Quantity>? variables) =>
        (variables ?? new Dictionary<string, Quantity>())
            .ToDictionary(pair => pair.Key, pair => (Binding)new VariableBinding(pair.Value), StringComparer.Ordinal);
}
