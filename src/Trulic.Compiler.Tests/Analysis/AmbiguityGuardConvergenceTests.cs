using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2099 must DECLINE when the name it would resolve is claimed by two
/// visible declarations. A cross-import collision (TRULIC2082) or a duplicate
/// declaration (TRULIC2003) is REPORTED, not halting — <c>SemanticAnalyzer</c>
/// has a single exit and runs type checking regardless — and every underlying
/// lookup is first-wins, so resolving would state an ownership claim that was
/// never determined, on a non-overridable error.
///
/// <para>Two review rounds in a row found that guard missing from one
/// resolution entry point: round 12 for the required-type paths, round 13 for
/// the value-owner path. The structural fix is that
/// <c>TypeChecker.OriginScope</c> keeps its maps private and answers only
/// through lookups that apply the guard, and that one gateway
/// (<c>ResolveTypeEntry</c>) is the file's sole door to the symbol table. This
/// file is the behavioural half: every entry point enumerated, each asserted to
/// decline under ambiguity — and each paired with an UNAMBIGUOUS control that
/// must still fire, so a row cannot pass because nothing fires anywhere.</para>
/// </summary>
public class AmbiguityGuardConvergenceTests
{
    /// <param name="EntryPoint">The resolution function the row reaches.</param>
    /// <param name="Ambiguous">Modules where the resolved name has two claimants.</param>
    /// <param name="Control">The same program with the collision removed.</param>
    private sealed record Row(
        string EntryPoint,
        string Reaches,
        IReadOnlyList<string> Ambiguous,
        IReadOnlyList<string> Control);

    // ---- Shared declaration modules. ----

    private const string UnionA = "module P.A\nunion Status {\n  Draft\n}\n";
    private const string UnionB = "module P.B\nunion Status {\n  Zip\n}\n";

    private const string AliasA = """
        module P.AliasA
        union Status {
          Draft
        }
        type Amounts: List<Status>
        """;

    private const string AliasB = """
        module P.AliasB
        union Other2 {
          Zip
        }
        type Amounts: List<Other2>
        """;

    private const string ShapeA = """
        module P.ShapeA
        union U1 {
          One
        }
        shape Holder {
          V: U1
        }
        """;

    private const string ShapeB = """
        module P.ShapeB
        union U2 {
          Two
        }
        shape Holder {
          V: U2
        }
        """;

    private static string Lib(string imports, string body) =>
        $"module P.Lib\n{imports}\n{body}\n";

