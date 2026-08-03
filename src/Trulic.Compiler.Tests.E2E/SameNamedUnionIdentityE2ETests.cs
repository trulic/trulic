using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #592 review round 11: the pattern rules compared union identity by NAME.
/// <para>
/// A qualifier resolves in the CONSUMER's scope; an alias-typed subject
/// resolves in the module that DECLARED the alias. The two lookups can
/// therefore reach different declarations that share a simple name — here
/// <c>Probe.Left.Status</c> (reached through the alias <c>SA</c>) and
/// <c>Probe.Right.Status</c> (what the consumer's bare <c>Status</c> means).
/// Comparing names equated them, so TRULIC2098 went silent on exactly the arm
/// it exists to refuse. Measured at the previous head: analysis reported
/// nothing, the arm emitted as written, and Roslyn produced
/// <c>CS0029: Cannot implicitly convert type 'Probe.Right.Status' to
/// 'Probe.Left.SA'</c> — the raw host error over generated code the rule was
/// added to replace.
/// </para>
/// <para>
/// The same comparison also decided the TRULIC2100 message: an unknown variant
/// under a foreign qualifier claimed the union was "the declared union of match
/// subject 's'" when it was a different declaration entirely. Measured at the
/// previous head: <c>Pattern 'Ghost' is not a variant of 'Status' — the
/// declared union of match subject 's'</c>. Wrong, and non-overridable.
/// </para>
/// <para>
/// Identity is now <see cref="VariantDomain.SameAs"/> — declaring module plus
/// name, the comparison the VALUE twin (TRULIC2099) already used.
/// </para>
/// </summary>
public class SameNamedUnionIdentityE2ETests
{
    private const string Left = """
        module Probe.Left

        union Status {
          Draft
          Live
        }

        /// The alias the consumer types its subject by. Its base union is a
        /// private detail of this module — the consumer never spells `Status`.
        type SA: Status

        pure Origin(): SA
          verify "smoke" {
            () == Status.Draft
          }
        {
          return Status.Draft;
        }
        """;

    /// <summary>A second, unrelated declaration that happens to share the
    /// simple name. This is the whole scenario: ordinary vocabulary reuse
    /// across two dependencies.</summary>
    private const string Right = """
        module Probe.Right

        union Status {
          Draft
          Archived
        }
        """;

    /// <summary>The offender: the subject is `Probe.Left.Status` (through the
    /// alias), the qualifier names `Probe.Right.Status`, and `Archived` belongs
    /// to the latter.</summary>
    private const string ForeignConsumer = """
        module Probe.Consumer

        import Probe.Left as Left { SA, Origin }
        import Probe.Right

        pure Pick(n: Integer): Integer
          verify "smoke" {
            (0) == 0
          }
        {
          let s: SA = Left.Origin();
          return match s {
            Right.Status.Archived => 1
            _ => 0
          };
        }
        """;

    /// <summary>The same shape with a variant NEITHER union declares, so the
    /// unknown rule fires and its message must not claim the qualified union is
    /// the subject's.</summary>
    private const string UnknownConsumer = """
        module Probe.Consumer

        import Probe.Left as Left { SA, Origin }
        import Probe.Right

        pure Pick(n: Integer): Integer
          verify "smoke" {
            (0) == 0
          }
        {
          let s: SA = Left.Origin();
          return match s {
            Right.Status.Ghost => 1
            _ => 0
          };
        }
        """;

    /// <summary>
    /// The silence twin. Same alias mechanism, same module-qualified pattern
    /// spelling, same two same-named unions present in the project — the ONLY
    /// difference is that the qualifier binds the module that declares the
    /// subject's union. A fix that refused prefixed patterns whenever a
    /// same-named union existed anywhere would pass the tests above and fail
    /// here.
    /// </summary>
    private const string LegalConsumer = """
        module Probe.Consumer

        import Probe.Left as Left

        pure Pick(n: Integer): Integer
          verify "draft is selected" {
            (0) == 1
          }
        {
          let s: SA = Left.Origin();
          return match s {
            Left.Status.Draft => 1
            _ => 0
          };
        }
        """;

