using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #592 review round 21 — the module shape in which "resolve the rest of the
/// chain in the CONSUMER's table" reaches a DIFFERENT union of the same name,
/// and what that shape does downstream.
/// <para>
/// It was argued the shape could not exist, because the spellings that make two
/// same-named unions visible at once are refused by <c>SymbolTable</c>
/// (TRULIC2003 / TRULIC2082). Measured, it exists with no collision at all:
/// <c>AddImportedTypes</c> registers only the source module's OWN declarations,
/// so <c>P.Chain</c>'s selective <c>import P.Base { Status }</c> is not
/// re-exported. The consumer's unfiltered <c>import P.Chain</c> brings the
/// ALIAS and not its base, which leaves the simple name <c>Status</c> free for
/// an unrelated module — one union visible, one hidden, nothing to collide.
/// </para>
/// <para>
/// The exhaustiveness fallback used to read the visible union instead of the
/// hidden one, and both faces were live at 2, 32, 33 and 64 hops: a MISSED
/// TRULIC2097, and — with the visible union the wider of the two — a FALSE,
/// non-overridable refusal of the legal program below.
/// <c>AliasChainDepthAgreementTests</c> pins both directions at the analyzer.
/// </para>
/// <para>
/// WHAT THIS SUITE ADDS, and it is a decline rather than a round-trip: the
/// shape ANALYSES clean and does not EMIT, for a reason that is neither this
/// fix nor the same-named union. The consumer cannot spell the hidden union, so
/// no <c>using</c> for its module is written, and the emitter names a variant
/// pattern <c>Union.Variants.Variant</c> with no module qualification. The
/// control below removes <c>P.Other</c> entirely and the emit fails just as
/// hard, in the other direction — so the same-named union changes WHICH C#
/// error, never whether there is one. That is the pre-existing family
/// <c>ForeignModulePrefixE2ETests</c> and probes <c>592-foreign-module-qualifier</c>
/// / <c>592-prefix-owner-pair</c> already hold, filed here as
/// <c>probes/644-hidden-base-same-named-union</c> rather than absorbed — a
/// new FACE of #644, not a new issue.
/// </para>
/// <para>
/// STATED SO NOBODY RELIES ON IT WRONGLY: reverting the fallback's scope
/// check leaves this whole suite GREEN. <c>SemanticAnalyzer</c> calls only the
/// module overload WITH the module set, so production never reaches the
/// fallback, and the pin for the fix itself is
/// <c>AliasChainDepthAgreementTests</c>, which calls each entry point
/// directly. Measured by reverting, not assumed. What this suite pins is the
/// pipeline's verdict on the same program, the emit residual behind it, and
/// the executing twin below.
/// </para>
/// <para>
/// So the divergence this round fixed is a <c>compile check</c> defect over
/// programs that do not yet emit — which is worth fixing precisely because
/// <c>compile check</c> is its own gate and TRULIC2097 is non-overridable: a
/// false one is a refusal with no escape, where the Roslyn error at least names
/// a type. The executing half of the claim is the last test here, on the same
/// construct with the base union visible.
/// </para>
/// </summary>
public class HiddenBaseUnionChainE2ETests
{
    private const string BaseModule = """
        module P.Base

        union Status {
          Draft
          Active(Level: Integer)
        }
        """;

    /// <summary>The consumer cannot NAME the hidden union — that is the shape —
    /// so the chain module exports constructors for it.</summary>
    private const string ChainModule = """
        module P.Chain

        import P.Base { Status }

        type SA: Status

        pure MakeDraft(): SA
          verify "draft" {
            () == SA(Status.Draft)
          }
        {
          return Status.Draft;
        }

        pure MakeActive(level: Integer): SA
          verify "active" {
            (7) == SA(Status.Active(7))
          }
        {
          return Status.Active(level);
        }
        """;

    /// <summary>A DIFFERENT union sharing the simple name, carrying a variant
    /// the real one does not — so reading it instead of the base is observable
    /// rather than a distinction without a difference.</summary>
    private const string OtherModule = """
        module P.Other

        union Status {
          Draft
          Active(Level: Integer)
          Archived
        }
        """;

    /// <summary>A guarded arm, then unguarded arms covering every variant of
    /// the union <c>SA</c> renames. Legal — and refused before round 21, under
    /// TRULIC2097, because <c>P.Other.Status</c> has an <c>Archived</c> the
    /// subject cannot hold.</summary>
    private static string AppModule(bool withSameNamedUnion) =>
        "module P.App\n"
        + "import P.Chain\n"
        + (withSameNamedUnion ? "import P.Other { Status }\n" : "")
        + "pure Pick(s: SA, n: Integer): Integer\n"
        + "  verify \"guarded then covered\" {\n"
        + "    (MakeDraft(), 1) == 0\n"
        + "    (MakeDraft(), 0) == 1\n"
        + "    (MakeActive(7), 0) == 7\n"
        + "  }\n"
        + "{\n"
        + "  return match s {\n"
        + "    Draft when n > 0 => 0\n"
        + "    Draft => 1\n"
        + "    Active(k) => k\n"
        + "  };\n"
        + "}\n";

