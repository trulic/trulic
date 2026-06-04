namespace Trulic.Compiler.Ast;

/// <summary>
/// Recognizes leading-operator comparison patterns (<c>&gt; 10</c>,
/// <c>&lt;= 100</c>) shared by <c>table</c> rows and <c>match</c> arms (#289).
/// The parser (<c>ParseComparisonPattern</c>) synthesizes these as a
/// <see cref="BinaryExpr"/> with a synthetic <c>_</c> left operand and one of
/// the four relational operators. Only those four — never <c>==</c>/<c>!=</c>,
/// arithmetic, or any other binary — count, so analysis, code gen, and
/// formatting don't misclassify a user-authored binary such as <c>_ + 1</c>
/// or <c>_ == 1</c> as a comparison predicate.
/// </summary>
public static class ComparisonPatterns
{
    /// <summary>The relational operators a leading-operator pattern may use.</summary>
    public static bool IsRelationalOperator(string op) =>
        op is "<" or "<=" or ">" or ">=";

    /// <summary>True when <paramref name="pattern"/> is a leading-operator
    /// comparison pattern: a binary whose left operand is the synthetic <c>_</c>
    /// placeholder and whose operator is relational.</summary>
    public static bool IsLeadingOperatorPattern(AstNode pattern) =>
        pattern is BinaryExpr { Left: IdentifierExpr { Name: "_" } } b
        && IsRelationalOperator(b.Operator);
}
