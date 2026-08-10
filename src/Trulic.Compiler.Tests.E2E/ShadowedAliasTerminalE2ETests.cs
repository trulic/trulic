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
/// #592 review round 24 — a regression from round 23, on the MODULE PIPELINE.
/// <para>
/// Round 23 stopped trusting a synthesised built-in entry inside another
/// module's scope unless it could prove that module binds no such name. That is
/// correct, and it was reasoned about a shadowing UNION. The defect needs a
/// shadowing ALIAS: <c>type Boolean: Integer</c> private to a dependency, plus
/// <c>type Flag: Boolean</c>, with <c>Boolean</c> hidden from the consumer. The
/// matrix that made round 23 right had one axis pinned to a single value.
/// </para>
/// <para>
/// The scoped walk resolves that chain correctly, all the way to
/// <c>Integer</c> — and then reports no UNION domain, which the caller read as
/// "nothing", discarded, and re-derived by restarting in the consumer's table.
/// There <c>Boolean</c> is unbound, so it resolved to the BUILT-IN, round 23's
/// shadowing check saw the dependency's own <c>Boolean</c>, and declined the
/// lot. The subject came back untyped and TRULIC2097 was lost for an open
/// guarded numeric match — a false negative in PRODUCTION. The defect is in the
/// RESTART, not the decline: a stronger scope had already answered.
/// </para>
/// <para>
/// WHAT IS AND IS NOT DEMONSTRATED BY EXECUTION. The hazard — an open guarded
/// match over an alias-to-primitive reaching the generated non-exhaustive-match
/// throw — is executed below, on a fixture that does NOT shadow, because that is
/// the one that emits. The shadowing fixture itself analyses clean and cannot be
/// emitted at all: it hits #653, the same collision with the host's <c>bool</c>
/// that the shadowing-union case does. Its Roslyn id set is pinned here rather
/// than left unsaid, so the alias flavour of #653 is on the record.
/// </para>
/// </summary>
public class ShadowedAliasTerminalE2ETests
{
    /// <summary>The regression fixture: a module-private alias SHADOWING a
    /// built-in type name (legal today, #653), hidden from the consumer.</summary>
    private const string ShadowingLib = """
        module P.Lib

        type Boolean: Integer

        type Flag: Boolean
        """;

    /// <summary>The same shape with nothing shadowed — what the emitter can
    /// actually lower, and so where the runtime hazard is demonstrated.</summary>
    private const string PlainLib = """
        module P.Lib

        type Cents: Integer

        pure Make(v: Integer): Cents
          verify "make" {
            (3) == Cents(3)
          }
        {
          return v;
        }
        """;

    private static string OpenApp(string type) =>
        "module P.App\n\n"
        + $"import P.Lib {{ {type}, Make }}\n\n"
        + $"pure Pick(f: {type}, n: Integer): Integer\n"
        + "  verify \"covered inputs only\" {\n"
        + "    (Make(0), 1) == 0\n"
        + "    (Make(1), 0) == 1\n"
        + "  }\n"
        + "{\n  return match f {\n    0 when n > 0 => 0\n    1 => 1\n  };\n}\n";

    private static string[] PipelineCodes(IReadOnlyList<ModuleDecl> modules)
    {
        var app = modules.Single(m => m.Name == "P.App");
        var lib = modules.Single(m => m.Name == "P.Lib");
        var libTable = new SymbolTable(lib.Name);
        libTable.Register(lib);
        var table = new SymbolTable(app.Name);
        table.Register(app);
        foreach (var import in app.Imports)
            table.ImportFrom(libTable, import);
        Assert.Empty(table.Diagnostics);

        return TransitionAnalyzer.CheckMatchExhaustiveness(app, table, modules)
            .Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray();
    }

