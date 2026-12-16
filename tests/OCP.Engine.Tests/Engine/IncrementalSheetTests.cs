using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

public class IncrementalSheetTests
{
    private static readonly string[] Base = ["a := 1", "b := a * 2", "c := 5", "d := b + 1"];

    private static Sheet Loaded(params string[] lines)
    {
        var sheet = new Sheet();
        sheet.Update(lines);
        return sheet;
    }

    [Fact]
    public void The_first_update_evaluates_every_line()
    {
        var sheet = Loaded(Base);

        Assert.Equal([1, 2, 3, 4], sheet.LastEvaluatedLines);
    }

    [Fact]
    public void An_edit_re_evaluates_the_line_and_its_dependants_only()
    {
        var sheet = Loaded(Base);

        var results = sheet.Update(["a := 2", "b := a * 2", "c := 5", "d := b + 1"]);

        Assert.Equal([1, 2, 4], sheet.LastEvaluatedLines);
        Assert.Equal(5, results[3].Value!.Value.Magnitude);
    }

    [Fact]
    public void An_edit_that_keeps_the_value_stops_propagating()
    {
        var sheet = Loaded(Base);

        sheet.Update(["a := 1.0", "b := a * 2", "c := 5", "d := b + 1"]);

        Assert.Equal([1], sheet.LastEvaluatedLines);
    }

    [Fact]
    public void An_unrelated_edit_re_evaluates_only_that_line()
    {
        var sheet = Loaded(Base);

        sheet.Update(["a := 1", "b := a * 2", "c := 6", "d := b + 1"]);

        Assert.Equal([3], sheet.LastEvaluatedLines);
    }

    [Fact]
    public void An_inserted_redefinition_affects_only_lines_below_that_use_it()
    {
        var sheet = Loaded(Base);

        var results = sheet.Update(["a := 1", "b := a * 2", "a := 10", "c := 5", "d := b + 1"]);

        Assert.Equal([3], sheet.LastEvaluatedLines);
        Assert.Equal(DiagnosticCode.Redefinition, Assert.Single(results[2].Diagnostics).Code);
        Assert.Equal(3, results[4].Value!.Value.Magnitude);

        results = sheet.Update(["a := 1", "b := a * 2", "a := 10", "c := 5", "d := b + 1", "a ="]);

        Assert.Equal([6], sheet.LastEvaluatedLines);
        Assert.Equal(10, results[5].Value!.Value.Magnitude);
    }

    [Fact]
    public void Several_edits_in_one_update_re_evaluate_the_whole_changed_block()
    {
        var sheet = Loaded(Base);

        var results = sheet.Update(["a := 1", "b := a * 2", "a := 10", "c := 5", "d := b + 1", "a ="]);

        // Lines 3 to 6 differ as one block, so c and d are re-evaluated too: correct, if not minimal.
        Assert.Equal([3, 4, 5, 6], sheet.LastEvaluatedLines);
        Assert.Equal(10, results[5].Value!.Value.Magnitude);
    }

    [Fact]
    public void Deleting_a_definition_updates_the_lines_that_used_it()
    {
        var sheet = Loaded(Base);

        var results = sheet.Update(["a := 1", "c := 5", "d := b + 1"]);

        Assert.Equal([3], sheet.LastEvaluatedLines);
        Assert.Equal(DiagnosticCode.UndefinedVariable, Assert.Single(results[2].Diagnostics).Code);
    }

    [Fact]
    public void Changing_a_value_a_function_uses_updates_its_calls()
    {
        var sheet = Loaded("k := 2", "f(x) := k * x", "y := f(3)", "z := 1");

        var results = sheet.Update(["k := 3", "f(x) := k * x", "y := f(3)", "z := 1"]);

        Assert.Equal([1, 2, 3], sheet.LastEvaluatedLines);
        Assert.Equal(9, results[2].Value!.Value.Magnitude);
    }

    [Fact]
    public void Changing_display_units_reformats_without_re_evaluating()
    {
        var sheet = Loaded("F := 12000 N", "M := F * 2 m", "σ := 9e6 Pa", "b := 0.3 m", "m_s := 5 kg", "r := 0.5");

        sheet.Preferences = UnitPreferences.Structural;
        var results = sheet.Results;

        Assert.Equal(
            [("kN", 12.0), ("kN*m", 24.0), ("MPa", 9.0), ("mm", 300.0), ("kg", 5.0), ("", 0.5)],
            results.Select(r => (r.DisplayUnit!.Symbol, Math.Round(r.DisplayMagnitude!.Value, 9))));
        Assert.Equal(12_000, results[0].Value!.Value.Magnitude);   // values are unchanged
    }

    [Fact]
    public void Random_edits_give_the_same_results_as_evaluating_from_scratch()
    {
        string[] pool =
        [
            "a := 2", "a := 3", "a := 2.0", "a := 5 mm", "b := a * 2", "b := (", "c := b + a",
            "c := 1 / (a - 2)", "f(x) := x * a", "f(x) := x + b", "d := f(b)", "e := 1 m", "e = mm",
            "e = kN", "a + c =", "", "g(x, y) := f(x) + y", "g(1, c) =", "max(a, b) =", "π := 3",
            "sqrt(b) =", "a =", "f(2) =", "x := c * e", "x = m",
        ];
        var random = new Random(20261028);
        var lines = Enumerable.Range(0, 8).Select(_ => pool[random.Next(pool.Length)]).ToList();
        var sheet = new Sheet();

        for (var step = 0; step < 500; step++)
        {
            var position = random.Next(lines.Count + 1);
            switch (random.Next(4))
            {
                case 0 when lines.Count > 0:
                    lines.RemoveAt(Math.Min(position, lines.Count - 1));
                    break;
                case 1:
                    lines.Insert(position, pool[random.Next(pool.Length)]);
                    break;
                default:
                    if (lines.Count == 0)
                        lines.Add(pool[random.Next(pool.Length)]);
                    else
                        lines[Math.Min(position, lines.Count - 1)] = pool[random.Next(pool.Length)];
                    break;
            }

            var incremental = sheet.Update(lines);
            var fromScratch = SheetEvaluator.Evaluate(lines);

            Assert.Equal(Describe(fromScratch), Describe(incremental));
        }
    }

    private static List<string> Describe(IReadOnlyList<LineResult> results) =>
        results.Select(r => $"{r.LineNumber}|{r.Kind}|{r.Name}|{r.Value}|{r.DisplayUnit?.Symbol}|{string.Join(";", r.Diagnostics)}").ToList();
}
