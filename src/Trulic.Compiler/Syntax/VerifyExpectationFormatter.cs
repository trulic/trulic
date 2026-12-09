using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Syntax;

internal static class VerifyExpectationFormatter
{
    public static string Keyword(VerifyExpectation expected) => expected switch
    {
        { SpelledIs: true, ComparisonOp: "==" } => "is",
        { SpelledIs: true, ComparisonOp: "!=" } => "is not",
        _ => expected.ComparisonOp,
    };
}
