using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <see cref="SymbolTable.ContestedTypeNames"/> / <see cref="SymbolTable.ContestedFunctionNames"/>
/// exist so a consumer can ask the table which bindings were undetermined
/// instead of re-deriving import resolution beside it — three review rounds of
/// PR #624 found a different divergence in that reconstruction each time.
///
/// <para>The invariant this file pins is the one that makes derivation safe:
/// a name is contested EXACTLY when the table raised a collision diagnostic for
/// it, in the namespace it was raised in. Both directions, over the import
/// shapes that differ — bare, alias-qualified, selective, type/function
/// partitioned — because the value of the API is precisely that it does not
/// have to be re-modelled.</para>
/// </summary>
public class SymbolTableContestedNamesTests
{
    private static (SymbolTable Table, IReadOnlyList<Diagnostic> Diagnostics) Build(
        params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var tables = new Dictionary<string, SymbolTable>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
            table.Register(module);
            tables[module.Name] = table;
        }
        // The consumer is always the LAST module.
        var consumer = modules[modules.Count - 1];
        var consumerTable = tables[consumer.Name];
        foreach (var import in consumer.Imports)
            if (tables.TryGetValue(import.ModulePath, out var source))
                consumerTable.ImportFrom(source, import);
        return (consumerTable, consumerTable.Diagnostics);
    }

    private static bool HasCollision(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Any(d =>
            d.Code == DiagnosticCodes.CrossImportCollision
            || d.Code == DiagnosticCodes.DuplicateDeclaration);

    private const string TypeA = "module P.A\nunion Status {\n  Draft\n}\n";
    private const string TypeB = "module P.B\nunion Status {\n  Zip\n}\n";
    private const string FnA = "module P.FA\nunion S1 {\n  A\n}\npure Take(s: S1): Integer {\n  return 1;\n}\n";
    private const string FnB = "module P.FB\nunion S2 {\n  B\n}\npure Take(s: S2): Integer {\n  return 1;\n}\n";

    [Fact]
    public void CollidingImportedType_IsContestedInTheTypeNamespaceOnly()
    {
        var (table, diagnostics) = Build(TypeA, TypeB, """
            module P.C
            import P.A
            import P.B
            """);
        Assert.True(HasCollision(diagnostics));
        Assert.Contains("Status", table.ContestedTypeNames);
        Assert.DoesNotContain("Status", table.ContestedFunctionNames);
    }

    [Fact]
    public void CollidingImportedType_IsAlsoContestedAliasQualified()
    {
        // Copilot, round 17. The function path recorded `{alias}.{name}` on a
        // bare collision and the type path did not — an asymmetry round 15
        // justified as unreachable. Re-probed across all nine type positions:
        // eight are parse errors, but a CONSTRUCT type carries a qualifier, and
        // TRULIC2099 fired there on an undetermined declaration. Both
        // namespaces now record it, and the contract is stated as "cannot be
        // relied on to denote one declaration".
        var (table, diagnostics) = Build(
            "module Qa.Shared\nunion Status {\n  Draft\n}\n",
            "module Qb.Shared\nunion Status {\n  Zip\n}\n",
            """
            module P.C
            import Qa.Shared
            import Qb.Shared
            """);
        Assert.True(HasCollision(diagnostics));
        Assert.Contains("Status", table.ContestedTypeNames);
        Assert.Contains("Shared.Status", table.ContestedTypeNames);
        Assert.DoesNotContain("Status", table.ContestedFunctionNames);
    }

    [Fact]
    public void SharedAliasWithDisjointTypes_ContestsNoQualifiedTypeName()
    {
        // The decidable half: the alias collides, the member does not, so
        // `Shared.Holder` denotes exactly one declaration and must not be
        // recorded — the round-15 lesson applied to the type namespace.
        var (table, diagnostics) = Build(
            "module Qc.Shared\nunion Status {\n  Draft\n}\nshape Holder {\n  V: Status\n}\n",
            "module Qd.Shared\nunion Thing {\n  One\n}\n",
            """
            module P.C
            import Qc.Shared
            import Qd.Shared
            """);
        Assert.False(HasCollision(diagnostics));
        Assert.Empty(table.ContestedTypeNames);
        Assert.NotNull(table.ResolveType("Shared.Holder"));
    }

    [Fact]
    public void CollidingImportedFunction_IsContestedBareAndAliasQualified()
    {
        var (table, diagnostics) = Build(FnA, FnB, """
            module P.C
            import P.FA
            import P.FB
            """);
        Assert.True(HasCollision(diagnostics));
        Assert.Contains("Take", table.ContestedFunctionNames);
        // The second import's `{alias}.{name}` is never registered once the bare
        // name collides, so the qualified spelling resolves to whichever module
        // came first — undetermined, and recorded as such.
        Assert.Contains("FB.Take", table.ContestedFunctionNames);
        Assert.DoesNotContain("Take", table.ContestedTypeNames);
    }

    [Fact]
    public void DuplicateLocalDeclarations_AreContestedInTheirOwnNamespaces()
    {
        var (table, diagnostics) = Build("""
            module P.C
            union Status {
              Draft
            }
            union Status {
              Zip
            }
            pure Take(flag: Boolean): Integer {
              return 1;
            }
            pure Take(flag: Boolean): Integer {
              return 2;
            }
            """);
        Assert.True(HasCollision(diagnostics));
        Assert.Contains("Status", table.ContestedTypeNames);
        Assert.Contains("Take", table.ContestedFunctionNames);
    }

    [Fact]
    public void SharedAliasWithDisjointMembers_ContestsNothing()
    {
        // The round-15 shape: the ALIAS is shared, the members are not. Nothing
        // is contested, and the table reports no collision.
        var (table, diagnostics) = Build(
            "module Xd.Shared\nunion S1 {\n  A\n}\npure Take(s: S1): Integer {\n  return 1;\n}\n",
            "module Yd.Shared\nunion S2 {\n  B\n}\npure OtherFn(s: S2): Integer {\n  return 1;\n}\n",
            """
            module P.C
            import Xd.Shared
            import Yd.Shared
            """);
        Assert.False(HasCollision(diagnostics));
        Assert.Empty(table.ContestedFunctionNames);
        Assert.Empty(table.ContestedTypeNames);
    }

    [Fact]
    public void SelectiveImportBindingATypeName_DoesNotContestTheFunctionNamespace()
    {
        // The round-16 shape: `{ Take }` binds the TYPE, so the source's
        // same-named FUNCTION is never imported and cannot contest anything.
        var (table, diagnostics) = Build("""
            module Xe.Shared
            union Marker {
              M
            }
            shape Take {
              N: Integer
            }
            pure Take(m: Marker): Integer {
              return 1;
            }
            """, """
            module Ye.Shared
            union Status {
              Draft
            }
            pure Take(s: Status): Integer {
              return 1;
            }
            """, """
            module P.C
            import Xe.Shared { Take }
            import Ye.Shared
            """);
        Assert.False(HasCollision(diagnostics));
        Assert.Empty(table.ContestedFunctionNames);
        Assert.Empty(table.ContestedTypeNames);

        // And the function that DID get bound is the one the emitter will call.
        var resolved = table.ResolveFunction("Shared.Take");
        Assert.NotNull(resolved);
        Assert.Equal("Ye.Shared", resolved!.ModuleName);
    }

    [Fact]
    public void ContestedNames_AreExactlyTheNamesTheTableRefusedToRebind()
    {
        // The load-bearing invariant, stated once over every shape above: a
        // table reports a collision if and only if it contested some name. A
        // future collision path that forgets to record fails here rather than
        // surfacing as a silent divergence in a consumer.
        var shapes = new[]
        {
            (Sources: new[] { TypeA, TypeB, "module P.C\nimport P.A\nimport P.B\n" }, Collides: true),
            (Sources: new[] { FnA, FnB, "module P.C\nimport P.FA\nimport P.FB\n" }, Collides: true),
            (Sources: new[] { TypeA, "module P.C\nimport P.A\n" }, Collides: false),
            (Sources: new[] { FnA, "module P.C\nimport P.FA\n" }, Collides: false),
            (Sources: new[] { TypeA, FnA, "module P.C\nimport P.A\nimport P.FA\n" }, Collides: false),
            (Sources: new[] { TypeA, TypeB, "module P.C\nimport P.A { Status }\n" }, Collides: false),
        };

        foreach (var (sources, collides) in shapes)
        {
            var (table, diagnostics) = Build(sources);
            var contested = table.ContestedTypeNames.Count + table.ContestedFunctionNames.Count;
            Assert.Equal(collides, HasCollision(diagnostics));
            Assert.Equal(collides, contested > 0);
        }
    }
}