    private static readonly Row[] AllRows =
    [
        new Row(
            "ResolveUnionEntry (local)",
            "the TARGET's declared type, resolved in the module being checked",
            [UnionA, UnionB, """
                module P.C
                import P.A
                import P.B
                union Other {
                  Nix
                }
                pure Make(flag: Boolean): Status {
                  return Other.Nix;
                }
                """],
            [UnionA, """
                module P.C
                import P.A
                union Other {
                  Nix
                }
                pure Make(flag: Boolean): Status {
                  return Other.Nix;
                }
                """]),

        new Row(
            "ResolveUnionInOrigin (foreign)",
            "the target's declared type, resolved in the DEPENDENCY that wrote it",
            [UnionA, UnionB, Lib("import P.A\nimport P.B", "pure Take(s: Status): Integer {\n  return 1;\n}"), """
                module P.C
                import P.Lib { Take }
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Take(Other.Nix);
                }
                """],
            [UnionA, Lib("import P.A", "pure Take(s: Status): Integer {\n  return 1;\n}"), """
                module P.C
                import P.Lib { Take }
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Take(Other.Nix);
                }
                """]),

        new Row(
            "ResolveContainerShape (local)",
            "an alias chain over a CONTAINER, resolved in the module being checked",
            [AliasA, AliasB, """
                module P.C
                import P.AliasA
                import P.AliasB
                union Other {
                  Nix
                }
                pure Make(flag: Boolean): Amounts {
                  return [Other.Nix];
                }
                """],
            [AliasA, """
                module P.C
                import P.AliasA
                union Other {
                  Nix
                }
                pure Make(flag: Boolean): Amounts {
                  return [Other.Nix];
                }
                """]),

        new Row(
            "ResolveContainerShape (foreign)",
            "an alias chain over a container, resolved in the dependency that wrote it",
            [AliasA, AliasB,
             Lib("import P.AliasA\nimport P.AliasB", "pure Take(v: Amounts): Integer {\n  return 1;\n}"), """
                module P.C
                import P.Lib { Take }
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Take([Other.Nix]);
                }
                """],
            [AliasA, Lib("import P.AliasA", "pure Take(v: Amounts): Integer {\n  return 1;\n}"), """
                module P.C
                import P.Lib { Take }
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Take([Other.Nix]);
                }
                """]),

        new Row(
            "ResolveAggregate (local)",
            "the shape / entity whose FIELD a path segment reads",
            [ShapeA, ShapeB, """
                module P.C
                import P.ShapeA
                import P.ShapeB
                union Other {
                  Nix
                }
                pure Make(flag: Boolean): Holder {
                  return Holder { V: Other.Nix };
                }
                """],
            [ShapeA, """
                module P.C
                import P.ShapeA
                union Other {
                  Nix
                }
                pure Make(flag: Boolean): Holder {
                  return Holder { V: Other.Nix };
                }
                """]),

        new Row(
            "ResolveAggregate (foreign)",
            "an intermediate path type resolved in the dependency that wrote it",
            [ShapeA, ShapeB,
             Lib("import P.ShapeA\nimport P.ShapeB", "shape Outer {\n  In: Holder\n}"), """
                module P.C
                import P.Lib { Outer }
                union Other {
                  Nix
                }
                pure Bump(o: Outer): Outer {
                  return o with { In.V: Other.Nix };
                }
                """],
            [ShapeA, Lib("import P.ShapeA", "shape Outer {\n  In: Holder\n}"), """
                module P.C
                import P.Lib { Outer }
                union Other {
                  Nix
                }
                pure Bump(o: Outer): Outer {
                  return o with { In.V: Other.Nix };
                }
                """]),

        new Row(
            "ResolveValueOwner",
            "the VALUE's qualifier — the union a written variant reference belongs to",
            [UnionA, UnionB, """
                module P.C
                import P.A
                import P.B
                union Target {
                  Only
                }
                pure Make(flag: Boolean): Target {
                  return Status.Draft;
                }
                """],
            [UnionA, """
                module P.C
                import P.A
                union Target {
                  Only
                }
                pure Make(flag: Boolean): Target {
                  return Status.Draft;
                }
                """]),
    ];

