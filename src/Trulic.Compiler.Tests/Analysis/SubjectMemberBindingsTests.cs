using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SubjectMemberBindingsTests
{
    private static readonly ISet<string> SubjectFields =
        new HashSet<string>(["Priority", "Flags"], StringComparer.Ordinal);

    [Theory]
    [InlineData("Priority > 0", 1)]
    [InlineData("Flags.Level > 0", 1)]
    [InlineData("[1].map(Priority => Priority)", 0)]
    [InlineData("match value { Some(Some(Priority)) => Priority > 0 }", 0)]
    public void Collect_UsesBinderScopeForBareAndQualifiedHeads(
        string source,
        int expectedBoundHeads)
    {
        var module = TrulicParser.Parse("module Test.SubjectMembers");
        var expression = TrulicParser.ParseExpression(source);
        var bindings = SubjectMemberBindings.Collect(
            expression, SubjectFields, ModuleAnalysis.Build(module));
        var candidates = DescendantsAndSelf(expression)
            .Where(node => HeadOf(node) is "Priority" or "Flags")
            .ToList();

        Assert.Equal(expectedBoundHeads, candidates.Count(bindings.Contains));
    }

    [Fact]
    public void Collect_ReportsPatternBindingAtCallTarget()
    {
        var module = TrulicParser.Parse("module Test.SubjectMembers");
        var expression = TrulicParser.ParseExpression(
            "match Some(true) { Some(Ready) => Ready(), None => false }");
        var bindings = SubjectMemberBindings.Collect(
            expression,
            new HashSet<string>(["Ready"], StringComparer.Ordinal),
            ModuleAnalysis.Build(module));
        var target = DescendantsAndSelf(expression)
            .OfType<CallExpr>()
            .Select(call => call.Target)
            .Single();

        Assert.True(bindings.IsLexicallyBound(target));
        Assert.False(bindings.Contains(target));
    }

    private static string? HeadOf(AstNode node) => node switch
    {
        IdentifierExpr identifier => identifier.Name,
        QualifiedIdentifierExpr { Parts.Count: > 0 } qualified => qualified.Parts[0],
        _ => null,
    };

    private static IEnumerable<AstNode> DescendantsAndSelf(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var descendant in DescendantsAndSelf(child))
                yield return descendant;
    }
}
