namespace OCP.Core.Diagnostics;

/// <summary>
/// Stable identifiers for problems found in user input. Codes are part of the public
/// contract: tests and the UI rely on them, so existing values must not be renumbered.
/// </summary>
public enum DiagnosticCode
{
    // Syntax (1xx)
    EmptyExpression = 100,
    UnexpectedCharacter = 101,
    InvalidNumber = 102,
    UnexpectedToken = 103,
    MissingClosingParenthesis = 104,
    ExpressionTooLong = 105,
    ExpressionTooDeep = 106,
    UnknownUnit = 107,
    InvalidUnitExponent = 108,
    DuplicateParameter = 109,
    UnsupportedNotation = 110,

    // Evaluation (2xx)
    UndefinedVariable = 200,
    DivisionByZero = 201,
    NonFiniteResult = 202,
    DimensionMismatch = 203,
    DimensionedExponent = 204,
    NonRationalExponent = 205,
    DisplayUnitMismatch = 206,
    UndefinedFunction = 207,
    NotAFunction = 208,
    FunctionUsedAsValue = 209,
    WrongArgumentCount = 210,
    CallDepthExceeded = 211,
    EvaluationTooComplex = 212,
    FunctionEvaluationFailed = 213,
    InvalidArgument = 214,

    // Warnings (3xx)
    Redefinition = 300,
    HidesBuiltIn = 301,
}
