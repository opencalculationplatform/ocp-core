namespace OCP.Engine.Evaluation;

/// <summary>
/// Names EngCal provides. A user definition with the same name takes precedence from
/// that line on (with a warning), as any later definition does.
/// </summary>
public static class BuiltIns
{
    /// <summary>Accepted argument counts per function; min and max take one or more.</summary>
    public static IReadOnlyDictionary<string, (int Min, int Max)> Functions { get; } = new Dictionary<string, (int, int)>(StringComparer.Ordinal)
    {
        ["sqrt"] = (1, 1),
        ["abs"] = (1, 1),
        ["min"] = (1, int.MaxValue),
        ["max"] = (1, int.MaxValue),
        ["sin"] = (1, 1),
        ["cos"] = (1, 1),
        ["tan"] = (1, 1),
        ["cot"] = (1, 1),
        ["asin"] = (1, 1),
        ["acos"] = (1, 1),
        ["atan"] = (1, 1),
        ["ln"] = (1, 1),
        ["log"] = (1, 2),   // log(x): base 10; log(x, b): base b, as in Mathcad
        ["exp"] = (1, 1),

        // Rounding, as in Mathcad: whole numbers from plain values; mod keeps the unit.
        ["ceil"] = (1, 1),
        ["floor"] = (1, 1),
        ["trunc"] = (1, 1),
        ["round"] = (1, 2),
        ["mod"] = (2, 2),

        // Mathcad's other trigonometric and hyperbolic functions; atan2(x, y) is the angle of the point (x, y).
        ["sec"] = (1, 1),
        ["csc"] = (1, 1),
        ["acot"] = (1, 1),
        ["atan2"] = (2, 2),
        ["sinh"] = (1, 1),
        ["cosh"] = (1, 1),
        ["tanh"] = (1, 1),
        ["coth"] = (1, 1),
        ["asinh"] = (1, 1),
        ["acosh"] = (1, 1),
        ["atanh"] = (1, 1),

        // Special functions and whole numbers: Γ(z) is Mathcad's gamma function (typed Gamma).
        ["Γ"] = (1, 1),
        ["erf"] = (1, 1),
        ["erfc"] = (1, 1),
        ["sign"] = (1, 1),
        ["gcd"] = (1, int.MaxValue),
        ["lcm"] = (1, int.MaxValue),
    };

    /// <summary>
    /// Functions of whole vectors and matrices (statistics, sorting, building and measuring
    /// matrices), as Mathcad has them; they are never applied element by element.
    /// </summary>
    public static IReadOnlySet<string> LibraryFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "mean", "median", "gmean", "hmean", "var", "Var", "stdev", "Stdev",
        "sort", "csort", "rsort", "reverse",
        "identity", "augment", "stack", "submatrix", "diag", "tr", "rank", "norme", "norm1", "normi", "cross",
    };

    /// <summary>Random numbers (see Evaluator.Random): rnd(x), runif(m, a, b), rnorm(m, μ, σ).</summary>
    public static IReadOnlySet<string> RandomFunctions => Evaluator.RandomFunctions;

    /// <summary>Mathcad's text functions, error(S), and the lookups in tables of values.</summary>
    public static IReadOnlySet<string> TextFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "concat", "strlen", "substr", "search", "num2str", "str2num", "str2vec", "vec2str", "IsString", "error",
        "match", "lookup", "vlookup", "hlookup",
    };

    /// <summary>Mathcad's functions that read a table from a data file: READEXCEL(file, range), READPRN(file), READCSV(file).</summary>
    /// <summary>Re, Im, arg and conj: the parts of a complex number (see Evaluator.ComplexFunctions).</summary>
    public static IReadOnlySet<string> ComplexParts { get; } = new HashSet<string>(StringComparer.Ordinal) { "Re", "Im", "arg", "conj" };

    public static IReadOnlySet<string> FileFunctions { get; } = new HashSet<string>(StringComparer.Ordinal) { "READEXCEL", "READPRN", "READCSV" };

    /// <summary>Dimensionless constants. <c>pi</c> is accepted because π is awkward to type.</summary>
    public static IReadOnlyDictionary<string, double> Constants { get; } = new Dictionary<string, double>(StringComparer.Ordinal)
    {
        ["π"] = Math.PI,
        ["pi"] = Math.PI,
        ["e"] = Math.E,   // Euler's number, as in Mathcad; a worksheet's own e takes precedence
    };

    /// <summary>Names the evaluator gives a meaning of its own: sums, integrals and the matrix functions.</summary>
    public static IReadOnlySet<string> SpecialForms { get; } = new HashSet<string>(StringComparer.Ordinal) { "sum", "integral", "transpose", "det", "rows", "cols", "length", "last", "matrow", "matcol", "vectorize", "format",
        "root", "minimize", "maximize", "lsolve", "eigenvals", "eigenvecs", "polyroots", "polyfit", "line", "slope", "intercept", "linterp", "lspline", "interp", "rkfixed", "Rkadapt", "include", "derivative", "expand", "factor", "solve", "limit", "antiderivative", "float", "substitute", "series", "collect", "parfrac", "assume" };

    // Γ stays free for a worksheet's own variables, as engineers use it (no "hides the built-in" warning).
    public static bool IsBuiltIn(string name) => name != "Γ" && Functions.ContainsKey(name) || Constants.ContainsKey(name) || SpecialForms.Contains(name) || LibraryFunctions.Contains(name) || TextFunctions.Contains(name) || FileFunctions.Contains(name) || ComplexParts.Contains(name);
}