    private static (Assembly? Assembly, string[] Errors) EmitAndCompile(
        IReadOnlyList<ModuleDecl> modules)
    {
        var emitted = CodeGenPipeline.EmitProject(modules, ["Lib.trulic", "App.trulic"], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ShadowTerminal_" + Guid.NewGuid().ToString("N"),
            emitted
                .Where(e => !e.HintName.Contains("Manifest", StringComparison.Ordinal))
                .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        if (!result.Success)
        {
            return (null, result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.Id).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToArray());
        }
        return (Assembly.Load(peStream.ToArray()), []);
    }

    /// <summary>
    /// THE FIX. The module pipeline — the only overload production calls — types
    /// the subject through the scoped walk's TERMINAL and refuses the open
    /// guarded match. The exact code set, so a different refusal cannot pass for
    /// a fix. Before round 24 this was empty.
    /// </summary>
    [Fact]
    public void ThePipeline_RefusesTheOpenGuardedMatch_ThroughAShadowingAlias()
    {
        var modules = new[] { ShadowingLib + "\n\npure Make(v: Integer): Flag\n  verify \"make\" {\n    (3) == Flag(3)\n  }\n{\n  return v;\n}\n", OpenApp("Flag") }
            .Select(TrulicParser.Parse).ToList();

        Assert.Equal(["TRULIC2097"], PipelineCodes(modules));
    }

    /// <summary>
    /// The same fix on the twin that shadows NOTHING, so the refusal is not an
    /// artefact of the shadowing declaration — and this is the source the
    /// execution test below lowers.
    /// </summary>
    [Fact]
    public void ThePipeline_RefusesTheOpenGuardedMatch_OverAPlainPrimitiveAlias()
    {
        var modules = new[] { PlainLib, OpenApp("Cents") }.Select(TrulicParser.Parse).ToList();

        Assert.Equal(["TRULIC2097"], PipelineCodes(modules));
    }

