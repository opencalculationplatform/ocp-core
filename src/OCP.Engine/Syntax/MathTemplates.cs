using System.Text.RegularExpressions;
using OCP.Core.Documents;

namespace OCP.Engine.Syntax;

/// <summary>
/// A piece of LaTeX the ribbon inserts into the formula being edited. Empty slots are
/// <c>\placeholder{}</c>, which Tab steps through.
/// </summary>
/// <param name="Label">Shown on the ribbon, e.g. "sin" or "α".</param>
/// <param name="Sample">A complete formula using the template, which the tests translate and evaluate.</param>
public sealed record MathTemplate(string Group, string Label, string Latex, string ToolTip, string Sample);

/// <summary>
/// The templates the ribbon offers. Only notation that <see cref="LatexTranslator"/> and the
/// evaluator support is listed, so an inserted template never produces a formula the engine
/// cannot read; the tests evaluate every sample.
/// </summary>
public static partial class MathTemplates
{
    // A condition's slot follows "\text{if}\," rather than "\text{if }": a slot right after
    // text would take what is typed into it as text.
    private const string Slot = @"\placeholder{}";

    public const string Operators = "Operators";
    public const string Definitions = "Definitions";
    public const string Greek = "Greek";
    public const string Trigonometric = "Trigonometric";
    public const string ExponentialAndLog = "Exponential and logarithm";
    public const string Numbers = "Arithmetic";
    public const string SpecialFunctions = "Special functions";
    public const string ComplexNumbers = "Complex numbers";
    public const string TextFunctions = "Text";
    public const string Constants = "Constants";
    public const string Comparisons = "Comparisons";
    public const string Logic = "Logic";
    public const string Matrices = "Matrices";
    public const string Calculus = "Calculus";
    public const string Solving = "Solving";
    public const string CurveFitting = "Curve fitting";
    public const string Symbolic = "Symbolic";
    public const string Programming = "Programming";
    public const string Statistics = "Statistics";
    public const string Lookup = "Lookup";

