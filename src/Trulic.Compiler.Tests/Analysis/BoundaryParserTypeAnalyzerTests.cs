using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for the boundary-parser field-type check (TRULIC2052): a field typed
/// as a generic instantiation whose type argument is a container or type
/// parameter can't have an element parser composed, so it's rejected in Trulic
/// rather than as a downstream C# <c>#error</c> from the generated parser.
/// </summary>
public class BoundaryParserTypeAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        BoundaryParserTypeAnalyzer.Analyze(new[] { TrulicParser.Parse(source) })
            .Select(md => md.Diagnostic)
            .ToList();

    private static List<Diagnostic> AnalyzeModules(params string[] sources) =>
        BoundaryParserTypeAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList())
            .Select(md => md.Diagnostic)
            .ToList();

    private const string Fixture = """
        module Test.Gen

        shape Order { Id: String }

        shape Page<T> {
          Items: List<T>
          Total: Integer
        }

        shape Bad { Items: Page<List<Order>> }
        shape GoodGeneric { Items: Page<Order> }
        shape GoodContainer { Items: List<Order> }
        """;

    [Fact]
    public void NonComposableGenericArg_IsReportedAtTheField()
    {
        var diagnostics = Analyze(Fixture)
            .Where(d => d.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();

        var only = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Contains("Page<List<Order>>", only.Message);
        Assert.Contains("List<Order>", only.Message);
    }

    [Fact]
    public void ComposableGenericAndPlainContainer_AreNotReported()
    {
        // Page<Order> (composable element) and List<Order> (parsed structurally)
        // must not trip the check — only the nested-container instantiation does.
        var byField = Analyze(Fixture)
            .Where(d => d.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();
        Assert.DoesNotContain(byField, d => d.Message.Contains("GoodGeneric") || d.Message.Contains("GoodContainer"));
    }

    [Fact]
    public void NonComposableGenericAliasBase_IsReported()
    {
        var diagnostics = Analyze("""
            module Test.AliasGen
            shape Order { Id: String }
            shape Page<T> {
              Items: List<T>
              Total: Integer
            }
            type Bad: Page<List<Order>>
            type Good: Page<Order>
            """)
            .Where(d => d.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();

        var only = Assert.Single(diagnostics);
        Assert.Contains("Alias 'Bad'", only.Message);
        Assert.Contains("List<Order>", only.Message);
    }

    [Fact]
    public void GenericTypeUsingItsOwnTypeParameter_IsNotReported()
    {
        // Page<T>'s own `items: List<T>` references the type parameter, which is
        // threaded as an element-parser delegate — not an unsupported type.
        var diagnostics = Analyze("""
            module Test.Gen2
            shape Box<T> {
              Item: T
              Inner: List<T>
            }
            """)
            .Where(d => d.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void GenericArity_FollowsTheSelectivelyImportedDeclaration()
    {
        var diagnostics = AnalyzeModules(
            """
            module Test.ParserOwner
            shape Parcel<T> { Value: T }
            """,
            """
            module Test.ParserUse
            import Test.ParserOwner { Parcel }
            shape Bad { Value: Parcel<List<String>> }
            shape Good { Value: Parcel<String> }
            """,
            """
            module Test.ParserUnrelated
            type Parcel: String
            """)
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.BoundaryParserUnsupportedType)
            .ToList();

        var only = Assert.Single(diagnostics);
        Assert.Equal(3, only.Location.Line);
        Assert.Equal(13, only.Location.Column);
        Assert.Equal(
            "Field 'Value' has type 'Parcel<List<String>>', whose boundary parser cannot be generated: "
            + "the generic type argument 'List<String>' is a container or type parameter, "
            + "which is not composable as an element parser.",
            only.Message);
    }
}
