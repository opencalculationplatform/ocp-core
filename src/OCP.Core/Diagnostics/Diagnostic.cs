namespace OCP.Core.Diagnostics;

public enum DiagnosticSeverity
{
    /// <summary>The line has no result.</summary>
    Error,

    /// <summary>The line has a result, but something about it deserves attention.</summary>
    Warning,
}

/// <summary>
/// A problem found while parsing or evaluating user input. User errors are reported as
/// diagnostics rather than exceptions so the worksheet can show all of them in place.
/// </summary>
public sealed record Diagnostic(
    DiagnosticCode Code,
    string Message,
    TextSpan Span,
    DiagnosticSeverity Severity = DiagnosticSeverity.Error)
{
    public bool IsError => Severity == DiagnosticSeverity.Error;

    public override string ToString() => $"{Severity} {Code} {Span}: {Message}";
}