    private static bool Fires(IReadOnlyList<string> sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics
            .Any(d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);

    [Fact]
    public void EveryResolutionEntryPoint_DeclinesUnderAmbiguity()
    {
        var report = new StringBuilder();
        foreach (var row in AllRows)
        {
            if (Fires(row.Ambiguous))
            {
                report.AppendLine(
                    $"{row.EntryPoint}: TRULIC2099 FIRED on an ambiguous name — it resolves "
                    + $"{row.Reaches}, and taking the first claimant states ownership that was "
                    + "never determined.");
            }

            // The control is what makes the row non-vacuous: without it, a row
            // passes whenever the rule is silent for any reason at all.
            if (!Fires(row.Control))
            {
                report.AppendLine(
                    $"{row.EntryPoint}: the UNAMBIGUOUS control did not fire, so the decline "
                    + "above proves nothing — this row no longer reaches the entry point it "
                    + "names. Repair the fixture; do not delete the row.");
            }
        }

        Assert.True(report.Length == 0, report.ToString());
    }

    [Fact]
    public void TheEntryPointList_IsADefendedEnumeration()
    {
        // Every resolution function in TypeChecker.ForeignVariantValues.cs that
        // turns a type NAME into a declaration, on both the local and the
        // foreign path where both exist.
        string[] declared =
        [
            "ResolveUnionEntry (local)",
            "ResolveUnionInOrigin (foreign)",
            "ResolveContainerShape (local)",
            "ResolveContainerShape (foreign)",
            "ResolveAggregate (local)",
            "ResolveAggregate (foreign)",
            "ResolveValueOwner",
        ];
        Assert.Equal(
            declared.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            AllRows.Select(r => r.EntryPoint).OrderBy(x => x, StringComparer.Ordinal).ToList());

        // Deliberate exclusions, each with its reason:
        //
        // * ResolveTypeEntry — the gateway itself. It IS the guard on the
        //   symbol-table path; every local row above exercises it.
        // * ModuleNamed — maps a module NAME to its AST. Module names are unique
        //   (TRULIC2060) and it resolves no type name.
        // * ExpressionTypes.ResolveMember / ResolveDeclaredType — the binder's,
        //   not this rule's. It carries ModuleAnalysis's own poison-on-conflict
        //   and is consulted only for a local origin.
        // * RejectionSites.ResolveCallee — resolves a FUNCTION name; an
        //   ambiguous import of one is TRULIC2082 and the entry it returns is
        //   used for its declaring module, not to attribute variant ownership.
        //   Its parameter types then go through ResolveUnionInOrigin, which is
        //   row 2.
        //
        // A new resolution path is caught structurally before it reaches here:
        // OriginScope's maps are private and answer only through guarded
        // lookups, and ResolveTypeEntry is the file's only symbol-table door.
        Assert.Equal(7, AllRows.Length);
    }

    [Fact]
    public void QualifiedSpelling_UnderAmbiguity_DeclinesToo_BecauseTheOwnerNameIsBare()
    {
        // Measured, not assumed: `A.Status.Draft` DOES fire when the name is
        // unambiguous, so the spelling itself is supported …
        Assert.True(Fires([UnionA, """
            module P.C
            import P.A
            union Target {
              Only
            }
            pure Make(flag: Boolean): Target {
              return A.Status.Draft;
            }
            """]));

        // … but under ambiguity it declines, because ExpressionTypes
        // .PatternUnionOwner reads the owner as the bare `Status` and drops the
        // qualifier, so the guard cannot tell the two spellings apart. Pinned
        // rather than papered over: the cost is nil (see the test below — the
        // guard only ever engages in a program already refused), and reporting
        // a module-qualified owner is an owner-level binder change the pattern
        // twin and arm typing also ride on.
        Assert.False(Fires([UnionA, UnionB, """
            module P.C
            import P.A
            import P.B
            union Target {
              Only
            }
            pure Make(flag: Boolean): Target {
              return A.Status.Draft;
            }
            """]));
    }

    [Fact]
    public void TheGuardCostsLegalProgramsNothing_ItOnlyEngagesWhereACollisionIsReported()
    {
        // The load-bearing claim behind every decline above: ambiguity in a
        // module's visible scope is ALWAYS a hard error, so declining there can
        // never silence the rule on a program that would otherwise build. Both
        // directions asserted — the ambiguous fixtures all carry a collision,
        // and the controls all carry none while still firing.
        foreach (var row in AllRows)
        {
            Assert.Contains(
                SemanticAnalyzer.Analyze(row.Ambiguous.Select(TrulicParser.Parse).ToList()).Diagnostics,
                d => IsCollision(d) && d.Severity == DiagnosticSeverity.Error);

            Assert.DoesNotContain(
                SemanticAnalyzer.Analyze(row.Control.Select(TrulicParser.Parse).ToList()).Diagnostics,
                IsCollision);
        }
    }

    private static bool IsCollision(Diagnostic d) =>
        d.Code == DiagnosticCodes.CrossImportCollision
        || d.Code == DiagnosticCodes.DuplicateDeclaration;
}
