using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SubjectMemberBindingsTests
{
    private static readonly IReadOnlyDictionary<string, TypeRef> SubjectFields = Members("Priority", "Flags");

    private static Dictionary<string, TypeRef> Members(params string[] names) =>
        names.ToDictionary(name => name, name => TypeRef.Simple("Integer"), StringComparer.Ordinal);

    [Theory]
    [InlineData("Priority > 0", 1)]
    [InlineData("Flags.Level > 0", 1)]
    [InlineData("[1].map(Priority => Priority)", 0)]
    // A PascalCase name in a pattern is a case and binds nothing (#1241,
    // D16), so the body reads the subject's field.
    [InlineData("match value { Some(Some(Priority)) => Priority > 0 }", 1)]
    [InlineData("match value { Some(Some(priority)) => Priority > 0 }", 1)]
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
            "match Some(true) { Some(ready) => ready(), None => false }");
        var bindings = SubjectMemberBindings.Collect(
            expression,
            Members("ready"),
            ModuleAnalysis.Build(module));
        var target = DescendantsAndSelf(expression)
            .OfType<CallExpr>()
            .Select(call => call.Target)
            .Single();

        Assert.True(bindings.IsLexicallyBound(target));
        Assert.False(bindings.Contains(target));
    }

    [Theory]
    [InlineData("Some(ready)")]
    [InlineData("Some(Some(ready))")]
    [InlineData("Some(Some(Ready) ready)")]
    public void ArmBindingIdentifiers_ReturnsTheRecursiveDefinitionNode(string pattern)
    {
        var source = $"match value {{ {pattern} => ready, None => false }}";
        var match = Assert.IsType<MatchExpr>(TrulicParser.ParseExpression(source));

        var binding = Assert.Single(ExpressionTypes.ArmBindingIdentifiers(match.Arms[0].Pattern));

        Assert.Equal("ready", binding.Name);
        Assert.Equal(1, binding.Location.Line);
        Assert.Equal(source.IndexOf("ready", StringComparison.Ordinal) + 1, binding.Location.Column);
    }

    /// <summary>A PascalCase name in a pattern is a case at any depth
    /// (#1241, D16): it binds nothing.</summary>
    [Theory]
    [InlineData("Some(Ready)")]
    [InlineData("Some(Some(Ready))")]
    [InlineData("Ready")]
    public void ArmBindingIdentifiers_BindsNothingForACase(string pattern)
    {
        var match = Assert.IsType<MatchExpr>(
            TrulicParser.ParseExpression($"match value {{ {pattern} => 1, _ => 0 }}"));

        Assert.Empty(ExpressionTypes.ArmBindingIdentifiers(match.Arms[0].Pattern));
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
