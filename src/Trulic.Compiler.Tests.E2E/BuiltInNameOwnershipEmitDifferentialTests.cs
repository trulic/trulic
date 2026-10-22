using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The emitter half of the built-in-ownership decision (#804).
/// <c>CSharpEmitter</c> and <c>ManifestEmitter</c> both read
/// <c>ScalarLiteralConstructors.Classify</c>, which asks
/// <c>ModuleAnalysis.DeclarationClaimsBuiltInName</c>. The wrong question is
/// <c>ModuleAnalysis.RebindsBuiltInName</c>, which records TYPE declarations
/// only. A function that claims a scalar's name is the cell the two answers
/// disagree on.
/// <para>
/// The two fixtures differ in the declaration. One template with one
/// insertion point holds that, and
/// <see cref="ThePair_SitsOnTheCellTheTwoPredicatesDisagreeOn"/> pins the cell.
/// </para>
/// </summary>
public class BuiltInNameOwnershipEmitDifferentialTests
{
    /// <summary>The built-in name the pair contends over.</summary>
    private const string Scalar = "Duration";

    /// <summary>
    /// The two texts that name ONE span: 180 days as ISO 8601, and the same
    /// span as .NET <c>TimeSpan</c> text. Both fixtures must carry both. One
    /// text used twice compares equal under either reading, and the built-in
    /// half then observes nothing.
    /// </summary>
    private const string IsoSpelling = "P180D";
    private const string HostSpelling = "180.00:00:00";

    private const string Claim = """
        pure Duration(t: String): String
          verify "the declared function returns its argument" {
            ("P180D") == "P180D"
          }
        { return t; }

        """;

    private const string Shared = """
        module Test.Ownership

        {CLAIM}pure BodySpansMatch(): Boolean
          verify "the body reads both spellings as one span" {
            () == true
          }
        { return Duration("P180D") == Duration("180.00:00:00"); }

        pure RowSpansMatch(matched: Boolean): Boolean
          verify "the row reads both spellings as one span" {
            (Duration("P180D") == Duration("180.00:00:00")) == true
          }
        { return matched; }
        """;

    /// <summary>The body row runs through <c>CSharpEmitter</c>.</summary>
    private const string BodyRow = "the body reads both spellings as one span";

    /// <summary>The row expression runs through <c>ManifestEmitter</c>.</summary>
    private const string ManifestRow = "the row reads both spellings as one span";

    /// <summary>
    /// The declared function's own row. <c>("P180D")</c> is the ARGUMENT list,
    /// not a literal beside a literal. So the row calls the function, and it
    /// reports <c>Fail</c> when the body stops echoing its argument.
    /// <para>
    /// The row calls that declaration directly. So it says nothing about how a
    /// bare name resolves, and the seam's mutation leaves it green.
    /// </para>
    /// <para>
    /// To test this row, do not change the function body. That also changes
    /// both spelling rows, and the test then fails before it reaches this one.
    /// Isolate the row first.
    /// </para>
    /// </summary>
    private const string DeclaredFunctionRow = "the declared function returns its argument";

    private static string Source(bool claims) =>
        Shared.Replace("{CLAIM}", claims ? Claim : "", StringComparison.Ordinal);

    /// <summary>
    /// No declaration claims <c>Duration</c>, so both spellings lower to the
    /// built-in scalar and name one span. Every row passes.
    /// </summary>
    [Fact]
    public void WithoutTheDeclaration_TheNameResolvesToTheBuiltIn()
    {
        var outcomes = Run(Source(claims: false));

        Assert.Equal(VerifyOutcome.Pass, outcomes[BodyRow].Outcome);
        Assert.Equal(VerifyOutcome.Pass, outcomes[ManifestRow].Outcome);
        Assert.Equal(2, outcomes.Count);
    }

    /// <summary>
    /// A function claims <c>Duration</c>, so both calls reach it and return
    /// their argument text. The two texts differ, so the same expression is
    /// false and both spelling rows report <c>Fail</c>. A row that still passed
    /// would mean the emitter parsed the text instead of calling the
    /// declaration.
    /// </summary>
    [Fact]
    public void WithTheDeclaration_TheNameResolvesToTheDeclaration()
    {
        var outcomes = Run(Source(claims: true));

        Assert.Equal(VerifyOutcome.Fail, outcomes[BodyRow].Outcome);
        Assert.Equal(VerifyOutcome.Fail, outcomes[ManifestRow].Outcome);
        Assert.Equal(VerifyOutcome.Pass, outcomes[DeclaredFunctionRow].Outcome);
        Assert.Equal(3, outcomes.Count);

        // A row can report `Fail` for another reason. These pin the value the
        // run computed.
        Assert.Equal("False", outcomes[BodyRow].Actual);
        Assert.Equal("False", outcomes[ManifestRow].Actual);
    }

    /// <summary>
    /// The pair must sit on the CELL the two predicates disagree on, which is
    /// a function claiming a scalar's name. A declaration kind both collectors
    /// record would leave the wrong predicate undetectable, and every
    /// assertion above would still pass.
    /// <para>
    /// Both sides are read from the parsed fixture. So a drift to another
    /// declaration kind fails here.
    /// </para>
    /// <para>
    /// The two predicates are asked directly as well. The AST assertions never
    /// ask whether the name is built-in, so a pair renamed to an ordinary name
    /// satisfies them. Measured: that rename leaves them green.
    /// </para>
    /// </summary>
    [Fact]
    public void ThePair_SitsOnTheCellTheTwoPredicatesDisagreeOn()
    {
        var claimingModule = TrulicParser.Parse(Source(claims: true));
        var builtInModule = TrulicParser.Parse(Source(claims: false));
        var claiming = claimingModule.Declarations;
        var builtIn = builtInModule.Declarations;

        // The two predicates themselves, over the fixture. The AST assertions
        // below cannot see this: they never ask whether the name is BUILT-IN.
        // A pair renamed to an ordinary name would satisfy them and pin
        // nothing.
        var analysis = ModuleAnalysis.Build(claimingModule);
        Assert.True(analysis.DeclarationClaimsBuiltInName(Scalar));
        Assert.False(analysis.RebindsBuiltInName(Scalar));
        Assert.False(ModuleAnalysis.Build(builtInModule).DeclarationClaimsBuiltInName(Scalar));

        Assert.Equal(builtIn.Count + 1, claiming.Count);

        // A FUNCTION is the whole disagreement. `ReboundBuiltInNames` reads
        // `DeclaredTypeName`, which covers every declaration kind EXCEPT a
        // function. A shape or an alias here would make both answers agree.
        Assert.Single(claiming.OfType<FunctionDecl>(), f => f.Name == Scalar);
        Assert.DoesNotContain(builtIn.OfType<FunctionDecl>(), f => f.Name == Scalar);

        // Read from the GENERATED sources, never from the template. A drift
        // that rewrites one spelling as it builds a fixture leaves the
        // template carrying both.
        Assert.NotEqual(IsoSpelling, HostSpelling);
        foreach (var source in new[] { Source(claims: true), Source(claims: false) })
            foreach (var spelling in new[] { IsoSpelling, HostSpelling })
                Assert.Contains($"{Scalar}(\"{spelling}\")", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// <see cref="Run"/> keys each row by its block label, so two rows under
    /// one label would let it fold them: an index assignment keeps the last
    /// row, and an assertion on the other one reads the wrong outcome and
    /// still passes. Two blocks with one label on one declaration are now an
    /// analysis error on every declaration that carries verify blocks
    /// (TRULIC2156, #922), and <see cref="Run"/> stops at it before indexing
    /// any row. The fold guard inside <see cref="Run"/> still covers the
    /// shapes analysis allows: two rows in one block, or one label on two
    /// declarations.
    /// </summary>
    [Fact]
    public void TwoBlocksSharingALabel_AreRefusedBeforeTheHarnessCanFoldThem()
    {
        var source = """
            module Test.Collision

            pure F(): Boolean
              verify "one name" {
                () == true
              }
              verify "one name" {
                () == true
              }
            { return true; }
            """;

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column))
            .ToArray();

        Assert.Equal(
            new[]
            {
                (Trulic.Compiler.Diagnostics.DiagnosticCodes.DuplicateVerifyLabel, 4, 3),
                (Trulic.Compiler.Diagnostics.DiagnosticCodes.DuplicateVerifyLabel, 7, 3),
            },
            errors);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Run(source));
    }

    /// <summary>
    /// Both fixtures are legal programs whose emitted C# compiles. The run
    /// above needs that, and a fixture the pipeline would refuse proves
    /// nothing.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothFixtures_AnalyseAndEmitClean(bool claims)
    {
        var outcome = InvariantClassifier.ClassifySources([("Ownership.trulic", Source(claims))]);

        Assert.True(outcome.Status == "clean",
            $"claims={claims} is '{outcome.Render()}'.\n" + outcome.Detail);
    }

    /// <summary>
    /// Every verify row the emitted assembly carries, run once, keyed by name.
    /// Analysis must be clean first: production aborts before any verify phase,
    /// so a refused fixture must never reach a row.
    /// </summary>
    private static Dictionary<string, RecordingRunContext> Run(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Fixture failed analysis:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).Concat(ManifestEmitter.Emit(module)).ToList();
        var compilation = CSharpCompilation.Create(
            "Ownership_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Emitted code failed to compile");
        pe.Seek(0, SeekOrigin.Begin);

        var outcomes = new Dictionary<string, RecordingRunContext>(StringComparer.Ordinal);
        foreach (var entry in EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray())))
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            // Add, never index-assign: a defensive assert. The key is the
            // block label, not the entry name. TRULIC2156 refuses two blocks
            // with one label on one declaration (and labels that name one
            // entry), so this fixture set cannot
            // reach it that way, but a fixture with two rows in one block, or
            // one label on two declarations, still would. An index assignment
            // would then keep the last row silently, and an assertion on the
            // other would read the wrong outcome and still pass; Add throws.
            outcomes.Add(entry.Block, context);
        }
        return outcomes;
    }
}
