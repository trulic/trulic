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
    private static List<string> RoslynErrorIds(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject(
            modules, [.. modules.Select(m => m.Name + ".trulic")], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "AliasChainForeignHop_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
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
    /// The shadowing face: C has a <c>using</c> for B's namespace (it imports
    /// ANOTHER type from B) and declares its OWN <c>Status</c>. The terminal of
    /// <c>Public: Mid: B.Status</c> emitted bare therefore binds C's
    /// <c>Status</c>, and the conversion body's cast to <c>Mid</c> cannot
    /// compile — the whole id set is pinned empty so neither that face nor an
    /// ambiguity can hide.
    /// </summary>
    [Fact]
    public void ForeignTerminal_BehindAUsing_WithASameNamedLocal_CompilesAgainstTheOwnersType()
    {
        Assert.Equal([], RoslynErrorIds(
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
            """));
    }

    /// <summary>
    /// The generic-terminal face: the chain ends at <c>List&lt;Foo&gt;</c>
    /// where <c>Foo</c> is foreign to the emitting module and only the OWNER's
    /// scope (A, which wrote the TypeRef) can say whose it is. The head is a
    /// built-in, so a head-only lookup reports no declaring module and used to
    /// leave the whole spelling bare — CS0246 in C, with no call needed.
    /// </summary>
    [Fact]
    public void GenericTerminal_WithAForeignArgument_QualifiesTheArgumentInTheOwnersScope()
    {
        Assert.Equal([], RoslynErrorIds(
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
            """));
    }

    /// <summary>
    /// The silence control: a chain whose every hop is LOCAL keeps today's
    /// bare spelling — the emitted alias struct text is byte-identical to what
    /// a local-only emission produces, so the qualification rule provably
    /// keys on foreignness and not on being a chain hop.
    /// </summary>
    [Fact]
    public void LocalChain_KeepsTheBareSpelling_ByteIdentically()
    {
        const string source = """
            module P.Local

            union Status {
              Draft
              Active(Level: Integer)
            }

            type Mid: Status

            type Public: Mid
            """;
        var module = TrulicParser.Parse(source);
        var emitted = CodeGenPipeline.EmitProject([module], ["P.Local.trulic"], config: null)
            .ToList();

        var publicStruct = Assert.Single(emitted, e => e.HintName == "Public.g.cs").SourceText;
        Assert.Contains(
            "public static implicit operator Public(Status value) => (Public)(Mid)value;",
            publicStruct, StringComparison.Ordinal);
        Assert.DoesNotContain("global::", publicStruct, StringComparison.Ordinal);
    }
}
