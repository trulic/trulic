using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The keyword of a verify row's comparison as the source wrote it, which
/// the formatter writes back. The docs read the row from the doc model
/// (<c>DocExpected</c>), which keeps the same spelling (#744; local review N6).
/// </summary>
internal static class VerifyExpectationFormatter
{
    /// <summary>
    /// The keyword of a comparison row as written: <c>is</c> or
    /// <c>is not</c> for a row spelled with <c>is</c>, else its operator.
    /// </summary>
    public static string Keyword(VerifyExpectation expected) => expected switch
    {
        { SpelledIs: true, ComparisonOp: "==" } => "is",
        { SpelledIs: true, ComparisonOp: "!=" } => "is not",
        _ => expected.ComparisonOp,
    };
}
