using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #641 round 2 — the chain conversions each alias struct emits (#630 fix)
/// must SPELL a foreign hop so the host compiler binds the type the OWNER's
/// walk resolved, not whatever the emitting file's namespace happens to hold.
/// <para>
/// Two faces, both measured red before the fix: a foreign hop emitted BARE
/// because the emitting module had a <c>using</c> for its namespace binds a
/// same-named LOCAL declaration instead (C# prefers the enclosing namespace
/// over usings), silently changing which type the conversion converts; and a
/// chain terminal that is a BUILT-IN GENERIC over a foreign argument spelled
/// its argument bare with no using at all (CS0246), because only the head was
/// consulted for a declaring module. The rule after the fix: every USER-typed
/// component of a hop's TypeRef — head and nested arguments alike — is
/// resolved in the hop's OWNER scope and namespace-qualified unless it lands
/// in the emitting module's own namespace. Local chains keep today's bare
/// spelling byte-identically.
/// </para>
/// </summary>
public class AliasChainForeignHopE2ETests
{
    private static string GoldenPath(string name) => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "AliasChainGoldens", name + ".cs");

    /// <summary>
    /// Emits the whole project and asserts it BOTH ways: the complete emitted
    /// text against a committed golden (so a changed spelling — or a lost /
    /// extra conversion operator — is a reviewed diff, never a silent pass),
    /// and a Roslyn compile whose full error-id set must be empty (so the
    /// pinned text is provably buildable). Neither alone would do: a golden
    /// can pin uncompilable text, and compile-success cannot see WHICH type a
    /// bare name bound to when both candidates compile.
    /// </summary>
    private static void AssertEmitsGoldenAndCompiles(string goldenName, params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject(
            modules, [.. modules.Select(m => m.Name + ".trulic")], config: null).ToList();

        GoldenFile.AssertMatches(
            GoldenPath(goldenName),
            Render(emitted),
            $"Alias-chain emission drift in {goldenName}: the conversions an alias-of-alias "
            + "emits, or how a foreign hop is spelled, changed.");

        var compilation = CSharpCompilation.Create(
            "AliasChainForeignHop_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Equal(
            [],
            compilation.GetDiagnostics()
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.Id)
                .Distinct()
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList());
    }

    /// <summary>Every emitted file, each behind its hint name, so a change to
    /// WHICH files are emitted shows in the diff alongside their contents —
    /// the same rendering the codegen snapshot harness uses.</summary>
    private static string Render(IEnumerable<(string HintName, string SourceText)> outputs)
    {
        var rule = "// " + new string('=', 74);
        var sb = new StringBuilder();
        foreach (var (hintName, sourceText) in outputs)
        {
            if (sb.Length > 0)
                sb.Append('\n');
            sb.Append(rule).Append('\n');
            sb.Append("// ").Append(hintName).Append('\n');
            sb.Append(rule).Append('\n');
            sb.Append(sourceText.ReplaceLineEndings("\n"));
            if (!sourceText.EndsWith('\n'))
                sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// The shadowing face: C has a <c>using</c> for B's namespace (it imports
    /// ANOTHER type from B) and declares its OWN <c>Status</c>. The terminal of
    /// <c>Public: Mid: B.Status</c> emitted bare therefore binds C's
    /// <c>Status</c>, and the conversion body's cast to <c>Mid</c> cannot
    /// compile. The golden pins WHICH type each conversion names — the face
    /// compile-success cannot see, because both candidates are real types —
    /// and the empty error-id set pins that the result builds.
    /// </summary>
    [Fact]
    public void ForeignTerminal_BehindAUsing_WithASameNamedLocal_CompilesAgainstTheOwnersType()
    {
        AssertEmitsGoldenAndCompiles(
            "foreign-terminal",
            """
            module P.Hop.B

            union Status {
              Draft
              Active(Level: Integer)
            }

            shape Extra {
              N: Integer
            }
            """,
            """
            module P.Hop.A

            import P.Hop.B { Status }

            type Mid: Status
            """,
            """
            module P.Hop.C

            import P.Hop.A { Mid }
            import P.Hop.B { Extra }

            union Status {
              Red
              Green
            }

            type Public: Mid
            """);
    }

    /// <summary>
    /// The generic-terminal face: the chain ends at <c>List&lt;Foo&gt;</c>
    /// where <c>Foo</c> is foreign to the emitting module and only the OWNER's
    /// scope (A, which wrote the TypeRef) can say whose it is. The head is a
    /// built-in, so a head-only lookup reports no declaring module and used to
    /// leave the whole spelling bare — CS0246 in C, with no call needed. The
    /// golden pins the qualified argument inside the generic, which is where
    /// the recursion has to reach.
    /// </summary>
    [Fact]
    public void GenericTerminal_WithAForeignArgument_QualifiesTheArgumentInTheOwnersScope()
    {
        AssertEmitsGoldenAndCompiles(
            "generic-terminal",
            """
            module P.Gen.B

            shape Foo {
              N: Integer
            }
            """,
            """
            module P.Gen.A

            import P.Gen.B { Foo }

            type Mid: List<Foo>
            """,
            """
            module P.Gen.C

            import P.Gen.A { Mid }

            type Public: Mid
            """);
    }

    // The all-LOCAL chain — the silence control for this rule — is pinned by
    // the codegen snapshot harness instead: `Snapshots/alias-chain-local.trulic`
    // and its `.cs` golden hold the COMPLETE emitted text, so both the extra
    // conversion operator per hop and the absence of any `global::` are carried
    // by the whole output rather than by substrings, and
    // `CodegenSnapshotCompilationTests` compiles that same fixture. A
    // Contains-shaped assertion made the byte-identity claim its assertions
    // could not back (round 4).
}
