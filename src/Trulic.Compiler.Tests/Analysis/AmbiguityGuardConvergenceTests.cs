using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2099 must DECLINE when the symbol it would resolve is claimed by two
/// visible declarations. A cross-import collision (TRULIC2082) or a duplicate
/// declaration (TRULIC2003) is REPORTED, not halting — <c>SemanticAnalyzer</c>
/// has a single exit and runs type checking regardless — and every underlying
/// lookup is first-wins, so resolving would state an ownership claim that was
/// never determined, on a non-overridable error.
///
/// <para>Three review rounds found that guard missing one place at a time:
/// round 12 the required-type paths, round 13 the value-owner path, round 14
/// the callee. The third is why this file is organised by SYMBOL KIND rather
/// than by call site — round 13's enumeration was over type-resolution entry
/// points, so a resolution that is not of a type walked straight past it. The
/// set of symbols this rule looks up is small and finite, so enumerating the
/// kinds closes the class.</para>
///
/// <para>Each row pairs an AMBIGUOUS program, which must not fire, with an
/// UNAMBIGUOUS control that must — so no row can pass because nothing fires
/// anywhere. The structural half lives in <c>TypeChecker.OriginScope</c>, whose
/// maps are private and answer only through guarded lookups, behind two
/// gateways: <c>ResolveTypeEntry</c> for types and <c>ResolveCalleeEntry</c>
/// for functions.</para>
/// </summary>
public class AmbiguityGuardConvergenceTests
{
    /// <param name="Kind">The symbol kind, and which path resolves it.</param>
    /// <param name="Reaches">What the rule does with the resolved symbol.</param>
    /// <param name="Ambiguous">Modules where the symbol has two claimants.</param>
    /// <param name="Control">The same program with the collision removed.</param>
    /// <param name="CollisionReported">Whether the ambiguity is itself a
    /// diagnostic. False for a duplicate transition entry, which nothing reports
    /// today — which is exactly why firing there was the worst of the four: the
    /// refusal was the program's ONLY error, and it was wrong.</param>
    /// <param name="MustFire">Set when the row's "ambiguous" program is in fact
    /// DECIDABLE and the rule must refuse it. Rounds 15 and 16 were both
    /// over-declines — a guard too coarse to tell a contested name from a
    /// decidable one — so the enumeration has to be able to state "this one
    /// resolves", or it can only ever catch under-declining.</param>
    private sealed record Row(
        string Kind,
        string Reaches,
        IReadOnlyList<string> Ambiguous,
        IReadOnlyList<string> Control,
        bool CollisionReported = true,
        bool MustFire = false);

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
            "type: union / error — local scope",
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
            "type: union / error — declaring module",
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
            "type: alias chain — local scope",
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
            "type: alias chain — declaring module",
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
            "type: aggregate — local scope",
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
            "type: aggregate — declaring module",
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
            "type: value-owner qualifier",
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

        // ---- Round 14: kinds that are not types. ----

        new Row(
            "function: callee — bare name",
            "the CALLEE, whose declared parameter type becomes the required union",
            [FnTakeA, FnTakeB, """
                module P.C
                import P.FnA
                import P.FnB
                pure Use(flag: Boolean): Integer {
                  return Take(Other.Nix);
                }
                """],
            [FnTakeA, """
                module P.C
                import P.FnA
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Take(Other.Nix);
                }
                """]),

        new Row(
            "function: callee — duplicate in one module",
            "the callee, where both claimants are declared side by side (TRULIC2003)",
            ["""
                module P.C
                union Status {
                  Draft
                }
                union Other {
                  Nix
                }
                pure Take(s: Status): Integer {
                  return 1;
                }
                pure Take(s: Other): Integer {
                  return 2;
                }
                pure Use(flag: Boolean): Integer {
                  return Take(Other.Nix);
                }
                """],
            ["""
                module P.C
                union Status {
                  Draft
                }
                union Other {
                  Nix
                }
                pure Take(s: Status): Integer {
                  return 1;
                }
                pure Use(flag: Boolean): Integer {
                  return Take(Other.Nix);
                }
                """]),

