using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TagPolicyTests
{
    [Fact]
    public void ProtectionFollowsTheDeclaration()
    {
        var modules = new[] { "Secret", "Contact", "Contact", "Other" }.Select((name, i) =>
            TrulicParser.Parse($$"""
                module Test.M{{i}}
                tag {{name}} {{(i == 2 ? "redacts" : "")}}
                @{{name}}
                pure Check(x: Integer): Boolean { return x > 42 }
                """)).ToArray();
        var bound = HirBinder.Bind(modules);
        Assert.Equal(["Test.M2.Check"], DocRedaction.ForBoundModules(bound).Implementations.Order());
    }

    [Fact]
    public void AnImportedTagProtectsADecision()
    {
        var result = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Policy\ntag PrivateRule redacts"),
            TrulicParser.Parse("""
                module Orders [#Fee]
                import Policy { PrivateRule }
                @PrivateRule
                [#Fee]: "Charge?"
                """)]);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.True(Assert.Single(result.Decisions.Entries).Restricted);
    }

    [Theory]
    [InlineData("", "TRULIC2047")]
    [InlineData("tag Secret", "TRULIC2233")]
    public void InvalidDecisionTagsKeepTheQuestionPrivate(string declaration, string code)
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Policy [#Fee]
            {{declaration}}
            @Secret
            [#Fee]: "Charge?"
            """)]);
        var failure = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((code, 3), (failure.Code, failure.Location.Line));
        Assert.True(Assert.Single(result.Decisions.Entries).Restricted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PropagationAndRedactionAreIndependent(bool import)
    {
        const string tags = """
            tag Secret
            tag PII propagates
            tag Local redacts
            tag Contact propagates redacts
            """;
        var module = TrulicParser.Parse($$"""
            module App
            {{(import ? "import Policy" : tags)}}
            shape Log { Label: String }
            pure Show(s: @Secret String, p: @PII String, l: @Local String, c: @Contact String): Log {
                return Log { Label: s + p + l + c }
            }
            """);
        ParsedModule[] modules = import ? [TrulicParser.Parse("module Policy\n" + tags), module] : [module];
        var bound = HirBinder.Bind(modules);
        var app = bound.Single(m => m.Name == "App");
        var function = app.DeclarationsOf<BoundFunctionDecl>().Single();
        Assert.Equal(["c", "l"], DocRowDisclosure.RedactingParameters(function, DocRedaction.ForBoundModules(bound).Tags).Order());
        Assert.Equal([
            "Propagating tag '@Contact' on data flows into field 'Label' of 'Log' which is not tagged with '@Contact'",
            "Propagating tag '@PII' on data flows into field 'Label' of 'Log' which is not tagged with '@PII'"
        ], TaintAnalyzer.Analyze(app).Select(d => d.Message));
    }

    [Fact]
    public void CheckEventPayloadsAndNestedHelperArguments()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Analytics
            tag Contact propagates blocks [Public]
            tag Public
            union Metric { Viewed(@Public Label: String) }
            shape Pair { Left: String, Right: String }
            pure Forward(p: Pair): Metric { return Metric.Viewed(p.Left) }
            pure Read(x: @Contact String): Metric { return Forward(Pair { Left: x, Right: "ok" }) }
            pure Skip(x: @Contact String): Metric { return Forward(Pair { Left: "ok", Right: x }) }
            pure Named(x: @Contact String): Metric { return Metric.Viewed { Label: x } }
            pure Emit(x: @Contact String): Boolean {
                emit Metric.Viewed(x)
                return true
            }
            """)]);
        Assert.Equal([7, 9, 11], result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001")
            .Select(d =>
            {
                Assert.Equal(("TRULIC2235", "Tag '@Contact' blocks flow to '@Public' on 'Metric.Viewed.Label'."), (d.Code, d.Message));
                return d.Location.Line;
            }).Order());
    }

    [Fact]
    public void DestinationContractAppliesInsideHelpersAndAtACall()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Review.Blocks
            tag Home propagates blocks [Away]
            tag Away
            union Metric { Viewed(@Away @Home Label: String) }
            pure Destination(x: @Away String): String { return x }
            pure Build(label: String): Metric { return Metric.Viewed(label.Trim) }
            pure Route(x: @Home String): String { return Destination(x) }
            pure Track(x: @Home String): Metric { return Build(x) }
            pure Fixed(x: @Home String): Metric { return Build(x == "" ? "a" : "b") }
            """)]);
        Assert.Equal([
            ("TRULIC2235", 7, "Tag '@Home' blocks flow to '@Away' on 'Destination.x'."),
            ("TRULIC2235", 8, "Tag '@Home' blocks flow to '@Away' on 'Metric.Viewed.Label'.")
        ], analysis.Diagnostics.Where(d => d.Code.StartsWith("TRULIC2", StringComparison.Ordinal))
            .OrderBy(d => d.Location.Line).Select(d => (d.Code, d.Location.Line, d.Message)));
    }

    [Fact]
    public void DestinationsUseTheDeclarationInTheSourceModule()
    {
        var result = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Tags\ntag Analytics"),
            TrulicParser.Parse("""
                module Data
                import Tags { Analytics }
                tag Contact propagates redacts blocks [Analytics]
                shape Customer { @Contact Email: String, Name: String }
                shape Envelope { Customers: List<Customer> }
                shape Log { @Analytics @Contact Label: String }
                union Metric { Viewed(@Analytics Label: String) }
                pure Send(data: @Analytics Envelope): Envelope { return data }
                """),
            TrulicParser.Parse("""
                module App
                import Data { Customer, Envelope, Log, Metric, Send }
                tag Analytics
                pure Track(c: Customer): Metric { return Metric.Viewed(c.Email.Trim) }
                pure Update(c: Customer, log: Log): Log { return log with { Label: c.Email } }
                pure Store(e: Envelope): Envelope { return Send(e) }
                pure Name(c: Customer): Metric { return Metric.Viewed(c.Name) }
                pure Other(c: Customer): String { return Local(c.Email) }
                pure Local(x: @Analytics String): String { return x }
                """)]);
        Assert.Equal([
            ("TRULIC2235", 4, "Tag '@Contact' blocks flow to '@Analytics' on 'Metric.Viewed.Label'."),
            ("TRULIC2235", 5, "Tag '@Contact' blocks flow to '@Analytics' on 'Log.Label'."),
            ("TRULIC2235", 6, "Tag '@Contact' blocks flow to '@Analytics' on 'Send.data'.")
        ], result.Diagnostics.Where(d => d.Code.StartsWith("TRULIC2", StringComparison.Ordinal))
            .OrderBy(d => d.Location.Line).Select(d => (d.Code, d.Location.Line, d.Message)));
    }

    [Fact]
    public void RestrictionsApplyToReturnsAndDeepUpdates()
    {
        var input = TrulicParser.Parse("""
            module Test
            tag Contact propagates blocks [Analytics, Export]
            tag Analytics
            tag Export
            shape Item { @Analytics Label: String }
            shape Batch { Items: List<Item> }
            pure Publish(email: @Contact String): @Export @Contact String { return email }
            pure Update(b: Batch, email: @Contact String): Batch {
                return b with { Items[0].Label: email }
            }
            """);
        var symbols = new SymbolTable(input.Name);
        symbols.Register(input);
        Assert.Equal([
            ("TRULIC2235", 7, "Tag '@Contact' blocks flow to '@Export' on 'Publish.return'."),
            ("TRULIC2235", 9, "Tag '@Contact' blocks flow to '@Analytics' on 'Item.Label'.")
        ], TaintAnalyzer.Analyze(input, symbols).Select(d => (d.Code, d.Location.Line, d.Message)));
    }

    [Fact]
    public void OnlyAnExternWithADeclaredContractCanRemoveARestriction()
    {
        var result = SemanticAnalyzer.Analyze([
            TrulicParser.Parse("""
                module Policy
                tag Contact propagates blocks [Analytics]
                tag Analytics
                tag Public
                """),
            TrulicParser.Parse("""
                extern module Privacy impl "Privacy.impl.cs"
                import Policy
                extern Mask(x: @Contact String): @Public String
                extern Opaque(x: String): String
                """),
            TrulicParser.Parse("""
                module App
                import Policy
                import Privacy
                pure Send(x: @Analytics String): String { return x }
                pure Safe(x: @Contact String): String rejects ExternFault { return Send(Mask(x)) }
                pure Unknown(x: @Contact String): String rejects ExternFault { return Send(Opaque(x)) }
                """)]);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code.StartsWith("TRULIC2", StringComparison.Ordinal));
        Assert.Equal(("TRULIC2236", 6, "Cannot check flow from '@Contact' to '@Analytics' on 'Send.x'."),
            (error.Code, error.Location.Line, error.Message));
    }

    [Fact]
    public void InvalidDestinationsPointToEachName()
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test
            tag Home propagates blocks [Away, Moment, Away, Missing]
            tag Away
            """)]);
        Assert.Equal([("TRULIC2047", 35, "Unknown destination tag '@Moment'. Declare or import a tag. A capability cannot be a destination."),
            ("TRULIC2003", 43, "Destination tag '@Away' occurs twice in `blocks`."),
            ("TRULIC2047", 49, "Unknown destination tag '@Missing'. Declare or import a tag. A capability cannot be a destination.")],
            result.Diagnostics.Select(d => (d.Code, d.Location.Column, d.Message)));
    }
}
