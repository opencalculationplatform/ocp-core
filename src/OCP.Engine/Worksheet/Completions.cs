using OCP.Core.Formatting;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>A name the formula editor offers while one is typed.</summary>
/// <param name="Name">The name as it is typed and shown (σ_y, M_Ed, f_y,k, mean).</param>
/// <param name="Latex">What goes into the formula: the name, and for a function its brackets with a slot to fill.</param>
/// <param name="Kind">variable, function (the worksheet's, a plugin's, a table or a Python function) or builtin.</param>
/// <param name="Detail">How it is called, or what it does; null when there is nothing to add.</param>
public sealed record Completion(string Name, string Latex, string Kind, string? Detail);

/// <summary>
/// The names the formula editor offers: the worksheet's own (included worksheets' too), the
/// functions plugins, tables and Python add, and EngCal's functions as the ribbon inserts them.
/// Units are not here: the page has them already.
/// </summary>
public static class Completions
{
    public const string Variable = "variable";
    public const string Function = "function";
    public const string BuiltIn = "builtin";

    private const string Call = @"\left(\placeholder{}\right)";

    // The ribbon's groups of functions; a template whose label is a word is a function's name.
    private static readonly HashSet<string> FunctionGroups =
    [
        MathTemplates.Trigonometric, MathTemplates.ExponentialAndLog, MathTemplates.Numbers, MathTemplates.SpecialFunctions,
        MathTemplates.ComplexNumbers, MathTemplates.TextFunctions, MathTemplates.Matrices, MathTemplates.Calculus,
        MathTemplates.Solving, MathTemplates.CurveFitting, MathTemplates.Statistics, MathTemplates.Lookup,
    ];

    /// <summary>EngCal's functions, as the ribbon inserts them (sin as \sin, mean as \operatorname{mean}…), each once.</summary>
    public static IReadOnlyList<Completion> BuiltIns { get; } = MathTemplates.All
        .Where(t => FunctionGroups.Contains(t.Group) && IsWord(t.Label))
        .DistinctBy(t => t.Label)
        .Select(t => new Completion(t.Label, t.Latex, BuiltIn, t.ToolTip))
        .ToList();

    /// <summary>
    /// What to offer for a worksheet that defines <paramref name="defined"/>, with the functions of
    /// <paramref name="library"/>: its own names first, then added functions, then EngCal's.
    /// A name defined twice is offered once, as the worksheet last defines it.
    /// </summary>
    public static IReadOnlyList<Completion> Of(IReadOnlyDictionary<string, Binding> defined, FunctionLibrary? library)
    {
        var list = new List<Completion>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(Completion completion)
        {
            if (seen.Add(completion.Name))
                list.Add(completion);
        }

        foreach (var (name, binding) in defined.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var shown = Names.Display(name);
            switch (binding)
            {
                case VariableBinding:
                    Add(new Completion(shown, Names.Latex(name), Variable, null));
                    break;
                case FunctionBinding { Function: var f }:
                    Add(new Completion(shown, Names.Latex(name) + Call, Function,
                        $"{shown}({string.Join(", ", f.Parameters.Select(Names.Display))})"));
                    break;
            }
        }
        if (library is not null)
        {
            foreach (var f in library.All.OrderBy(f => f.Name, StringComparer.Ordinal))
                Add(new Completion(Names.Display(f.Name), Names.Latex(f.Name) + Call, Function, Join(f.Signature, f.Description)));
            foreach (var t in library.Tables.OrderBy(t => t.Name, StringComparer.Ordinal))
                Add(new Completion(Names.Display(t.Name), Names.Latex(t.Name) + Call, Function, t.Usage));
            foreach (var p in library.Python.OrderBy(p => p.Name, StringComparer.Ordinal))
                Add(new Completion(Names.Display(p.Name), Names.Latex(p.Name) + Call, Function, Join(p.Usage, p.Description)));
        }
        foreach (var builtIn in BuiltIns)
            Add(builtIn);
        return list;
    }

    private static string? Join(string? usage, string? description) =>
        string.IsNullOrWhiteSpace(description) ? usage : string.IsNullOrWhiteSpace(usage) ? description : $"{usage}: {description}";

    private static bool IsWord(string label) => label.Length > 1 && label.All(char.IsLetterOrDigit) && char.IsLetter(label[0]);
}