    private static (List<ModuleDecl> Modules, List<string> Paths) Fixture(bool withSameNamedUnion)
    {
        var sources = withSameNamedUnion
            ? new[] { BaseModule, ChainModule, OtherModule, AppModule(true) }
            : [BaseModule, ChainModule, AppModule(false)];
        var paths = withSameNamedUnion
            ? new List<string> { "Base.trulic", "Chain.trulic", "Other.trulic", "App.trulic" }
            : ["Base.trulic", "Chain.trulic", "App.trulic"];
        return (sources.Select(TrulicParser.Parse).ToList(), paths);
    }

    private static List<string> RoslynErrorIds(IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths)
    {
        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "HiddenBase_" + Guid.NewGuid().ToString("N"),
            emitted
                .Where(e => !e.HintName.Contains("Manifest", StringComparison.Ordinal))
                .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The fix, at the pipeline: the program is ACCEPTED. Asserted over the
    /// whole analysis rather than the absence of one code, so a different
    /// refusal cannot pass for a fix — and asserted for the control too, since
    /// a rule that only went quiet when a same-named union was present would be
    /// a different bug.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheLegalProgram_AnalysesClean(bool withSameNamedUnion)
    {
        var (modules, _) = Fixture(withSameNamedUnion);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// The residual, pinned by its WHOLE id set in both configurations so it
    /// cannot drift silently, and so the two rows read as one statement: the
    /// same-named union changes which C# error the missing module qualification
    /// produces, not whether it produces one.
    /// <list type="table">
    ///   <item><term>same-named union present</term><description><c>CS8121</c> —
    ///   the bare <c>Status</c> in the emitted arm binds to <c>P.Other</c>'s
    ///   union via its <c>using</c>, and the unwrapped subject is
    ///   <c>P.Base</c>'s</description></item>
    ///   <item><term>absent (control)</term><description><c>CS0103</c> +
    ///   <c>CS0246</c> — no <c>using</c> writes <c>Status</c> into scope at
    ///   all</description></item>
    /// </list>
    /// </summary>
    [Fact]
    public void TheEmitResidual_IsTheMissingModuleQualification_NotTheSameNamedUnion()
    {
        var (withUnion, withUnionPaths) = Fixture(withSameNamedUnion: true);
        var (control, controlPaths) = Fixture(withSameNamedUnion: false);

        Assert.Equal(["CS8121"], RoslynErrorIds(withUnion, withUnionPaths));
        Assert.Equal(["CS0103", "CS0246"], RoslynErrorIds(control, controlPaths));
    }

    /// <summary>
    /// The executing half. Same construct — a guarded arm closed by unguarded
    /// arms over an alias-typed subject whose union is declared in another
    /// module — with the base union VISIBLE, which is the ordinary spelling and
    /// the one the emitter can name. It must analyse clean, emit, compile and
    /// select the right arm per variant; a fallback "fixed" by declining on
    /// every cross-module chain would take this with it, and it is also the
    /// shape <c>AliasChainDepthAgreementTests</c> asserts all three entry points
    /// still REFUSE when a variant is left open.
    /// </summary>
    [Fact]
    public void TheSameConstructWithTheBaseVisible_EmitsAndExecutes()
    {
        var modules = new[]
        {
            """
            module P.Lib

            union Status {
              Draft
              Active(Level: Integer)
            }

            type LA: Status
            """,
            """
            module P.User

            import P.Lib

            pure Choose(s: LA, n: Integer): Integer
              verify "guarded then covered" {
                (LA(Status.Draft), 1) == 0
                (LA(Status.Draft), 0) == 1
                (LA(Status.Active(7)), 0) == 7
              }
            {
              return match s {
                Draft when n > 0 => 0
                Draft => 1
                Active(k) => k
              };
            }
            """,
        }.Select(TrulicParser.Parse).ToList();

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject(modules, ["Lib.trulic", "User.trulic"], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "BaseVisible_" + Guid.NewGuid().ToString("N"),
            emitted
                .Where(e => !e.HintName.Contains("Manifest", StringComparison.Ordinal))
                .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success, string.Join(
            Environment.NewLine,
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var status = assembly.GetType("P.Lib.Status")!;
        var alias = assembly.GetType("P.Lib.LA")!;
        var choose = assembly.GetType("P.User.UserFunctions")!
            .GetMethod("Choose", BindingFlags.Public | BindingFlags.Static)!;

        object Wrap(object value) => Activator.CreateInstance(alias, value)!;
        var draft = Wrap(status.GetField("Draft")!.GetValue(null)!);
        var active = Wrap(status.GetMethod("Active")!.Invoke(null, [7L])!);

        // The guarded arm on BOTH sides of its guard, then the payload arm:
        // an unwrap at the wrong depth or a pattern re-rooted elsewhere still
        // compiles and answers differently here.
        Assert.Equal(0L, (long)choose.Invoke(null, [draft, 1L])!);
        Assert.Equal(1L, (long)choose.Invoke(null, [draft, 0L])!);
        Assert.Equal(7L, (long)choose.Invoke(null, [active, 1L])!);
        Assert.Equal(7L, (long)choose.Invoke(null, [active, 0L])!);
    }
}