    private static List<Diagnostic> Analyze(string consumer) =>
        SemanticAnalyzer.Analyze(
            [TrulicParser.Parse(Left), TrulicParser.Parse(Right), TrulicParser.Parse(consumer)])
            .Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    [Fact]
    public void QualifierNamingADifferentDeclarationWithTheSameName_IsRefused()
    {
        var diag = Assert.Single(Analyze(ForeignConsumer));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // Both unions are module-qualified: "a variant of 'Status', not of
        // 'Status'" would name no fix the author could act on, and
        // re-qualifying is not the fix here — the declaration is.
        Assert.Equal(
            "Pattern 'Archived' is a variant of 'Probe.Right.Status', not of 'Probe.Left.Status' — "
            + "the declared union of match subject 's'. The arm can never match; they are different "
            + "declarations that share a name — the pattern must name a variant of "
            + "'Probe.Left.Status' or remove it.",
            diag.Message);
        Assert.Equal(13, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);
    }

    [Fact]
    public void UnknownVariantUnderASameNamedQualifier_DoesNotClaimItIsTheSubjectsUnion()
    {
        var diag = Assert.Single(Analyze(UnknownConsumer));

        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "Pattern 'Ghost' is not a variant of 'Probe.Right.Status', the union the pattern names. "
            + "The arm can never match; check the spelling or name a variant of 'Probe.Right.Status'.",
            diag.Message);
        Assert.Equal(13, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);
    }

    [Fact]
    public void QualifierNamingTheSubjectsOwnDeclaration_StaysSilent_AndExecutes()
    {
        Assert.Empty(Analyze(LegalConsumer));

        var modules = new List<ModuleDecl>
        {
            TrulicParser.Parse(Left), TrulicParser.Parse(Right), TrulicParser.Parse(LegalConsumer),
        };
        var emitted = CodeGenPipeline
            .EmitProject(modules, ["Left.trulic", "Right.trulic", "Consumer.trulic"], config: null)
            .ToList();

        var compilation = CSharpCompilation.Create(
            "SameNamedUnions_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success, string.Join(
            Environment.NewLine,
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id}: {d.GetMessage()}")));

        // Executed, not merely compiled: the arm must SELECT, so a lowering
        // that dropped the qualified pattern into an always-false test fails.
        var assembly = Assembly.Load(peStream.ToArray());
        var pick = assembly.GetType("Probe.Consumer.ConsumerFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, (long)pick.Invoke(null, [0L])!);
    }

    /// <summary>
    /// The premise the rest of this batch reasons from, made a test rather than
    /// an assumption: a collision can only reach a lookup that resolves in
    /// ANOTHER module's scope. A module's own visible types never hold two
    /// same-named unions, because importing the name twice is TRULIC2082 —
    /// under a plain import and under a module alias alike, since aliasing the
    /// MODULE does not rename the members it brings in.
    /// <para>
    /// Every scan over <c>SymbolTable.AllTypes</c> depends on this: the bare
    /// pattern scan in <c>ForeignVariantPatternAnalyzer</c> and the
    /// superset-union subject inference in <c>TransitionAnalyzer</c> both
    /// enumerate the consumer's visible types, so neither can meet the case the
    /// qualified path had to be taught. If this ever stops holding, those two
    /// need the same treatment and this test is where it shows.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("import Probe.Left\nimport Probe.Right")]
    [InlineData("import Probe.Left\nimport Probe.Right as R")]
    [InlineData("import Probe.Left { Status }\nimport Probe.Right { Status }")]
    public void SameNamedUnionsCannotBothBeVisible(string imports)
    {
        var consumer = $$"""
            module Probe.Consumer

            {{imports}}

            pure Pick(s: Status): Integer
              verify "smoke" {
                (Status.Draft) == 1
              }
            {
              return match s {
                Draft => 1
                _ => 0
              };
            }
            """;

        // The WHOLE code set, not just "2082 is in there": a second error would
        // mean the fixture is refused for some other reason too, and the
        // premise would rest on a program the pipeline rejects anyway.
        Assert.Equal(
            [DiagnosticCodes.CrossImportCollision],
            Analyze(consumer).Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal));
    }
}
