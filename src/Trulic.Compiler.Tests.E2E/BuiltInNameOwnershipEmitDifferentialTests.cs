using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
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
/// The two fixtures below differ in ONE line: the declaration.
/// <see cref="ThePair_DiffersOnlyInTheDeclaration"/> holds that difference, so
/// the pair cannot drift into two unrelated programs.
/// </para>
/// <para>
/// The observation is a RUN, never emitted text. Both spellings name one span,
/// so the built-in reading makes them equal. The declared function returns its
/// argument, so the declaration reading makes them different text. One
/// expression, two answers, and the emitted program reports which type it got.
/// </para>
/// </summary>
public class BuiltInNameOwnershipEmitDifferentialTests
{
    /// <summary>
    /// The two texts name ONE span: 180 days as ISO 8601, and the same span as
    /// .NET <c>TimeSpan</c> text. <c>ScalarLiteralTextRules</c> accepts both.
    /// </summary>
    private const string IsoSpelling = "P180D";
    private const string HostSpelling = "180.00:00:00";

    private const string Claim = """
        pure Duration(t: String): String
          verify "the declaration answers for its own name" {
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

    private const string DeclarationRow = "the declaration answers for its own name";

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
        Assert.Equal(VerifyOutcome.Pass, outcomes[DeclarationRow].Outcome);
        Assert.Equal(3, outcomes.Count);

        // The run REPORTS the answer it computed, so the failure names the
        // resolution rather than only the absence of a pass.
        Assert.Equal("False", outcomes[BodyRow].Actual);
        Assert.Equal("False", outcomes[ManifestRow].Actual);
    }

    /// <summary>
    /// The pair is a DIFFERENTIAL, so the declaration must be its only
    /// difference. Without this the two fixtures could drift apart and the
    /// assertions above would compare two unrelated programs.
    /// </summary>
    [Fact]
    public void ThePair_DiffersOnlyInTheDeclaration()
    {
        Assert.Equal(Source(claims: false), Source(claims: true).Replace(Claim, "", StringComparison.Ordinal));
        Assert.Contains("pure Duration(", Claim, StringComparison.Ordinal);

        // Two texts, one span. A pair that used one text twice would agree
        // under both resolutions and assert nothing.
        Assert.NotEqual(IsoSpelling, HostSpelling);
        foreach (var spelling in new[] { IsoSpelling, HostSpelling })
            Assert.Contains($"Duration(\"{spelling}\")", Shared, StringComparison.Ordinal);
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
            outcomes[entry.Block] = context;
        }
        return outcomes;
    }
}