    public static IReadOnlyList<MathTemplate> All { get; } =
    [
        new(Definitions, ":=", @"\coloneq", "Definition: name := expression (type : then =)", @"a\coloneq2"),
        new(Definitions, "≡", @"\equiv", "Global definition: name ≡ expression holds everywhere in the worksheet, above it too (type ~)", @"g\equiv9.81"),
        new(Definitions, "=", "=", "Evaluation: expression = shows the result", "2+3="),
        new(Definitions, "f(x) :=", $@"{Slot}\left({Slot}\right)\coloneq{Slot}", "Define a function of one variable", @"f\left(x\right)\coloneq2\cdot x"),
        new(Definitions, "m..n", $"{Slot}..{Slot}", "Range variable: i := 0..10 takes each value in turn, and a formula using i is worked out for each (type ..)", @"i\coloneq0..3"),

        new(Operators, "+", "+", "Addition", "2+3="),
        new(Operators, "−", "-", "Subtraction", "2-3="),
        new(Operators, "·", @"\cdot", "Multiplication (type *)", @"2\cdot3="),
        new(Operators, "a/b", $@"\frac{{{Slot}}}{{{Slot}}}", "Fraction (type /)", @"\frac{1}{4}="),
        new(Operators, "xⁿ", $"^{{{Slot}}}", "Power (type ^). Select the exponent first (2 in x2) to raise to it", "2^{3}="),
        new(Operators, "x₁", $"_{{{Slot}}}", "Subscript, part of a name (type _). Select letters first (z in Fz) to make them the subscript", @"x_{1}\coloneq2"),
        new(Operators, "√", $@"\sqrt{{{Slot}}}", "Square root (type sqrt)", @"\sqrt{16}="),
        new(Operators, "ⁿ√", $@"\sqrt[{Slot}]{{{Slot}}}", "Root of any order", @"\sqrt[3]{27}="),
        new(Operators, "( )", $@"\left({Slot}\right)", "Parentheses", @"\left(2+3\right)\cdot2="),
        new(Operators, "|x|", $@"\left|{Slot}\right|", "Absolute value", @"\left|-4\right|="),

        new(Comparisons, "<", "<", "Less than: gives 1 (true) or 0 (false)", "1<2="),
        new(Comparisons, "≤", @"\le", "Less than or equal (type <=)", @"2\le2="),
        new(Comparisons, ">", ">", "Greater than", "3>2="),
        new(Comparisons, "≥", @"\ge", "Greater than or equal (type >=)", @"3\ge2="),
        new(Comparisons, "==", "==", "Equal, within a relative tolerance of 1e-12", "2==2="),
        new(Comparisons, "≠", @"\ne", "Not equal (type !=)", @"2\ne3="),

        new(Programming, "if", $@"\begin{{cases}}{Slot}&\text{{if}}\,{Slot}\\{Slot}&\text{{otherwise}}\end{{cases}}",
            "Condition: the first value when the condition holds, otherwise the second",
            @"\begin{cases}2&\text{if }3>1\\5&\text{otherwise}\end{cases}="),
        new(Programming, "else if", $@"\begin{{cases}}{Slot}&\text{{if}}\,{Slot}\\{Slot}&\text{{if}}\,{Slot}\\{Slot}&\text{{otherwise}}\end{{cases}}",
            "Condition with two tests: the value of the first condition that holds, otherwise the last value",
            @"\begin{cases}1&\text{if }2<1\\2&\text{if }0<2<3\\3&\text{otherwise}\end{cases}="),
        new(Programming, "for", $@"\begin{{array}}{{|l}}\mathbf{{for}}\;{Slot}\in {Slot}..{Slot}\\\quad\vert\;{Slot}\\{Slot}\end{{array}}",
            "Loop: the lines below it, behind its bar, run for each value of the name, from the first to the last. Write it after v :=, or on a line of a program. Enter adds a line; ← (type <-) sets a name, as v[i] ← i^2. The last line is the result",
            @"v\coloneq\begin{array}{|l}\mathbf{for}\;i\in 0..4\\\quad\vert\;v\left[i\right]\leftarrow i^2\\v\end{array}="),
        new(Programming, "while", $@"\begin{{array}}{{|l}}\mathbf{{while}}\;{Slot}\\\quad\vert\;{Slot}\\{Slot}\end{{array}}",
            "Loop: the lines below it, behind its bar, run again while the condition holds. Enter adds a line",
            @"x\coloneq\begin{array}{|l}k\leftarrow 1\\\mathbf{while}\;k<100\\\quad\vert\;k\leftarrow 2\cdot k\\k\end{array}="),
        new(Programming, "←", @"\leftarrow ", "Set a name inside a program, as a ← 2 or v[i] ← i^2 (type <-)",
            @"x\coloneq\begin{array}{|l}a\leftarrow 2\\a^2\end{array}="),
        new(Logic, "∧", @"\land", "And: 1 when both sides hold, otherwise 0", @"1<2\land3<4="),
        new(Logic, "∨", @"\lor", "Or: 1 when either side holds, otherwise 0", @"1>2\lor3<4="),
        new(Logic, "¬", @"\lnot", "Not: 1 when the condition does not hold, otherwise 0", @"\lnot\left(1>2\right)="),

        new(Matrices, "M[i]", $@"\left[{Slot}\right]", "An element: v[i] or M[row, column], counting from 0", @"\begin{bmatrix}10\\20\end{bmatrix}\left[1\right]="),
        new(Matrices, "Mᵀ", $@"\operatorname{{transpose}}\left({Slot}\right)", "Transpose: rows become columns", @"\operatorname{transpose}\left(\begin{bmatrix}1&2\end{bmatrix}\right)="),
        new(Matrices, "→", $@"\overrightarrow{{{Slot}}}", "Vectorize: the expression under the arrow works element by element",
            @"\overrightarrow{\begin{bmatrix}1\\2\end{bmatrix}\cdot\begin{bmatrix}3\\4\end{bmatrix}}="),
        new(Matrices, "M⁻¹", "^{-1}", "Inverse of a square matrix whose elements share one unit (after the matrix)", @"\begin{bmatrix}2&0\\0&4\end{bmatrix}^{-1}="),
        new(Matrices, "det", $@"\det\left({Slot}\right)", "Determinant of a square matrix", @"\det\left(\begin{bmatrix}1&2\\3&4\end{bmatrix}\right)="),
        new(Matrices, "rows", $@"\operatorname{{rows}}\left({Slot}\right)", "Number of rows", @"\operatorname{rows}\left(\begin{bmatrix}1\\2\\3\end{bmatrix}\right)="),
        new(Matrices, "cols", $@"\operatorname{{cols}}\left({Slot}\right)", "Number of columns", @"\operatorname{cols}\left(\begin{bmatrix}1&2\end{bmatrix}\right)="),
        new(Matrices, "length", $@"\operatorname{{length}}\left({Slot}\right)", "Number of elements of a vector", @"\operatorname{length}\left(\begin{bmatrix}1\\2\\3\end{bmatrix}\right)="),
        new(Matrices, "last", $@"\operatorname{{last}}\left({Slot}\right)", "Index of the last element of a vector, counting from 0", @"\operatorname{last}\left(\begin{bmatrix}1\\2\\3\end{bmatrix}\right)="),
        new(Matrices, "matrow", $@"\operatorname{{matrow}}\left({Slot},{Slot}\right)", "One row of a matrix, counting from 0", @"\operatorname{matrow}\left(\begin{bmatrix}1&2\\3&4\end{bmatrix},1\right)="),
        new(Matrices, "matcol", $@"\operatorname{{matcol}}\left({Slot},{Slot}\right)", "One column of a matrix, counting from 0", @"\operatorname{matcol}\left(\begin{bmatrix}1&2\\3&4\end{bmatrix},1\right)="),
        new(Matrices, "identity", Named("identity"), "The n × n identity matrix", @"\operatorname{identity}\left(3\right)="),
        new(Matrices, "augment", $@"\operatorname{{augment}}\left({Slot},{Slot}\right)", "Matrices side by side (the same number of rows)", @"\operatorname{augment}\left(\begin{bmatrix}3\\1\\2\end{bmatrix},\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Matrices, "stack", $@"\operatorname{{stack}}\left({Slot},{Slot}\right)", "Matrices one above the other (the same number of columns)", @"\operatorname{stack}\left(\begin{bmatrix}3\\1\\2\end{bmatrix},\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Matrices, "submatrix", $@"\operatorname{{submatrix}}\left({Slot},{Slot},{Slot},{Slot},{Slot}\right)", "Part of a matrix: submatrix(M, first row, last row, first column, last column), counting from 0", @"\operatorname{submatrix}\left(\begin{bmatrix}3&30\\1&10\\2&20\end{bmatrix},0,1,0,0\right)="),
        new(Matrices, "diag", Named("diag"), "A square matrix with a vector on its diagonal", @"\operatorname{diag}\left(\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Matrices, "tr", Named("tr"), "Trace: the sum of a square matrix’s diagonal", @"\operatorname{tr}\left(\begin{bmatrix}1&2\\3&4\end{bmatrix}\right)="),
        new(Matrices, "rank", Named("rank"), "Number of independent rows of a matrix", @"\operatorname{rank}\left(\begin{bmatrix}1&2\\2&4\end{bmatrix}\right)="),
        new(Matrices, "norme", Named("norme"), "Length of a vector (Euclidean norm), or of all a matrix’s elements", @"\operatorname{norme}\left(\begin{bmatrix}3\\4\end{bmatrix}\right)="),
        new(Matrices, "cross", $@"\operatorname{{cross}}\left({Slot},{Slot}\right)", "Cross product of two vectors of 3 elements", @"\operatorname{cross}\left(\begin{bmatrix}1\\0\\0\end{bmatrix},\begin{bmatrix}0\\1\\0\end{bmatrix}\right)="),
        new(Matrices, "sort", Named("sort"), "A vector sorted from smallest to largest", @"\operatorname{sort}\left(\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Matrices, "csort", $@"\operatorname{{csort}}\left({Slot},{Slot}\right)", "The rows of a matrix sorted by one column, counting from 0", @"\operatorname{csort}\left(\begin{bmatrix}3&30\\1&10\\2&20\end{bmatrix},0\right)="),
        new(Matrices, "reverse", Named("reverse"), "A vector’s elements, or a matrix’s rows, in reverse order", @"\operatorname{reverse}\left(\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Statistics, "rnd", Named("rnd"), "A random number from 0 up to x, in x's unit; it stays the same until the line is edited (or SEED := 2 changes every line's)", @"\operatorname{rnd}\left(10\right)="),
        new(Statistics, "runif", $@"\operatorname{{runif}}\left({Slot},{Slot},{Slot}\right)", "runif(m, a, b): m random numbers spread evenly from a to b", @"\operatorname{runif}\left(3,0,1\right)="),
        new(Statistics, "rnorm", $@"\operatorname{{rnorm}}\left({Slot},{Slot},{Slot}\right)", "rnorm(m, μ, σ): m random numbers of a normal distribution, mean μ and standard deviation σ", @"\operatorname{rnorm}\left(3,0,1\right)="),
        new(Statistics, "mean", Named("mean"), "Average of all the values (vectors, matrices, any number of them)", @"\operatorname{mean}\left(\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Statistics, "median", Named("median"), "Middle value of all the values", @"\operatorname{median}\left(\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Statistics, "stdev", Named("stdev"), "Standard deviation of a population; Stdev for a sample", @"\operatorname{stdev}\left(\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Statistics, "Stdev", Named("Stdev"), "Standard deviation of a sample (divides by n − 1)", @"\operatorname{Stdev}\left(\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Statistics, "var", Named("var"), "Variance of a population; Var for a sample", @"\operatorname{var}\left(\begin{bmatrix}3\\1\\2\end{bmatrix}\right)="),
        new(Lookup, "match", $@"\operatorname{{match}}\left({Slot},{Slot}\right)", "Where a value is in a vector, counting from 0 (all the places it is)", @"\operatorname{match}\left(300,\begin{bmatrix}200\\300\end{bmatrix}\right)="),
        new(Lookup, "lookup", $@"\operatorname{{lookup}}\left({Slot},{Slot},{Slot}\right)", "lookup(z, A, B): what B holds where A holds z", @"\operatorname{lookup}\left(300,\begin{bmatrix}200\\300\end{bmatrix},\begin{bmatrix}8\\11\end{bmatrix}\right)="),
        new(Lookup, "vlookup", $@"\operatorname{{vlookup}}\left({Slot},{Slot},{Slot}\right)", "vlookup(z, table, column): the column’s values in the rows whose first column is z", @"\operatorname{vlookup}\left(300,\begin{bmatrix}200&8\\300&11\end{bmatrix},1\right)="),
        new(Lookup, "hlookup", $@"\operatorname{{hlookup}}\left({Slot},{Slot},{Slot}\right)", "hlookup(z, table, row): the row’s values in the columns whose first row is z", @"\operatorname{hlookup}\left(8,\begin{bmatrix}200&8\\300&11\end{bmatrix},1\right)="),

        new(Calculus, "Σ", $@"\sum_{{{Slot}={Slot}}}^{{{Slot}}}\left({Slot}\right)", "Finite sum: index = first value, last value at the top, then the term", @"\sum_{i=1}^{4}\left(i^2\right)="),
        new(Solving, "root", $@"\operatorname{{root}}\left({Slot},{Slot},{Slot},{Slot}\right)",
            "A root of an expression in a variable within an interval where it changes sign: root(f(x), x, a, b); root(f(x), x) starts from x's value above",
            @"\operatorname{root}\left(x^2-2,x,0,2\right)="),
        new(Solving, "minimize", $@"\operatorname{{minimize}}\left({Slot},{Slot},{Slot},{Slot}\right)",
            "Where an expression is smallest in a variable, within an interval: minimize(f(x), x, a, b); or near x's value above: minimize(f(x), x)",
            @"\operatorname{minimize}\left(\left(x-3\right)^2,x,0,10\right)="),
        new(Solving, "maximize", $@"\operatorname{{maximize}}\left({Slot},{Slot},{Slot},{Slot}\right)",
            "Where an expression is largest in a variable, within an interval: maximize(f(x), x, a, b); or near x's value above",
            @"\operatorname{maximize}\left(x\cdot\left(10-x\right),x,0,10\right)="),
        new(Solving, "lsolve", $@"\operatorname{{lsolve}}\left({Slot},{Slot}\right)",
            "The solution x of the linear system A·x = b: lsolve(A, b), with units (x in b's unit over A's)",
            @"\operatorname{lsolve}\left(\begin{bmatrix}2&1\\1&3\end{bmatrix},\begin{bmatrix}5\\10\end{bmatrix}\right)="),
        new(Solving, "eigenvals", Named("eigenvals"), "The eigenvalues of a symmetric matrix, smallest first (e.g. principal stresses, natural frequencies²)",
            @"\operatorname{eigenvals}\left(\begin{bmatrix}2&1\\1&2\end{bmatrix}\right)="),
        new(Solving, "eigenvecs", Named("eigenvecs"), "The eigenvectors of a symmetric matrix as columns of unit length, in the order of eigenvals",
            @"\operatorname{eigenvecs}\left(\begin{bmatrix}2&1\\1&2\end{bmatrix}\right)="),
        new(Solving, "polyroots", Named("polyroots"), "The real roots of a polynomial from its coefficients, the constant first: polyroots([−6; 11; −6; 1]) gives 1, 2, 3",
            @"\operatorname{polyroots}\left(\begin{bmatrix}-6\\11\\-6\\1\end{bmatrix}\right)="),
        new(CurveFitting, "line", $@"\operatorname{{line}}\left({Slot},{Slot}\right)", "The least-squares line through points: line(vx, vy) gives its intercept and slope",
            @"\operatorname{line}\left(\begin{bmatrix}0\\1\\2\end{bmatrix},\begin{bmatrix}1\\3\\5\end{bmatrix}\right)="),
        new(CurveFitting, "slope", $@"\operatorname{{slope}}\left({Slot},{Slot}\right)", "The slope of the least-squares line through points (vx, vy), e.g. a stiffness from test data",
            @"\operatorname{slope}\left(\begin{bmatrix}0\\1\\2\end{bmatrix},\begin{bmatrix}1\\3\\5\end{bmatrix}\right)="),
        new(CurveFitting, "intercept", $@"\operatorname{{intercept}}\left({Slot},{Slot}\right)", "Where the least-squares line through points (vx, vy) crosses x = 0",
            @"\operatorname{intercept}\left(\begin{bmatrix}0\\1\\2\end{bmatrix},\begin{bmatrix}1\\3\\5\end{bmatrix}\right)="),
        new(CurveFitting, "polyfit", $@"\operatorname{{polyfit}}\left({Slot},{Slot},{Slot}\right)", "The least-squares polynomial of degree n through points: polyfit(vx, vy, n) gives its coefficients, the constant first",
            @"\operatorname{polyfit}\left(\begin{bmatrix}0\\1\\2\\3\end{bmatrix},\begin{bmatrix}1\\3\\9\\19\end{bmatrix},2\right)="),
        new(CurveFitting, "linterp", $@"\operatorname{{linterp}}\left({Slot},{Slot},{Slot}\right)", "Linear interpolation in a table: linterp(vx, vy, x), the x values increasing",
            @"\operatorname{linterp}\left(\begin{bmatrix}0\\1\\2\end{bmatrix},\begin{bmatrix}0\\2\\6\end{bmatrix},1.5\right)="),
        new(CurveFitting, "interp", $@"\operatorname{{interp}}\left(\operatorname{{lspline}}\left({Slot},{Slot}\right),{Slot},{Slot},{Slot}\right)",
            "Smooth interpolation by a natural cubic spline: interp(lspline(vx, vy), vx, vy, x)",
            @"\operatorname{interp}\left(\operatorname{lspline}\left(\begin{bmatrix}0\\1\\2\\3\end{bmatrix},\begin{bmatrix}0\\1\\4\\9\end{bmatrix}\right),\begin{bmatrix}0\\1\\2\\3\end{bmatrix},\begin{bmatrix}0\\1\\4\\9\end{bmatrix},1.5\right)="),

        new(Calculus, "∫", $@"\int_{{{Slot}}}^{{{Slot}}}\left({Slot}\right)\,\mathrm{{d}}{Slot}", "Definite integral, evaluated numerically: lower and upper bound, integrand, then the variable after d", @"\int_{0}^{1}\left(x^2\right)\,\mathrm{d}x="),
        new(Calculus, "d/dx", $@"\frac{{\mathrm{{d}}}}{{\mathrm{{d}}{Slot}}}{Slot}", "Derivative: with = its slope at the variable’s value above; with → its formula (Ctrl+.)", @"\frac{\mathrm{d}}{\mathrm{d}t}t^3\rightarrow"),
        new(Symbolic, "→", @"\rightarrow", "Symbolic evaluation: the expression simplified, names without a plain value kept as symbols (Ctrl+.)", @"t+t\rightarrow"),
        new(Symbolic, "expand", Named("expand"), "Multiplies out products and powers of sums, with →: expand((x + 1)^2) → x² + 2x + 1", @"\operatorname{expand}\left(\left(t+1\right)^2\right)\rightarrow"),
        new(Symbolic, "factor", Named("factor"), "Takes out common factors, with →: factor(6x² + 3x) → 3x·(2x + 1)", @"\operatorname{factor}\left(6\cdot t^2+3\cdot t\right)\rightarrow"),
        new(Symbolic, "solve", $@"\operatorname{{solve}}\left({Slot},{Slot}\right)\rightarrow", "Solves an equation for a name, with →: solve(a·x + b = 0, x) → −b/a; up to x³. Several linear equations together: solve([x + y = 3; x − y = 1], [x; y]) → [2; 1]", @"\operatorname{solve}\left(t^2-5\cdot t+6=0,t\right)\rightarrow"),
        new(Symbolic, "substitute", $@"\operatorname{{substitute}}\left({Slot},{Slot}={Slot}\right)\rightarrow", "Puts a value in for a name, with →: substitute(a·x², x = 2) → 4·a", @"\operatorname{substitute}\left(a\cdot t^2,t=2\right)\rightarrow"),
        new(Symbolic, "series", $@"\operatorname{{series}}\left({Slot},{Slot},{Slot}\right)\rightarrow", "Taylor series, with →: series(f, x, n) gives the terms up to x^(n−1) about 0; series(f, x = a, n) about a", @"\operatorname{series}\left(\exp\left(t\right),t,4\right)\rightarrow"),
        new(Symbolic, "collect", $@"\operatorname{{collect}}\left({Slot},{Slot}\right)\rightarrow", "Gathers the powers of a name, with →: collect(a·x + b·x + c, x) → (a + b)·x + c", @"\operatorname{collect}\left(a\cdot t+b\cdot t+c\cdot t^2,t\right)\rightarrow"),
        new(Symbolic, "parfrac", $@"\operatorname{{parfrac}}\left({Slot},{Slot}\right)\rightarrow", "Partial fractions, with →: parfrac(1/(x² − 1), x) → 1/2/(x − 1) − 1/2/(x + 1); denominators up to x³ with real roots", @"\operatorname{parfrac}\left(\frac{1}{t^2-1},t\right)\rightarrow"),
        new(Symbolic, "assume", $@"\operatorname{{assume}}\left({Slot},{Slot}\right)\rightarrow", "Works out with the sign of a name given, with →: assume(√(x²), x < 0) → −x; |x| opens by its sign", @"\operatorname{assume}\left(\sqrt{t^2},t<0\right)\rightarrow"),
        new(Symbolic, "float", $@"\operatorname{{float}}\left({Slot},{Slot}\right)\rightarrow", "Works out a → result as a number of so many digits: float(√2, 4) → 1.414", @"\operatorname{float}\left(\sqrt{2},4\right)\rightarrow"),
        new(Calculus, "lim", $@"\lim_{{{Slot}\to {Slot}}}{Slot}\rightarrow", "Limit, with →: lim x→0 sin(x)/x → 1; x→∞ for infinity", @"\lim_{t\to0}\frac{\sin\left(t\right)}{t}\rightarrow"),
        new(Calculus, "∫ dx", $@"\int {Slot}\,\mathrm{{d}}{Slot}\rightarrow", "Integral without limits, with →: its formula (an antiderivative)", @"\int t^2\,\mathrm{d}t\rightarrow"),

        .. GreekLetters(),

        new(Trigonometric, "sin", Call("sin"), "Sine; angles in radians, or with deg", @"\sin\left(30\deg\right)="),
        new(Trigonometric, "cos", Call("cos"), "Cosine; angles in radians, or with deg", @"\cos\left(60\deg\right)="),
        new(Trigonometric, "tan", Call("tan"), "Tangent; angles in radians, or with deg", @"\tan\left(45\deg\right)="),
        new(Trigonometric, "asin", Call("arcsin"), "Inverse sine, in radians", @"\arcsin\left(0.5\right)="),
        new(Trigonometric, "acos", Call("arccos"), "Inverse cosine, in radians", @"\arccos\left(0.5\right)="),
        new(Trigonometric, "atan", Call("arctan"), "Inverse tangent, in radians", @"\arctan\left(1\right)="),
        new(Trigonometric, "atan2", $@"\operatorname{{atan2}}\left({Slot},{Slot}\right)", "Angle of the point (x, y) from the x axis, from −π to π: atan2(x, y)", @"\operatorname{atan2}\left(-1,1\right)="),
        new(Trigonometric, "sec", Call("sec"), "Secant, 1/cos", @"\sec\left(60\deg\right)="),
        new(Trigonometric, "csc", Call("csc"), "Cosecant, 1/sin", @"\csc\left(30\deg\right)="),
        new(Trigonometric, "acot", Named("acot"), "Inverse cotangent, from 0 to π", @"\operatorname{acot}\left(1\right)="),
        new(Trigonometric, "sinh", Call("sinh"), "Hyperbolic sine", @"\sinh\left(1\right)="),
        new(Trigonometric, "cosh", Call("cosh"), "Hyperbolic cosine (e.g. a cable’s catenary)", @"\cosh\left(1\right)="),
        new(Trigonometric, "tanh", Call("tanh"), "Hyperbolic tangent", @"\tanh\left(1\right)="),
        new(Trigonometric, "asinh", Named("asinh"), "Inverse hyperbolic sine", @"\operatorname{asinh}\left(1\right)="),
        new(Trigonometric, "acosh", Named("acosh"), "Inverse hyperbolic cosine (from 1)", @"\operatorname{acosh}\left(2\right)="),
        new(Trigonometric, "atanh", Named("atanh"), "Inverse hyperbolic tangent (between −1 and 1)", @"\operatorname{atanh}\left(0.5\right)="),

        new(ExponentialAndLog, "exp", Call("exp"), "Exponential, eˣ", @"\exp\left(1\right)="),
        new(ExponentialAndLog, "ln", Call("ln"), "Natural logarithm", @"\ln\left(10\right)="),
        new(ExponentialAndLog, "log", Call("log"), "Logarithm to base 10", @"\log\left(1000\right)="),

        new(Numbers, "sqrt", $@"\sqrt{{{Slot}}}", "Square root", @"\sqrt{2}="),
        new(Numbers, "abs", $@"\left|{Slot}\right|", "Absolute value", @"\left|-2\right|="),
        new(Numbers, "min", $@"\min\left({Slot},{Slot}\right)", "Smallest of its arguments (any number, same units)", @"\min\left(2,3\right)="),
        new(Numbers, "max", $@"\max\left({Slot},{Slot}\right)", "Largest of its arguments (any number, same units)", @"\max\left(2,3\right)="),
        new(Numbers, "floor", Named("floor"), "Rounds a plain number down: floor(9.8) = 9. To use a length, divide it by its unit first", @"\operatorname{floor}\left(9.8\right)="),
        new(Numbers, "ceil", Named("ceil"), "Rounds a plain number up: ceil(9.2) = 10", @"\operatorname{ceil}\left(9.2\right)="),
        new(Numbers, "trunc", Named("trunc"), "Drops the decimals of a plain number: trunc(-9.8) = -9", @"\operatorname{trunc}\left(-9.8\right)="),
        new(Numbers, "round", Named("round"), "Rounds a plain number to the nearest whole number", @"\operatorname{round}\left(9.5\right)="),
        new(Numbers, "mod", $@"\operatorname{{mod}}\left({Slot},{Slot}\right)", "Remainder of the first argument divided by the second", @"\operatorname{mod}\left(7,3\right)="),
        new(Numbers, "sign", Named("sign"), "Sign: 1, 0 or −1 (of a value with any unit)", @"\operatorname{sign}\left(-3\right)="),
        new(Numbers, "gcd", $@"\gcd\left({Slot},{Slot}\right)", "Greatest common divisor of whole numbers", @"\gcd\left(12,18\right)="),
        new(Numbers, "lcm", $@"\operatorname{{lcm}}\left({Slot},{Slot}\right)", "Least common multiple of whole numbers", @"\operatorname{lcm}\left(4,6\right)="),
        new(SpecialFunctions, "Γ", $@"\Gamma\left({Slot}\right)", "Gamma function, Γ(n) = (n − 1)! (type Gamma)", @"\Gamma\left(5\right)="),
        new(SpecialFunctions, "erf", Named("erf"), "Error function (normal distribution: Φ(z) = (1 + erf(z/√2))/2)", @"\operatorname{erf}\left(1\right)="),
        new(SpecialFunctions, "erfc", Named("erfc"), "Complementary error function, 1 − erf", @"\operatorname{erfc}\left(1\right)="),
        new(ComplexNumbers, "Re", Named("Re"), "Real part of a complex number", @"\operatorname{Re}\left(3+4i\right)="),
        new(ComplexNumbers, "Im", Named("Im"), "Imaginary part of a complex number", @"\operatorname{Im}\left(3+4i\right)="),
        new(ComplexNumbers, "arg", Named("arg"), "Angle of a complex number, from −π to π; abs gives its size", @"\operatorname{arg}\left(3+4i\right)="),
        new(ComplexNumbers, "conj", Named("conj"), "Complex conjugate: the sign of the imaginary part changed", @"\operatorname{conj}\left(3+4i\right)="),
        new(TextFunctions, "concat", $@"\operatorname{{concat}}\left({Slot},{Slot}\right)", "Texts joined into one: concat(\"HEB \", num2str(300))", @"\operatorname{concat}\left(\text{""HEB ""},\operatorname{num2str}\left(300\right)\right)="),
        new(TextFunctions, "substr", $@"\operatorname{{substr}}\left({Slot},{Slot},{Slot}\right)", "Part of a text: substr(S, first position from 0, number of characters)", @"\operatorname{substr}\left(\text{""HEB 300""},0,3\right)="),
        new(TextFunctions, "strlen", Named("strlen"), "Number of characters in a text", @"\operatorname{strlen}\left(\text{""HEB 300""}\right)="),
        new(TextFunctions, "search", $@"\operatorname{{search}}\left({Slot},{Slot},{Slot}\right)", "Position of a text inside another from a starting position, counting from 0; −1 when absent", @"\operatorname{search}\left(\text{""HEB 300""},\text{""300""},0\right)="),
        new(TextFunctions, "num2str", Named("num2str"), "A plain number as a text (divide a value by its unit first)", @"\operatorname{num2str}\left(2.5\right)="),
        new(TextFunctions, "str2num", Named("str2num"), "The number written in a text", @"\operatorname{str2num}\left(\text{""2.5""}\right)="),

        new(Constants, "π", @"\pi", "π = 3.14159…, built in", @"2\cdot\pi="),
        new(Constants, "i", "1i", "The imaginary unit: write 3+4i or 3+4j (a number before i or j; i alone is a name)", @"(3+4i)\cdot1i="),
        new(Constants, "e", @"\exp\left(1\right)", "Euler's number e = 2.71828…, inserted as exp(1): OCP has no built-in e, so e stays free for your own variables", @"\exp\left(1\right)="),
        new(Constants, "g", @"9.80665\frac{m}{s^2}", "Standard gravity, inserted as the value 9.80665 m/s² (or write 1 g; the gram is gm)", @"9.80665\frac{m}{s^2}\cdot2kg="),
    ];

    public static IEnumerable<MathTemplate> InGroup(string group) => All.Where(t => t.Group == group);

    /// <summary>An empty matrix of the given size, for the Matrix menu's grid; Tab moves between its elements.</summary>
    public static string MatrixLatex(int rows, int columns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        var row = string.Join("&", Enumerable.Repeat(Slot, columns));
        return $@"\begin{{bmatrix}}{string.Join(@"\\", Enumerable.Repeat(row, rows))}\end{{bmatrix}}";
    }

    /// <summary>The units most used in structural calculations, first in the Unit list.</summary>
    public const string CommonUnits = "Common";

    /// <summary>The Unit list's first group: the units most used in structural calculations. A unit follows a number: 25 kN, 3.5 m.</summary>
    private static IReadOnlyList<MathTemplate> Common { get; } =
    [
        new("Length", "mm", "mm", "Millimetre", "5mm="),
        new("Length", "m", "m", "Metre", "5m="),
        new("Area", "mm²", "mm^2", "Square millimetre", "5mm^2="),
        new("Area", "m²", "m^2", "Square metre", "5m^2="),
        new("Second moment", "mm⁴", "mm^4", "Second moment of area", "5mm^4="),
        new("Force", "kN", "kN", "Kilonewton", "5kN="),
        new("Force", "N", "N", "Newton", "5N="),
        new("Line load", "kN/m", @"\frac{kN}{m}", "Kilonewton per metre", @"5\frac{kN}{m}="),
        new("Moment", "kN·m", @"kN\cdot m", "Kilonewton metre", @"5kN\cdot m="),
        new("Stress", "MPa", "MPa", "Megapascal (N/mm²)", "5MPa="),
        new("Stress", "kPa", "kPa", "Kilopascal (kN/m²)", "5kPa="),
        new("Stress", "GPa", "GPa", "Gigapascal, for moduli", "5GPa="),
        new("Mass", "kg", "kg", "Kilogram", "5kg="),
        new("Mass", "tonne", "tonne", "Tonne", "5tonne="),
        new("Angle", "deg", @"\deg", "Degree", @"5\deg="),
        new("Angle", "rad", "rad", "Radian", "5rad="),
    ];

    // Every unit, by quantity, as Mathcad lists them: (label shown, EngCal symbol, name). A
    // product such as kN·m is written as one, from the units it is made of.
    private static readonly (string Quantity, (string Label, string Symbol, string Name)[] Units)[] ByQuantity =
    [
        ("Acceleration", [("g", "g", "Standard gravity, 9.80665 m/s²")]),
        ("Activity", [("Bq", "Bq", "Becquerel")]),
        ("Amount of substance", [("mol", "mol", "Mole")]),
        ("Angle", [("°", "°", "Degree"), ("deg", "deg", "Degree"), ("DMS", "DMS", "Degrees, minutes and seconds: after = shows 12°30′15″"),
            ("rad", "rad", "Radian"), ("gon", "gon", "Gradian: a right angle is 100 gon"), ("grad", "grad", "Gradian, as gon"),
            ("rev", "rev", "Revolution, 2π rad"), ("sr", "sr", "Steradian")]),
        ("Area", [("acre", "acre", "Acre"), ("barn", "barn", "Barn, 10⁻²⁸ m²"), ("hectare", "hectare", "Hectare")]),
        ("Capacitance", [("F", "F", "Farad"), ("μF", "μF", "Microfarad"), ("nF", "nF", "Nanofarad"), ("pF", "pF", "Picofarad")]),
        ("Catalytic activity", [("katal", "katal", "Katal")]),
        ("Charge", [("C", "C", "Coulomb"), ("mC", "mC", "Millicoulomb"), ("μC", "μC", "Microcoulomb"), ("nC", "nC", "Nanocoulomb"), ("pC", "pC", "Picocoulomb")]),
        ("Conductance", [("S", "S", "Siemens")]),
        ("Current", [("A", "A", "Ampere"), ("kA", "kA", "Kiloampere"), ("mA", "mA", "Milliampere"), ("μA", "μA", "Microampere"), ("nA", "nA", "Nanoampere"), ("pA", "pA", "Picoampere")]),
        ("Dose", [("Gy", "Gy", "Gray"), ("Sv", "Sv", "Sievert")]),
        ("Electric potential", [("V", "V", "Volt"), ("kV", "kV", "Kilovolt"), ("mV", "mV", "Millivolt"), ("μV", "μV", "Microvolt"), ("nV", "nV", "Nanovolt"), ("pV", "pV", "Picovolt")]),
        ("Energy", [("J", "J", "Joule"), ("kJ", "kJ", "Kilojoule"), ("erg", "erg", "Erg"), ("cal", "cal", "Calorie (international)"), ("kcal", "kcal", "Kilocalorie"),
            ("cal15", "cal15", "Calorie at 15 °C"), ("cal20", "cal20", "Calorie at 20 °C"), ("mcal", "mcal", "Mean calorie"), ("tcal", "tcal", "Thermochemical calorie"),
            ("dcal", "dcal", "Dietetic calorie"), ("Btu", "Btu", "British thermal unit (international)"), ("BTU15", "BTU15", "Btu at 15 °C"), ("CBTU", "CBTU", "Canadian Btu"),
            ("IBTU", "IBTU", "ISO Btu"), ("mBTU", "mBTU", "Mean Btu"), ("tBTU", "tBTU", "Thermochemical Btu")]),
        ("Flow rate", [("cfm", "cfm", "Cubic feet per minute"), ("gpm", "gpm", "Gallons per minute"), ("mgd", "mgd", "Million gallons per day")]),
        ("Force", [("N", "N", "Newton"), ("kN", "kN", "Kilonewton"), ("MN", "MN", "Meganewton"), ("GN", "GN", "Giganewton"), ("TN", "TN", "Teranewton"),
            ("dyne", "dyne", "Dyne"), ("kgf", "kgf", "Kilogram-force"), ("tonnef", "tonnef", "Tonne-force"), ("lbf", "lbf", "Pound-force"), ("ozf", "ozf", "Ounce-force"),
            ("kip", "kip", "Kip, 1000 lbf"), ("tonf", "tonf", "Ton-force (US)")]),
        ("Force density", [("pcf", "pcf", "Pounds-force per cubic foot"), ("pci", "pci", "Pounds-force per cubic inch")]),
        ("Force per length", [("plf", "plf", "Pounds-force per foot"), ("klf", "klf", "Kips per foot"), ("kpi", "kpi", "Kips per inch")]),
        ("Frequency", [("Hz", "Hz", "Hertz"), ("kHz", "kHz", "Kilohertz"), ("MHz", "MHz", "Megahertz"), ("GHz", "GHz", "Gigahertz"), ("Hza", "Hza", "Angular hertz, 2π rad/s"), ("rpm", "rpm", "Revolutions per minute")]),
        ("Illuminance", [("lx", "lx", "Lux")]),
        ("Inductance", [("H", "H", "Henry"), ("mH", "mH", "Millihenry"), ("μH", "μH", "Microhenry")]),
        ("Length", [("m", "m", "Metre"), ("km", "km", "Kilometre"), ("cm", "cm", "Centimetre"), ("mm", "mm", "Millimetre"), ("μm", "μm", "Micrometre"), ("nm", "nm", "Nanometre"),
            ("in", "in", "Inch"), ("ft", "ft", "Foot"), ("yd", "yd", "Yard"), ("mi", "mi", "Mile"), ("nmi", "nmi", "Nautical mile"), ("mil", "mil", "Thousandth of an inch"),
            ("cubit", "cubit", "Cubit, 18 in"), ("furlong", "furlong", "Furlong"), ("Smoot", "Smoot", "Smoot, 67 in"), ("Angstrom", "Angstrom", "Ångström, 10⁻¹⁰ m"),
            ("a₀", "a_0", "Bohr radius"), ("FIF", "FIF", "Feet and inches: after = shows 5′ 3″")]),
        ("Luminous intensity", [("cd", "cd", "Candela"), ("lm", "lm", "Lumen")]),
        ("Money", [("¤", "¤", "Base currency")]),
        ("Magnetic field", [("Oe", "Oe", "Oersted")]),
        ("Magnetic flux", [("Wb", "Wb", "Weber")]),
        ("Magnetic flux density", [("T", "T", "Tesla"), ("G", "G", "Gauss")]),
        ("Mass", [("kg", "kg", "Kilogram"), ("gm", "gm", "Gram (g is gravity)"), ("mg", "mg", "Milligram"), ("tonne", "tonne", "Tonne"),
            ("lb", "lb", "Pound"), ("oz", "oz", "Ounce"), ("slug", "slug", "Slug"), ("ton", "ton", "Ton (US short ton)")]),
        ("Permeability", [("μ₀", "μ_0", "Magnetic constant")]),
        ("Permittivity", [("ε₀", "ε_0", "Electric constant")]),
        ("Power", [("W", "W", "Watt"), ("kW", "kW", "Kilowatt"), ("MW", "MW", "Megawatt"), ("mW", "mW", "Milliwatt"), ("μW", "μW", "Microwatt"), ("nW", "nW", "Nanowatt"),
            ("pW", "pW", "Picowatt"), ("hp", "hp", "Horsepower"), ("ehp", "ehp", "Electric horsepower"), ("hpUK", "hpUK", "UK horsepower"), ("bhp", "bhp", "Boiler horsepower"),
            ("mhp", "mhp", "Metric horsepower"), ("hhp", "hhp", "Water horsepower")]),
        ("Pressure", [("Pa", "Pa", "Pascal"), ("kPa", "kPa", "Kilopascal"), ("MPa", "MPa", "Megapascal"), ("GPa", "GPa", "Gigapascal"), ("bar", "bar", "Bar"),
            ("atm", "atm", "Atmosphere"), ("torr", "torr", "Torr"), ("in_Hg", "in_Hg", "Inches of mercury"), ("psi", "psi", "Pounds-force per square inch"),
            ("ksi", "ksi", "Kips per square inch"), ("psf", "psf", "Pounds-force per square foot"), ("ksf", "ksf", "Kips per square foot")]),
        ("Resistance", [("Ω", "Ω", "Ohm"), ("kΩ", "kΩ", "Kiloohm"), ("MΩ", "MΩ", "Megaohm")]),
        ("Resolution", [("dpi", "dpi", "Dots per inch")]),
        ("Temperature", [("°C", "°C", "Degree Celsius: a temperature, 20 °C is 293.15 K"), ("°F", "°F", "Degree Fahrenheit: a temperature"),
            ("K", "K", "Kelvin"), ("R", "R", "Rankine"), ("Δ°C", "Δ°C", "A difference of 1 °C"), ("Δ°F", "Δ°F", "A difference of 1 °F")]),
        ("Time", [("s", "s", "Second"), ("ms", "ms", "Millisecond"), ("μs", "μs", "Microsecond"), ("ns", "ns", "Nanosecond"), ("ps", "ps", "Picosecond"),
            ("min", "min", "Minute"), ("hr", "hr", "Hour"), ("day", "day", "Day"), ("fortnight", "fortnight", "Fortnight"), ("yr", "yr", "Year"),
            ("hhmmss", "hhmmss", "Hours, minutes and seconds: after = shows 1:02:03")]),
        ("Torque", [("N·m", "N*m", "Newton metre"), ("N·cm", "N*cm", "Newton centimetre"), ("N·mm", "N*mm", "Newton millimetre"), ("kN·m", "kN*m", "Kilonewton metre"),
            ("kN·cm", "kN*cm", "Kilonewton centimetre"), ("ft·kip", "ft*kip", "Foot kip"), ("ft·lbf", "ft*lbf", "Foot pound-force"), ("in·kip", "in*kip", "Inch kip"),
            ("in·lbf", "in*lbf", "Inch pound-force"), ("in·ozf", "in*ozf", "Inch ounce-force")]),
        ("Velocity", [("kph", "kph", "Kilometres per hour"), ("mph", "mph", "Miles per hour"), ("knot", "knot", "Knot"), ("c", "c", "Speed of light")]),
        ("Viscosity", [("poise", "poise", "Poise"), ("stokes", "stokes", "Stokes")]),
        ("Volume", [("L", "L", "Litre"), ("mL", "mL", "Millilitre"), ("gal", "gal", "Gallon (US)"), ("galUK", "galUK", "Gallon (UK)"), ("fl_oz", "fl_oz", "Fluid ounce (US)"),
            ("acre·ft", "acre*ft", "Acre foot")]),
    ];

    // A unit's LaTeX: its symbol in roman, Greek letters as commands, the degree sign as one,
    // products with a dot.
    private static string UnitLatex(string symbol) => string.Join(@"\cdot ", symbol.Split('*').Select(part => part switch
    {
        "°" => @"\degree",
        ['Δ', '°', var scale] => $@"\Delta\degree\mathrm{{{scale}}}",
        ['°', var scale] => $@"\degree\mathrm{{{scale}}}",
        _ => $@"\mathrm{{{part.Replace("μ", @"\mu ").Replace("Ω", @"\Omega ").Replace("Δ", @"\Delta ").Replace("ε", @"\varepsilon ")}}}",
    }));

    /// <summary>The Unit list: the common units, then every unit by quantity, as Mathcad lists them.</summary>
    public static IReadOnlyList<(string Name, IReadOnlyList<MathTemplate> Units)> UnitGroups { get; } =
    [
        (CommonUnits, Common),
        .. ByQuantity.Select(q => (q.Quantity, (IReadOnlyList<MathTemplate>)q.Units
            .Select(u => new MathTemplate(q.Quantity, u.Label, UnitLatex(u.Symbol), u.Name, $"5{UnitLatex(u.Symbol)}="))
            .ToList())),
    ];

    /// <summary>Every unit template, once for each group it is in.</summary>
    public static IReadOnlyList<MathTemplate> Units { get; } = UnitGroups.SelectMany(g => g.Units).ToList();

    private static string Call(string name) => $@"\{name}\left({Slot}\right)";

    private static string Named(string name) => $@"\operatorname{{{name}}}\left({Slot}\right)";

    private static IEnumerable<MathTemplate> GreekLetters()
    {
        (string Name, string Symbol)[] letters =
        [
            ("alpha", "α"), ("beta", "β"), ("gamma", "γ"), ("delta", "δ"), ("varepsilon", "ε"), ("eta", "η"),
            ("theta", "θ"), ("kappa", "κ"), ("lambda", "λ"), ("mu", "μ"), ("nu", "ν"), ("xi", "ξ"), ("rho", "ρ"),
            ("sigma", "σ"), ("tau", "τ"), ("phi", "φ"), ("chi", "χ"), ("psi", "ψ"), ("omega", "ω"),
            ("Gamma", "Γ"), ("Delta", "Δ"), ("Theta", "Θ"), ("Lambda", "Λ"), ("Sigma", "Σ"), ("Phi", "Φ"),
            ("Psi", "Ψ"), ("Omega", "Ω"),
        ];
        return letters.Select(l => new MathTemplate(Greek, l.Symbol, $@"\{l.Name}", $"{l.Name} (type {l.Name})", $@"\{l.Name}\coloneq2"));
    }

    /// <summary>
    /// The variables and functions the worksheet defines, in reading order, each with the
    /// LaTeX of its name as written, for the ribbon's variable list.
    /// </summary>
    public static IReadOnlyList<(string Name, string Latex)> DefinedNames(WorksheetDocument document)
    {
        var names = new List<(string Name, string Latex)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var region in document.InEvaluationOrder().Where(r => r.Kind == RegionKind.Math))
        {
            var split = region.Content.IndexOf(@"\coloneq", StringComparison.Ordinal);
            if (split <= 0 || LatexTranslator.Translate(region.Content).Text is not { } text)
                continue;
            var match = DefinedName().Match(text);
            if (!match.Success || !seen.Add(match.Groups["name"].Value))
                continue;
            // A function is inserted as its name with empty argument slots.
            var latex = region.Content[..split];
            var parenthesis = latex.IndexOf(@"\left(", StringComparison.Ordinal);
            if (parenthesis > 0)
            {
                var arguments = match.Groups["args"].Value.Count(c => c == ',') + 1;
                latex = $@"{latex[..parenthesis]}\left({string.Join(",", Enumerable.Repeat(Slot, arguments))}\right)";
            }
            names.Add((match.Groups["name"].Value, latex));
        }
        return names;
    }

    [GeneratedRegex(@"^(?<name>\p{L}[\p{L}\p{N}_]*)\s*(\((?<args>[^)]*)\))?\s*:=")]
    private static partial Regex DefinedName();
}
