using OCP.Engine.Evaluation;
using OCP.Engine.Solving;
using OCP.Engine.Syntax;

namespace OCP.Engine.Symbolic;

// solve([x + y = 3; x − y = 1], [x; y]) →: several linear equations solved together, as
// Mathcad's solve with several unknowns. Elimination works on the engine's sums, so number
// coefficients give exact fractions and letters give formulas.
public static partial class SymbolicEngine
{
    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    private static ExpressionNode SolveSystem(MatrixLiteral equations, MatrixLiteral unknowns, IScope scope)
    {
        var list = equations.Rows.SelectMany(r => r).ToList();
        var names = unknowns.Rows.SelectMany(r => r).Select(u => u is VariableReference v ? v.Name
            : throw new SymbolicError("The unknowns are names: solve([x + y = 3; x − y = 1], [x; y]) →.")).ToList();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
            throw new SymbolicError("Each unknown is named once.");
        if (list.Count != names.Count)
            throw new SymbolicError($"solve needs as many equations as unknowns ({Count(list.Count, "equation")}, {Count(names.Count, "unknown")}).");
        if (names.Count > 12)
            throw new SymbolicError("solve works out up to 12 unknowns together.");

        var n = names.Count;
        var symbols = new HashSet<string>(names, StringComparer.Ordinal);
        var converter = new Converter(scope);
        var rows = new Sum[n][];
        for (var i = 0; i < n; i++)
        {
            var expression = list[i] is BinaryExpression { Operator: BinaryOperator.Equal } eq
                ? new BinaryExpression(BinaryOperator.Subtract, eq.Left, eq.Right, default, default)
                : list[i];
            var row = Enumerable.Range(0, n + 1).Select(_ => new Sum()).ToArray();
            foreach (var term in converter.From(expression, symbols, expand: true).Terms)
            {
                var found = term.Factors.Where(f => f.Value.Base is VariableReference v && symbols.Contains(v.Name)).ToList();
                if (term.Factors.Any(f => !(f.Value.Base is VariableReference v && symbols.Contains(v.Name)) && names.Any(u => SymbolicDerivative.Depends(f.Value.Base, u)))
                    || found.Count > 1 || found.Count == 1 && found[0].Value.Exponent.Value != 1)
                    throw new SymbolicError($"solve works out several unknowns together when the equations are linear in them ({string.Join(", ", names)}).");
                if (found.Count == 0)
                {
                    row[n].Add(new Term(-term.Coefficient, term.Factors));   // to the right-hand side
                    continue;
                }
                var rest = new SortedDictionary<string, Factor>(term.Factors, StringComparer.Ordinal);
                rest.Remove(found[0].Key);
                row[names.IndexOf(((VariableReference)found[0].Value.Base).Name)].Add(new Term(term.Coefficient, rest));
            }
            rows[i] = row;
        }

        Sum Tidy(Sum sum) => converter.From(sum.ToNode(), symbols, expand: false);

        // Gauss–Jordan elimination, each pivot preferring a plain number.
        for (var column = 0; column < n; column++)
        {
            var candidates = Enumerable.Range(column, n - column).Where(r => rows[r][column].Terms.Count > 0).ToList();
            if (candidates.Count == 0)
                throw new SymbolicError("The equations do not give one value for each unknown (some depend on the others, or none fits them all).");
            var pivot = candidates.FirstOrDefault(r => rows[r][column].IsConstant(out _), candidates[0]);
            (rows[column], rows[pivot]) = (rows[pivot], rows[column]);
            var inverse = Converter.Inverse(rows[column][column]);
            for (var k = column; k <= n; k++)
                rows[column][k] = Tidy(Converter.Multiply(rows[column][k], inverse, expand: false));
            for (var r = 0; r < n; r++)
            {
                if (r == column || rows[r][column].Terms.Count == 0)
                    continue;
                var factor = rows[r][column];
                for (var k = column; k <= n; k++)
                    rows[r][k] = Tidy(rows[r][k].Plus(Converter.Multiply(factor, rows[column][k], expand: true), negate: true));
            }
        }
        return new MatrixLiteral(rows.Select(r => (IReadOnlyList<ExpressionNode>)[r[n].ToNode()]).ToList(), default);
    }
}
