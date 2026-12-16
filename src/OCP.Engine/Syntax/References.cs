namespace OCP.Engine.Syntax;

/// <summary>Finds the names a statement depends on, for dependency-based recalculation.</summary>
public static class References
{
    /// <summary>
    /// The variables and functions <paramref name="statement"/> reads, minus a function's own
    /// parameters, plus the name it defines (its result depends on what that name meant above).
    /// </summary>
    public static IReadOnlySet<string> Of(Statement statement)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        switch (statement)
        {
            case Definition definition:
                Collect(definition.Expression, names);
                names.Add(definition.Name);
                if (definition.DisplayUnit is { IsOwn: true } own)
                    names.Add(own.Unit.Symbol);
                break;

            case FunctionDefinition function:
                Collect(function.Body, names);
                foreach (var parameter in function.Parameters)
                    names.Remove(parameter.Name);
                names.Add(function.Name);
                break;

            case EvaluationStatement evaluation:
                Collect(evaluation.Expression, names);
                if (evaluation.DisplayUnit is { IsOwn: true } shownIn)
                    names.Add(shownIn.Unit.Symbol);   // shown in kip: recalculated when kip changes
                break;

            case SeveralDefinition several:
                Collect(several.Expression, names);
                names.UnionWith(several.All.Select(p => p.Name));
                break;

            case ElementDefinition element:
                foreach (var index in element.Indices)
                    Collect(index, names);
                Collect(element.Expression, names);
                names.Add(element.Name);   // the elements it does not set are as above
                break;
        }
        return names;
    }

    /// <summary>The variables and functions an expression reads, in no particular order.</summary>
    public static IReadOnlySet<string> In(ExpressionNode expression)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Collect(expression, names);
        return names;
    }

    /// <summary>Every name a statement defines: one, several, or none.</summary>
    public static IReadOnlyList<string> DefinedNames(Statement statement) => statement switch
    {
        SeveralDefinition several => several.All.Select(p => p.Name).ToList(),
        _ => DefinedName(statement) is { } name ? [name] : [],
    };

    /// <summary>The name a statement defines, or null.</summary>
    public static string? DefinedName(Statement statement) => statement switch
    {
        Definition definition => definition.Name,
        FunctionDefinition function => function.Name,
        ElementDefinition element => element.Name,
        _ => null,
    };

    // Iterative so that long operator chains cannot exhaust the stack.
    private static void Collect(ExpressionNode root, HashSet<string> names)
    {
        var pending = new Stack<ExpressionNode>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case VariableReference reference:
                    names.Add(reference.Name);
                    break;
                case FunctionCall call:
                    names.Add(call.Name);
                    foreach (var argument in call.Arguments)
                        pending.Push(argument);
                    break;
                case UnaryExpression unary:
                    pending.Push(unary.Operand);
                    break;
                case BinaryExpression binary:
                    pending.Push(binary.Left);
                    pending.Push(binary.Right);
                    break;
                case MatrixLiteral matrix:
                    foreach (var element in matrix.Rows.SelectMany(row => row))
                        pending.Push(element);
                    break;
                case SumExpression sum:
                    pending.Push(sum.Lower);
                    pending.Push(sum.Upper);
                    pending.Push(sum.Body);
                    break;
                case IntegralExpression integral:
                    pending.Push(integral.Lower);
                    pending.Push(integral.Upper);
                    pending.Push(integral.Integrand);
                    break;
                case ConditionalExpression conditional:
                    foreach (var branch in conditional.Branches)
                    {
                        pending.Push(branch.Condition);
                        pending.Push(branch.Value);
                    }
                    if (conditional.Otherwise is { } otherwise)
                        pending.Push(otherwise);
                    break;
                case RangeLiteral range:
                    pending.Push(range.First);
                    if (range.Second is { } second)
                        pending.Push(second);
                    pending.Push(range.Last);
                    break;
                case IndexExpression index:
                    pending.Push(index.Target);
                    foreach (var element in index.Indices)
                        pending.Push(element);
                    break;
            }
        }
    }
}