        new Row(
            "function: qualified callee — (alias, member)",
            "a qualified call `Shared.Take`, keyed by ALIAS AND MEMBER as the symbol table registers it",
            // Ambiguous: two `Shared` modules, and BOTH export `Take`.
            [AliasedX, AliasedY, """
                module P.C
                import X.Shared
                import Y.Shared
                pure Use(flag: Boolean): Integer {
                  return Shared.Take(Other.Nix);
                }
                """],
            // Control: still two `Shared` imports — the ALIAS collides exactly
            // as above — but only X exports `Take`, so `Shared.Take` has one
            // claimant and must resolve. Round 14 keyed ambiguity on the alias
            // alone and declined this, a model coarser than the lowering and so
            // a missed detection (round 15). A control that simply dropped the
            // second import would pass while the over-decline survived.
            [AliasedX, DisjointY, """
                module P.C
                import X.Shared
                import Y.Shared
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Shared.Take(Other.Nix);
                }
                """]),

        new Row(
            "function: selective import binding a TYPE, not the function",
            "a callee whose name a selective import bound in the TYPE namespace, so the function was never imported",
            // "Ambiguous" here is a misnomer on purpose: NOTHING is contested.
            // `import Xc.Shared { Take }` binds the shape, not the function, so
            // `Shared.Take` has one claimant — Y's — and must fire. Round 14's
            // reconstruction tested the raw selection list per declaration kind
            // and claimed X's function too, suppressing the refusal on a program
            // with no collision diagnostic at all (round 16).
            [PartitionX, PartitionY, """
                module P.C
                import Xc.Shared { Take }
                import Yc.Shared
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Shared.Take(Other.Nix);
                }
                """],
            [PartitionX, PartitionY, """
                module P.C
                import Xc.Shared { Take }
                import Yc.Shared
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Shared.Take(Other.Nix);
                }
                """],
            CollisionReported: false,
            MustFire: true),

        new Row(
            "type: qualified construct spelling — (alias, member)",
            "a construct type `Shared.Holder { … }` — the ONE type position whose name may carry a qualifier",
            // Both `Shared` modules export `Holder`, so which one the qualified
            // spelling denotes is import order. NOTE: the emitted C# is CS0246
            // either way — a qualified construct type does not lower today — so
            // this row pins the CLAIM, not a host-error replacement.
            [QualX, QualY, """
                module P.C
                import Qx.Shared
                import Qy.Shared
                union Other {
                  Nix
                }
                pure Make(flag: Boolean): Integer {
                  let h = Shared.Holder { V: Other.Nix };
                  return 1;
                }
                """],
            // Control: only Qx exports `Holder`, so the spelling is decidable
            // and the refusal must stand — the round-15 disjoint-members lesson
            // applied to the type namespace.
            [QualX, QualYNoHolder, """
                module P.C
                import Qx.Shared
                import Qy.Shared
                union Other {
                  Nix
                }
                pure Make(flag: Boolean): Integer {
                  let h = Shared.Holder { V: Other.Nix };
                  return 1;
                }
                """]),

