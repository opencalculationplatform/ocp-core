using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Solving inside formulas: root, minimize, maximize, lsolve, eigenvalues, polynomial roots, fits and interpolation.</summary>
public class SolvingFunctionTests
{
    private static IReadOnlyList<LineResult> Run(params string[] lines) => SheetEvaluator.Evaluate(lines, UnitPreferences.Si);

    private static double Last(params string[] lines) => LastQuantity(lines).Magnitude;

    private static Quantity LastQuantity(params string[] lines)
    {
        var results = Run(lines);
        var last = results[^1];
        Assert.True(last.Diagnostics.All(d => d.Severity != OCP.Core.Diagnostics.DiagnosticSeverity.Error), string.Join("; ", results.SelectMany(r => r.Diagnostics).Select(d => d.Message)));
        return last.Value!.Value;
    }

    private static IReadOnlyList<double> Vector(params string[] lines)
    {
        var results = Run(lines);
        Assert.True(results[^1].Matrix is not null, string.Join("; ", results.SelectMany(r => r.Diagnostics).Select(d => d.Message)));
        return results[^1].Matrix!.Elements.Select(e => e.Magnitude).ToList();
    }

    private static string Error(params string[] lines) =>
        Run(lines)[^1].Diagnostics.First(d => d.Severity == OCP.Core.Diagnostics.DiagnosticSeverity.Error).Message;

    [Fact]
    public void Root_finds_a_root_in_an_interval_or_from_a_guess_with_units()
    {
        Assert.Equal(Math.Sqrt(2), Last("root(x^2 - 2, x, 0, 2) ="), 12);
        Assert.Equal(Math.Sqrt(2), Last("x := 1", "root(x^2 - 2, x) ="), 10);
        // The span where w·L²/8 reaches 45 kN·m: 6 m.
        var span = LastQuantity("w := 10 kN/m", "root(w*L^2/8 - 45 kN*m, L, 1 m, 20 m) =");
        Assert.Equal(6, span.Magnitude, 10);
        Assert.Equal(Dimensions.Length, span.Dimension);
        Assert.Contains("same sign", Error("root(x^2 + 1, x, 0, 2) ="));
        Assert.Contains("define x", Error("root(x^2 - 2, x) ="));
    }

    [Fact]
    public void Minimize_and_maximize_find_the_extremes()
    {
        Assert.Equal(3, Last("minimize((x - 3)^2 + 1, x, 0, 10) ="), 6);
        Assert.Equal(5, Last("maximize(x*(10 - x), x, 0, 10) ="), 6);
        Assert.Equal(-2, Last("x := 0", "minimize((x + 2)^2, x) ="), 5);
        // A beam's largest moment: at mid-span of a uniform load.
        var at = LastQuantity("w := 10 kN/m", "L := 6 m", "maximize(w*x*(L - x)/2, x, 0 m, L) =");
        Assert.Equal(3, at.Magnitude, 6);
        Assert.Equal(Dimensions.Length, at.Dimension);
    }

    [Fact]
    public void Lsolve_solves_a_linear_system_with_units()
    {
        // 2x + y = 5, x + 3y = 10 → x = 1, y = 3; k in kN/m, f in kN → u in m.
        Assert.Equal([1, 3], Vector("A := [2, 1; 1, 3]", "b := [5; 10]", "lsolve(A, b) =").Select(v => Math.Round(v, 12)));
        var u = Run("K := [2, 1; 1, 3]*1 kN/m", "f := [5; 10]*1 kN", "u := lsolve(K, f)", "u[0] =");
        Assert.Equal(1, u[^1].Value!.Value.Magnitude, 10);
        Assert.Equal(Dimensions.Length, u[^1].Value!.Value.Dimension);
        Assert.Contains("singular", Error("lsolve([1, 2; 2, 4], [1; 2]) ="));
    }

    [Fact]
    public void Eigenvalues_and_vectors_of_a_symmetric_matrix()
    {
        // [[2, 1], [1, 2]]: 1 and 3, with vectors (1, −1)/√2 and (1, 1)/√2.
        Assert.Equal([1, 3], Vector("eigenvals([2, 1; 1, 2]) =").Select(v => Math.Round(v, 10)));
        var vectors = Vector("eigenvecs([2, 1; 1, 2]) =");
        Assert.Equal(1 / Math.Sqrt(2), Math.Abs(vectors[0]), 10);
        Assert.Equal(1 / Math.Sqrt(2), vectors[1], 10);              // the second column, for 3: (1, 1)/√2
        Assert.Contains("symmetric", Error("eigenvals([1, 2; 3, 4]) ="));
        // Principal stresses of a plane stress state: σ = [[50, 30], [30, -10]] MPa → 20 ± √(900 + 900).
        var principal = Vector("eigenvals([50, 30; 30, -10]*1 MPa) =");
        Assert.Equal((20 - Math.Sqrt(1800)) * 1e6, principal[0], 2);
        Assert.Equal((20 + Math.Sqrt(1800)) * 1e6, principal[1], 2);
    }