    /// <summary>
    /// WHAT THE MISSING DIAGNOSTIC LET THROUGH, executed rather than argued.
    /// <c>EmitProject</c> runs no exhaustiveness analysis, so this source still
    /// lowers — exactly as it did while the pipeline stayed silent. A covered
    /// value returns its arm; an UNCOVERED one reaches the generated
    /// non-exhaustive-match throw, which is the failure TRULIC2097 stands
    /// between the author and.
    /// </summary>
    [Fact]
    public void TheEmittedOpenMatch_ThrowsOnAnUncoveredValue()
    {
        var modules = new[] { PlainLib, OpenApp("Cents") }.Select(TrulicParser.Parse).ToList();
        var (assembly, errors) = EmitAndCompile(modules);
        Assert.Empty(errors);

        var cents = assembly!.GetType("P.Lib.Cents")!;
        var pick = assembly.GetType("P.App.AppFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;
        object Cents(long v) => Activator.CreateInstance(cents, v)!;

        // Covered values behave, so the throws below are the match falling
        // through rather than the fixture being broken.
        Assert.Equal(0L, (long)pick.Invoke(null, [Cents(0), 1L])!);
        Assert.Equal(1L, (long)pick.Invoke(null, [Cents(1), 0L])!);

        // Uncovered: `0` with the guard false, and any other integer.
        foreach (var (value, n) in new[] { (0L, 0L), (7L, 1L) })
        {
            var thrown = Assert.Throws<TargetInvocationException>(
                () => pick.Invoke(null, [Cents(value), n]));
            Assert.IsType<InvalidOperationException>(thrown.InnerException);
        }
    }

    /// <summary>
    /// The over-fire control: the same alias chain, CLOSED by an unguarded
    /// wildcard. It must analyse clean, emit and EXECUTE — a fix that typed the
    /// subject by refusing everything would take this with it.
    /// </summary>
    [Fact]
    public void TheClosedTwin_AnalysesClean_AndExecutes()
    {
        var modules = new[]
        {
            PlainLib,
            """
            module P.App

            import P.Lib { Cents, Make }

            pure Pick(f: Cents, n: Integer): Integer
              verify "closed" {
                (Make(0), 1) == 0
                (Make(9), 0) == 1
              }
            {
              return match f {
                0 when n > 0 => 0
                _ => 1
              };
            }
            """,
        }.Select(TrulicParser.Parse).ToList();

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var (assembly, errors) = EmitAndCompile(modules);
        Assert.Empty(errors);

        var cents = assembly!.GetType("P.Lib.Cents")!;
        var pick = assembly.GetType("P.App.AppFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;
        object Cents(long v) => Activator.CreateInstance(cents, v)!;

        Assert.Equal(0L, (long)pick.Invoke(null, [Cents(0), 1L])!);
        Assert.Equal(1L, (long)pick.Invoke(null, [Cents(0), 0L])!);
        Assert.Equal(1L, (long)pick.Invoke(null, [Cents(9), 1L])!);
    }

    /// <summary>
    /// Round 25 — the chain ends at a GENERIC container. <c>List</c> lives in a
    /// sibling built-in set the terminal predicate did not read, so the subject
    /// went untyped and the guarded non-total match was accepted on the
    /// pipeline.
    /// <para>
    /// The refusal is asserted here; the THROW is not executed on this fixture,
    /// because it does not emit — a list/`Option` pattern over an alias hits the
    /// pre-existing <c>CS0103</c>/<c>CS0426</c> gap this PR records as untouched
    /// (the `match o { Some(v) => … }` silence control). Its id set is pinned so
    /// that stays a measured fact. The runtime hazard itself is executed above
    /// on the primitive twin, where the emit is clean — same missing terminal,
    /// same skipped diagnostic, same throw.
    /// </para>
    /// </summary>
    [Fact]
    public void AnOpenMatchOverAGenericContainerAlias_IsRefused_ThoughItDoesNotEmit()
    {
        var modules = new[]
        {
            """
            module P.Lib

            type Values: List<Integer>
            """,
            """
            module P.App

            import P.Lib { Values }

            pure Pick(v: Values, n: Integer): Integer
            {
              return match v {
                [] when n > 0 => 0
                [x] => x
              };
            }
            """,
        }.Select(TrulicParser.Parse).ToList();

        // The fix: production refuses it. Exact code set.
        Assert.Equal(["TRULIC2097"], PipelineCodes(modules));

        // And the emit residual, measured rather than assumed absent.
        var (assembly, errors) = EmitAndCompile(modules);
        Assert.Null(assembly);
        Assert.Equal(["CS0103", "CS0426"], errors);
    }

    /// <summary>
    /// Why the shadowing fixture is not the one executed above, pinned by its
    /// WHOLE Roslyn id set rather than left as prose: a type declaration that
    /// shadows a built-in name analyses clean and cannot emit. That is #653,
    /// already on record for the UNION flavour; this is the ALIAS flavour, and
    /// it is untouched by round 24 — the fix is an analyzer fix, and the emit
    /// was broken before and after it.
    /// </summary>
    [Fact]
    public void TheShadowingFixture_AnalysesButDoesNotEmit_WhichIsIssue653()
    {
        var modules = new[]
        {
            ShadowingLib,
            "module P.App\n\nimport P.Lib { Flag }\n\n"
            + "pure Pick(f: Flag, n: Integer): Integer\n"
            + "{\n  return match f {\n    0 when n > 0 => 0\n    _ => 1\n  };\n}\n",
        }.Select(TrulicParser.Parse).ToList();

        var (assembly, errors) = EmitAndCompile(modules);

        Assert.Null(assembly);
        // CS0030 joined the set when alias structs gained chain conversions
        // (#641 round): `Flag`'s direct base is SPELLED `bool` by the emitter
        // (the built-in mapping ignores the shadowing declaration — the #653
        // incoherence itself), so the added `long → Flag` conversion casts
        // `long` to `bool` on the way through. Same defect, one more face; the
        // fix remains the analyzer refusal #653 tracks.
        Assert.Equal(["CS0030", "CS1061", "CS1503"], errors);
    }
}
