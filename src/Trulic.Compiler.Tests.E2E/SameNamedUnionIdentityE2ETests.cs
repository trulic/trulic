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
    /// What ONE module's name table can hold, measured across every spelling —
    /// import-vs-import AND local-declaration-vs-import, which resolve by
    /// different paths and are refused under different codes. This is the
    /// premise behind every scan over <c>SymbolTable.AllTypes</c>
    /// (<c>AllTypes =&gt; _types.Values</c>, one module's own dictionary), so it
    /// is measured rather than assumed.
    /// <para>
    /// The two rows carrying <c>null</c> are the CONTROL: they must be
    /// ACCEPTED. Without them "rejected" is measured against nothing, and a
    /// fixture typo would satisfy every row.
    /// </para>
    /// <para>
    /// What this does NOT license: the pattern rule's subject does not come
    /// from this table — see
    /// <see cref="BarePattern_WhenTheSubjectsUnionSharesALocalUnionsName_QualifiesBothSides"/>.
    /// </para>
    /// </summary>
    [Theory]
    // import vs import — the second import is refused.
    [InlineData("import Probe.Left\nimport Probe.Right", false, DiagnosticCodes.CrossImportCollision)]
    [InlineData("import Probe.Left\nimport Probe.Right as R", false, DiagnosticCodes.CrossImportCollision)]
    [InlineData("import Probe.Left { Status }\nimport Probe.Right { Status }", false, DiagnosticCodes.CrossImportCollision)]
    // local declaration vs import — a DIFFERENT path, and a different code: the
    // local declaration is not shadowed, the import is refused against it.
    [InlineData("import Probe.Right", true, DiagnosticCodes.DuplicateDeclaration)]
    [InlineData("import Probe.Right as R", true, DiagnosticCodes.DuplicateDeclaration)]
    [InlineData("import Probe.Right { Status }", true, DiagnosticCodes.DuplicateDeclaration)]
    // CONTROLS, which must be accepted — otherwise the rows above are satisfied
    // by any refusal at all.
    [InlineData("import Probe.Left", false, null)]
    [InlineData("", true, null)]
    public void OneModuleNeverHoldsTwoSameNamedUnions(
        string imports, bool declareLocally, string? expected)
    {
        var local = declareLocally ? "union Status {\n  Draft\n  Live\n}" : "";
        var consumer = $$"""
            module Probe.Consumer

            {{imports}}

            {{local}}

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

        // The WHOLE code set, not "the code is in there": an extra error would
        // mean the fixture is refused for some other reason too, and a premise
        // resting on a program the pipeline rejects anyway proves nothing.
        Assert.Equal(
            expected is null ? [] : new[] { expected },
            Analyze(consumer).Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal));
    }

    /// <summary>
    /// The case the premise above does NOT cover, and the reason the bare scan
    /// keeps its collision handling. The candidates come from the consumer's
    /// own table — which holds one <c>Status</c> — but the SUBJECT arrives from
    /// the module that declared the alias, so the PAIR straddles two
    /// declarations sharing a name.
    /// <para>
    /// Measured before the labels were qualified: <c>Pattern 'Archived' is a
    /// variant of 'Status', not of 'Status' — the declared union of match
    /// subject 's'. The arm can never match; name a variant of 'Status' or
    /// remove it.</c> Nothing in it is actionable.
    /// </para>
    /// </summary>
    [Fact]
    public void BarePattern_WhenTheSubjectsUnionSharesALocalUnionsName_QualifiesBothSides()
    {
        var consumer = """
            module Probe.Consumer

            import Probe.Left as Left { SA, Origin }

            /// The consumer's OWN union: same simple name, different declaration.
            union Status {
              Draft
              Archived
            }

            pure Pick(n: Integer): Integer
              verify "smoke" {
                (0) == 0
              }
            {
              let s: SA = Left.Origin();
              return match s {
                Archived => 1
                _ => 0
              };
            }
            """;

        var diag = Assert.Single(Analyze(consumer));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Equal(
            "Pattern 'Archived' is a variant of 'Probe.Consumer.Status', not of 'Probe.Left.Status' — "
            + "the declared union of match subject 's'. The arm can never match; they are different "
            + "declarations that share a name — the pattern must name a variant of "
            + "'Probe.Left.Status' or remove it.",
            diag.Message);
        Assert.Equal(18, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);
    }

    /// <summary>
    /// The same exposure over a THREE-module chain, where the alias's base union
    /// lives in a module the consumer neither imports nor can name: the subject
    /// walks <c>SA</c> in <c>P.Mid</c>'s scope and lands on <c>P.Dep.Status</c>,
    /// two hops from anything the consumer wrote. A one-hop fix would pass the
    /// test above and fail here.
    /// <para>
    /// Measured with the collision handling forced off, verbatim: <c>Pattern
    /// 'Archived' is a variant of 'Status', not of 'Status' — the declared union
    /// of match subject 's'. The arm can never match; name a variant of 'Status'
    /// or remove it.</c> A self-contradiction in a non-overridable error, whose
    /// advice is the name already written — the author can neither satisfy it
    /// nor suppress it.
    /// </para>
    /// </summary>
    [Fact]
    public void BarePattern_WhenTheSubjectsUnionIsTwoHopsAway_QualifiesBothSides()
    {
        var modules = new[]
        {
            TrulicParser.Parse("""
                module P.Dep

                union Status {
                  Draft
                  Live
                }

                pure Origin(): Status
                  verify "smoke" {
                    () == Status.Draft
                  }
                {
                  return Status.Draft;
                }
                """),
            TrulicParser.Parse("""
                module P.Mid

                import P.Dep

                type SA: Status

                pure Make(): SA
                  verify "smoke" {
                    () == Status.Draft
                  }
                {
                  return Origin();
                }
                """),
            TrulicParser.Parse("""
                module Z.Consumer

                import P.Mid as Mid { SA, Make }

                union Status {
                  Draft
                  Archived
                }

                pure Pick(n: Integer): Integer
                  verify "smoke" {
                    (0) == 0
                  }
                {
                  let s: SA = Mid.Make();
                  return match s {
                    Archived => 1
                    _ => 0
                  };
                }
                """),
        };

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Equal(
            "Pattern 'Archived' is a variant of 'Z.Consumer.Status', not of 'P.Dep.Status' — the "
            + "declared union of match subject 's'. The arm can never match; they are different "
            + "declarations that share a name — the pattern must name a variant of 'P.Dep.Status' "
            + "or remove it.",
            diag.Message);
        Assert.Equal(17, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);
    }

    /// <summary>The silence twin for the bare path: the same local union, the
    /// same alias-typed subject, an arm naming a variant the subject's union
    /// DOES declare. Qualifying labels must not turn into refusing arms.</summary>
    [Fact]
    public void BarePattern_NamingTheSubjectsOwnVariant_StaysSilent()
    {
        var consumer = """
            module Probe.Consumer

            import Probe.Left as Left { SA, Origin }

            union Status {
              Draft
              Archived
            }

            pure Pick(n: Integer): Integer
              verify "smoke" {
                (0) == 1
              }
            {
              let s: SA = Left.Origin();
              return match s {
                Live => 0
                _ => 1
              };
            }
            """;

        Assert.Empty(Analyze(consumer));
    }
}