        new Row(
            "transition entry: name",
            "the transition ENTRY a verify row calls, whose parameter types pair with its arguments",
            [TransitionModule(duplicateEntry: true)],
            [TransitionModule(duplicateEntry: false)],
            CollisionReported: false),
    ];

    private const string FnTakeA = """
        module P.FnA
        union Status {
          Draft
        }
        pure Take(s: Status): Integer {
          return 1;
        }
        """;

    private const string FnTakeB = """
        module P.FnB
        union Other {
          Nix
        }
        pure Take(s: Other): Integer {
          return 1;
        }
        """;

    private const string AliasedX = """
        module X.Shared
        union Status {
          Draft
        }
        pure Take(s: Status): Integer {
          return 1;
        }
        """;

    private const string AliasedY = """
        module Y.Shared
        union Other {
          Nix
        }
        pure Take(s: Other): Integer {
          return 1;
        }
        """;

    private const string QualX = """
        module Qx.Shared
        union Status {
          Draft
          Active
        }
        shape Holder {
          V: Status
        }
        """;

    private const string QualY = """
        module Qy.Shared
        union Status {
          Zip
        }
        shape Holder {
          V: Status
        }
        """;

    /// <summary>Shares the `Shared` alias but exports no `Holder`.</summary>
    private const string QualYNoHolder = """
        module Qy.Shared
        union Thing {
          One
        }
        """;

    /// <summary>Declares BOTH a shape `Take` and a function `Take`. A
    /// selective `{ Take }` binds the TYPE — SymbolTable.ImportFrom checks
    /// ResolveOwnType first — and does not import the function.</summary>
    private const string PartitionX = """
        module Xc.Shared
        union Marker {
          M
        }
        shape Take {
          N: Integer
        }
        pure Take(m: Marker): Integer {
          return 1;
        }
        """;

    private const string PartitionY = """
        module Yc.Shared
        union Status {
          Draft
          Active
        }
        pure Take(s: Status): Integer {
          return 1;
        }
        """;

    /// <summary>A second `Shared` alias that exports NO `Take` — the alias
    /// collides, the member does not.</summary>
    private const string DisjointY = """
        module Y.Shared
        union Thing {
          One
        }
        pure OtherFn(t: Thing): Integer {
          return 1;
        }
        """;

    /// <summary>A shape whose transitions block declares `Go` once or twice.
    /// The verify row's argument answers to the entry's declared parameter, so
    /// two `Go`s make the required union undecidable — and nothing else in the
    /// program complains.</summary>
    private static string TransitionModule(bool duplicateEntry)
    {
        var second = duplicateEntry
            ? """

                Go(next: Other) {
                  Bump => Reset
                    with { Level: Lvl.Low }
                }
            """
            : "";
        return $$"""
            module P.Tr
            union Ev {
              Reset
              Bump
            }
            union Lvl {
              Low
              High
            }
            union Other {
              Nix
            }
            shape Doc {
              State: Ev
              Level: Lvl

              example Start {
                State: Ev.Reset
                Level: Lvl.Low
              }

              transitions on State {
                Go(next: Lvl) {
                  Reset => Bump
                    with { Level: next }
                }
            {{second}}
                verify "goes" {
                  Go(Doc.Start, Other.Nix) is { State: Ev.Bump }
                }
              }
            }
            """;
    }

    private static bool Fires(IReadOnlyList<string> sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics
            .Any(d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);

    [Fact]
    public void EverySymbolKind_DeclinesUnderAmbiguity()
    {
        var report = new StringBuilder();
        foreach (var row in AllRows)
        {
            if (row.MustFire)
            {
                if (!Fires(row.Ambiguous))
                {
                    report.AppendLine(
                        $"{row.Kind}: TRULIC2099 did NOT fire on a DECIDABLE program — it resolves "
                        + $"{row.Reaches}, exactly one declaration claims it, and the emitted call "
                        + "still fails. This is an over-decline, the shape of rounds 15 and 16.");
                }
            }
            else if (Fires(row.Ambiguous))
            {
                report.AppendLine(
                    $"{row.Kind}: TRULIC2099 FIRED on an ambiguous name — it resolves "
                    + $"{row.Reaches}, and taking the first claimant states ownership that was "
                    + "never determined.");
            }

            // The control is what makes the row non-vacuous: without it, a row
            // passes whenever the rule is silent for any reason at all.
            if (!Fires(row.Control))
            {
                report.AppendLine(
                    $"{row.Kind}: the UNAMBIGUOUS control did not fire, so the decline "
                    + "above proves nothing — this row no longer reaches the kind it "
                    + "names. Repair the fixture; do not delete the row.");
            }
        }

        Assert.True(report.Length == 0, report.ToString());
    }

    [Fact]
    public void TheSymbolKindList_IsADefendedEnumeration()
    {
        // Every SYMBOL this rule resolves by name, on both the local and the
        // declaring-module path where both exist. The axis is the kind, not the
        // call site: round 13 enumerated type-resolution entry points and a
        // callee — which is not a type — slipped past it.
        string[] declared =
        [
            "type: union / error — local scope",
            "type: union / error — declaring module",
            "type: alias chain — local scope",
            "type: alias chain — declaring module",
            "type: aggregate — local scope",
            "type: aggregate — declaring module",
            "type: value-owner qualifier",
            "function: callee — bare name",
            "function: callee — duplicate in one module",
            "function: qualified callee — (alias, member)",
            "function: selective import binding a TYPE, not the function",
            "type: qualified construct spelling — (alias, member)",
            "transition entry: name",
        ];
        Assert.Equal(
            declared.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            AllRows.Select(r => r.Kind).OrderBy(x => x, StringComparer.Ordinal).ToList());

        // Kinds this rule resolves that CANNOT collide, each with its reason —
        // stated rather than omitted, so the list is checkable:
        //
        // * VARIANT names — looked up inside an ALREADY-IDENTIFIED domain
        //   (VariantDomain.Variant / Declares). Two variants of one name in one
        //   union is TRULIC2005 and the domain carries whichever the emitted
        //   type carries; there is no second domain to confuse it with.
        // * FIELD names — looked up inside an already-identified shape / entity
        //   or variant payload, for the same reason.
        // * PROJECTION event union and state shape — both written as TypeRefs
        //   and resolved through the type kinds above (rows 1-2 and 5-6).
        // * MODULE names — ModuleNamed maps a module name to its AST; module
        //   names are unique (TRULIC2060), so there is nothing to disambiguate.
        //   The module ALIAS an import binds is a different namespace and CAN
        //   collide, but only per (alias, member): two `Shared` modules make
        //   `Shared.Take` undecidable ONLY when both export `Take`, which is
        //   why that row is keyed on the pair rather than on the alias.
        //   The same holds for TYPES, which is a correction: round 15 recorded
        //   qualified type names as unreachable because `V: Shared.Status` does
        //   not parse. Re-probed in round 17 across all nine type positions —
        //   eight are parse errors, but a CONSTRUCT type carries a qualifier,
        //   and TRULIC2099 fired there on an undetermined declaration. "Broken
        //   for another reason (CS0246)" was the wrong test; the question is
        //   whether the CLAIM is determined. It is now a row.
        // * CAPABILITY names — a fixed built-in set, never user-declared, and
        //   never a union.
        // * ExpressionTypes.ResolveMember / ResolveDeclaredType — the binder's
        //   lookups, not this rule's. They carry ModuleAnalysis's own
        //   poison-on-conflict, and this rule consults them only for a local
        //   origin.
        //
        // Structurally, a new lookup of a guarded kind cannot skip the guard:
        // OriginScope's maps are private and answer only through guarded
        // lookups, and the file reaches the symbol table through exactly two
        // gateways — ResolveTypeEntry and ResolveCalleeEntry.
        Assert.Equal(13, AllRows.Length);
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
    public void TheGuardCostsLegalProgramsNothing()
    {
        // The load-bearing claim behind every decline above: declining can never
        // silence the rule on a program that would otherwise build.
        //
        // For the import / duplicate-declaration kinds that is because the
        // ambiguity is ITSELF a hard error. For a duplicate transition entry it
        // is not reported at all — so the claim there is stronger, not weaker:
        // the program analyses clean and compiles, and firing would have been
        // its only error. (The clean COMPILE is asserted in
        // ForeignVariantValueE2ETests; this tier asserts clean analysis.)
        foreach (var row in AllRows)
        {
            var ambiguous = SemanticAnalyzer
                .Analyze(row.Ambiguous.Select(TrulicParser.Parse).ToList()).Diagnostics;

            if (row.MustFire)
            {
                // Decidable by construction: nothing is contested, so there is
                // no collision to assert and the rule's job is to FIRE.
                Assert.DoesNotContain(ambiguous, IsCollision);
            }
            else if (row.CollisionReported)
            {
                Assert.Contains(ambiguous, d => IsCollision(d) && d.Severity == DiagnosticSeverity.Error);
            }
            else
            {
                Assert.Empty(
                    ambiguous
                        .Where(d => d.Severity == DiagnosticSeverity.Error
                            && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
                        .Select(d => d.Code + ": " + d.Message));
            }

            // The control never carries a collision, so its fire is a clean
            // positive rather than a side effect of the broken program.
            Assert.DoesNotContain(
                SemanticAnalyzer.Analyze(row.Control.Select(TrulicParser.Parse).ToList()).Diagnostics,
                IsCollision);
        }
    }

    private static bool IsCollision(Diagnostic d) =>
        d.Code == DiagnosticCodes.CrossImportCollision
        || d.Code == DiagnosticCodes.DuplicateDeclaration;
}