    [Fact]
    public void Polyroots_gives_the_real_roots_from_the_constant_up()
    {
        // x³ − 6x² + 11x − 6 = (x − 1)(x − 2)(x − 3).
        Assert.Equal([1, 2, 3], Vector("polyroots([-6; 11; -6; 1]) =").Select(v => Math.Round(v, 9)));
        Assert.Contains("no real roots", Error("polyroots([1; 0; 1]) ="));
    }

    [Fact]
    public void Fits_give_coefficients_in_units()
    {
        // y = 0.96 + 2.06 x by least squares through (0, 1), (1, 3), (2, 5), (3, 7.2).
        Assert.Equal([0.96, 2.06], Vector("vx := [0; 1; 2; 3]", "vy := [1; 3; 5; 7.2]", "line(vx, vy) =").Select(v => Math.Round(v, 10)));
        Assert.Equal(2.06, Last("vx := [0; 1; 2; 3]", "vy := [1; 3; 5; 7.2]", "slope(vx, vy) ="), 10);
        Assert.Equal([1, 0, 2], Vector("vx := [0; 1; 2; 3]", "vy := [1; 3; 9; 19]", "polyfit(vx, vy, 2) =").Select(v => Math.Round(v, 9)));   // 1 + 2x²
        var k = LastQuantity("d := [0; 1; 2]*1 mm", "F := [0; 5; 10]*1 kN", "slope(d, F) =");
        Assert.Equal(5e6, k.Magnitude, 3);                                       // 5 kN/mm
        Assert.Equal(Dimensions.Force.Divide(Dimensions.Length), k.Dimension);
    }

    [Fact]
    public void Interpolation_is_linear_or_by_a_natural_spline()
    {
        Assert.Equal(3, Last("vx := [0; 1; 2]", "vy := [0; 2; 6]", "linterp(vx, vy, 1.25) ="), 12);   // 2 + (6 − 2)·0.25
        Assert.Equal(8, Last("vx := [0; 1; 2]", "vy := [0; 2; 6]", "linterp(vx, vy, 2.5) ="), 12);   // the end segment extended
        // A natural spline through points of a straight line is that line.
        Assert.Equal(3.4, Last("vx := [0; 1; 2; 3]", "vy := [1; 3; 5; 7]", "vs := lspline(vx, vy)", "interp(vs, vx, vy, 1.2) ="), 10);
        // Through x² at 0, 1, 2, 3 it is close to x² inside.
        Assert.Equal(2.25, Last("vx := [0; 1; 2; 3]", "vy := [0; 1; 4; 9]", "interp(lspline(vx, vy), vx, vy, 1.5) ="), 1);
        Assert.Contains("increasing", Error("linterp([1; 0], [1; 2], 0.5) ="));
    }

    [Fact]
    public void They_read_from_the_formula_editor()
    {
        static string Plain(string latex) => OCP.Engine.Syntax.LatexTranslator.Translate(latex).Text ?? throw new Xunit.Sdk.XunitException($"{latex} does not translate.");
        IReadOnlyList<double> Vector(params string[] lines) => SolvingFunctionTests.Vector(lines.Select(Plain).ToArray());
        double Last(params string[] lines) => SolvingFunctionTests.Last(lines.Select(Plain).ToArray());
        Assert.Equal(Math.Sqrt(2), Last(@"\mathrm{root}\left(x^{2}-2,x,0,2\right)="), 12);
        Assert.Equal(Math.Sqrt(2), Last(@"root\left(x^{2}-2,x,0,2\right)="), 12);   // typed as letters, as the editor keeps them
        Assert.Equal(5, Last(@"maximize\left(x\cdot\left(10-x\right),x,0,10\right)="), 6);
        Assert.Equal([1, 3], Vector(@"A\coloneq\begin{bmatrix}2&1\\1&3\end{bmatrix}", @"b\coloneq\begin{bmatrix}5\\10\end{bmatrix}", @"\mathrm{lsolve}\left(A,b\right)=").Select(v => Math.Round(v, 12)));
    }
}
