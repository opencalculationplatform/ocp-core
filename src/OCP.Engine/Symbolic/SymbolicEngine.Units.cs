using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Symbolic;

// Units in →: each quantity is its number in SI times the base units (m, kg, s, A, K, mol, cd),
// so 2 m + 30 cm → 2.3 m and 5 kN/(2 m²) → 2500 Pa; shown, the base units of a term that make
// one of SI's named units are written as it (kg·m/s² as N).
public static partial class SymbolicEngine
{
    private static readonly (string Symbol, Func<Dimension, Rational> Exponent)[] BaseUnits =
    [
        ("kg", d => d.Mass), ("m", d => d.Length), ("s", d => d.Time), ("A", d => d.Current),
        ("K", d => d.Temperature), ("mol", d => d.Amount), ("cd", d => d.Luminosity), ("¤", d => d.Money),
    ];

    // Named units a term's base units are shown as, when they match exactly.
    private static readonly string[] NamedUnits = ["N", "Pa", "J", "W", "C", "V", "Ω", "F", "H", "T", "Wb", "S"];

    private static Sum QuantityInBaseUnits(QuantityLiteral quantity)
    {
        var unit = quantity.Unit;
        if (unit.Offset != 0)   // °C and °F: an absolute temperature, kept as written
            return Sum.Atom(new QuantityLiteral(1, unit, default), Number.One).Scaled(Number.Of(quantity.Number));
        var sum = Sum.Constant(Number.Of(quantity.Number * unit.Scale));
        foreach (var (symbol, exponent) in BaseUnits)
        {
            var power = exponent(unit.Dimension);
            if (power.IsZero || !UnitCatalog.TryGet(symbol, out var baseUnit))
                continue;
            sum = Converter.Multiply(sum, Sum.Atom(new QuantityLiteral(1, baseUnit, default), Number.Of(power)), expand: false);
        }
        return sum;
    }

    private static bool IsBaseUnit(Factor factor) =>
        factor.Base is QuantityLiteral { Number: 1 } q && BaseUnits.Any(b => b.Symbol == q.Unit.Symbol);

    // The term's base units as one named unit (N, Pa, J…) when two or more of them make one.
    private static Term WithNamedUnit(Term term)
    {
        var units = term.Factors.Values.Where(IsBaseUnit).ToList();
        if (units.Count < 2)
            return term;
        var dimension = default(Dimension);
        foreach (var factor in units)
        {
            var unit = ((QuantityLiteral)factor.Base).Unit;
            if (factor.Exponent.Exact is not { } e)
                return term;
            dimension = dimension.Multiply(unit.Dimension.Pow(e));
        }
        foreach (var symbol in NamedUnits)
        {
            if (!UnitCatalog.TryGet(symbol, out var named) || named.Scale != 1 || named.Dimension != dimension)
                continue;
            var factors = new SortedDictionary<string, Factor>(term.Factors.Where(f => !IsBaseUnit(f.Value)).ToDictionary(f => f.Key, f => f.Value), StringComparer.Ordinal);
            var node = new QuantityLiteral(1, named, default);
            var key = ExpressionLatex.Write(node);
            factors[key] = new Factor(key, node, Number.One);
            return new Term(term.Coefficient, factors);
        }
        return term;
    }
}
