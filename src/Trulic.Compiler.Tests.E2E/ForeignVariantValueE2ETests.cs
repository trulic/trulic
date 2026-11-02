using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #612 round-trip. A new non-overridable error gets no evidence from the
/// corpus — it only holds code written before the rule — so the over-fire
/// question is settled here at the strongest level available:
/// emit → Roslyn → execute.
/// <list type="bullet">
///   <item>The <b>corrected</b> module (a same-union variant value in every
///   covered position: return, with-update, construction field, call
///   argument, positional and named payload field) passes analysis, compiles
///   under Roslyn, and returns the right answers — so TRULIC2099 does not
///   fire on code that works. This is the targeted silence corpus for the
///   call-argument and payload positions, which the construct matrix also
///   pins as legal cells.</item>
///   <item>The <b>offending</b> module — the issue's repro — is refused at
///   analysis, and the C# it would have emitted is exactly the error Roslyn
///   gives (CS0029, or CS1503 where the value is an argument, as a return
///   is to the call record). The diagnostic replaces a host error over
///   generated code the author never wrote.</item>
/// </list>
/// </summary>
public class ForeignVariantValueE2ETests
{
    private const string Corrected = """
        module Test.ForeignValueOk

        union Status {
          Draft
          Active
        }

        union Wrap {
          Boxed(Inner: Status)
        }

        shape Doc {
          S: Status
        }

        pure Weight(s: Status): Integer
          verify "draft weighs one" {
            (Status.Draft) is 1
            (Status.Active) is 2
          }
        {
          return match s {
            Draft => 1
            _ => 2
          };
        }

        pure Bump(d: Doc): Doc
          verify "bumps" {
            (Doc { S: Status.Draft }) is { S: Status.Active }
          }
        {
          return d with { S: Status.Active };
        }

        pure Make(flag: Boolean): Doc
          verify "makes" {
            (true) is { S: Status.Active }
          }
        {
          return Doc { S: Status.Active };
        }

        pure Use(flag: Boolean): Integer
          verify "uses" {
            (true) is 1
          }
        {
          return Weight(Status.Draft);
        }

        pure Box(flag: Boolean): Wrap
          verify "boxes" {
            (true) is Wrap.Boxed { Inner: Status.Draft }
          }
        {
          return Wrap.Boxed(Status.Draft);
        }

        pure BoxNamed(flag: Boolean): Wrap
          verify "boxes named" {
            (true) is Wrap.Boxed { Inner: Status.Active }
          }
        {
          return Wrap.Boxed { Inner: Status.Active };
        }

        pure ImplicitPick(flag: Boolean): Status
          verify "picks" {
            (true) is Status.Draft
          }
        {
          Status.Draft;
        }

        pure Bound(flag: Boolean): Status
          verify "binds" {
            (true) is Status.Active
          }
        {
          let s: Status = Status.Active;
          return s;
        }
        """;

    /// <summary>The issue's probe, verbatim in shape: `with` + `return`.</summary>
    private const string Offending = """
        module Test.ForeignValueBad

        union Other {
          Draft
          Active
          Nix
        }

        union Status {
          Draft
          Active
        }

        shape Doc {
          S: Status
        }

        pure Bump(d: Doc): Doc {
          return d with { S: Other.Active };
        }

        pure Make(flag: Boolean): Status {
          return Other.Draft;
        }
        """;

    [Fact]
    public void CorrectedModule_PassesAnalysis_Compiles_AndExecutes()
    {
        var module = TrulicParser.Parse(Corrected);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on code that must stay legal:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var assembly = Compile(module);
        var functions = assembly.GetType("Test.ForeignValueOk.ForeignValueOkFunctions");
        Assert.NotNull(functions);

        var statusType = assembly.GetType("Test.ForeignValueOk.Status");
        var docType = assembly.GetType("Test.ForeignValueOk.Doc");
        Assert.NotNull(statusType);
        Assert.NotNull(docType);

        object Status(string name) => Construct(statusType!, name, []);

        // Call argument against the union-typed parameter.
        var weight = functions!.GetMethod("Weight", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(weight);
        Assert.Equal(1L, (long)weight!.Invoke(null, [Status("Draft")])!);
        Assert.Equal(2L, (long)weight.Invoke(null, [Status("Active")])!);

        // With-update writes the same-union variant.
        var bump = functions.GetMethod("Bump", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(bump);
        var doc = Activator.CreateInstance(docType!, Status("Draft"))!;
        var bumped = bump!.Invoke(null, [doc])!;
        Assert.Equal(Status("Active"), docType!.GetProperty("S")!.GetValue(bumped));

        // Construction field, call argument, and both payload spellings.
        var make = functions.GetMethod("Make", BindingFlags.Public | BindingFlags.Static);
        var use = functions.GetMethod("Use", BindingFlags.Public | BindingFlags.Static);
        var box = functions.GetMethod("Box", BindingFlags.Public | BindingFlags.Static);
        var boxNamed = functions.GetMethod("BoxNamed", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(make);
        Assert.NotNull(use);
        Assert.NotNull(box);
        Assert.NotNull(boxNamed);
        Assert.Equal(Status("Active"), docType.GetProperty("S")!.GetValue(make!.Invoke(null, [true])!));
        Assert.Equal(1L, (long)use!.Invoke(null, [true])!);
        var wrapType = assembly.GetType("Test.ForeignValueOk.Wrap");
        Assert.NotNull(wrapType);
        Assert.Equal(
            Construct(wrapType!, "Boxed", [Status("Draft")]),
            box!.Invoke(null, [true]));
        Assert.Equal(
            Construct(wrapType!, "Boxed", [Status("Active")]),
            boxNamed!.Invoke(null, [true]));

        // Implicit return and annotated let: same-union values
        // execute, so the flow/annotation pairings do not over-fire.
        var implicitPick = functions.GetMethod("ImplicitPick", BindingFlags.Public | BindingFlags.Static);
        var bound = functions.GetMethod("Bound", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(implicitPick);
        Assert.NotNull(bound);
        Assert.Equal(Status("Draft"), implicitPick!.Invoke(null, [true]));
        Assert.Equal(Status("Active"), bound!.Invoke(null, [true]));
    }

    [Fact]
    public void OffendingImplicitReturn_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS0029()
    {
        // The body's trailing expression statement is
        // the implicit return value — EmitBlock lowers it to `return …;`.
        var module = TrulicParser.Parse(Offending.Replace(
            "pure Make(flag: Boolean): Status {\n  return Other.Draft;\n}",
            "pure Make(flag: Boolean): Status {\n  Other.Draft;\n}",
            StringComparison.Ordinal));

        var diags = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue)
            .ToList();
        Assert.Equal(2, diags.Count);

        AssertEmittedCSharpFails(module, "CS0029");
    }

    [Fact]
    public void OffendingAnnotatedLet_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS0029()
    {
        // Codegen emits a typed local for the
        // annotated let, so the initializer pairs with the annotation.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueLet

            union Other {
              Draft
            }

            union Status {
              Draft
              Active
            }

            pure Make(flag: Boolean): Status {
              let s: Status = Other.Draft;
              return s;
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(13, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS0029");
    }

    [Fact]
    public void OffendingExampleField_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS1503()
    {
        // Examples lower to the record's full positional constructor. The
        // module is ROOTLESS (no executable code), which must not skip the
        // check.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueExample

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            shape Doc {
              S: Status

              example Start {
                S: Other.Nix
              }
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(16, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS1503");
    }

    [Fact]
    public void OffendingInitRecord_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS1503()
    {
        // Round-2 adversarial sweep: the init record seeds `Initial` through
        // the record's constructor. Re-expressed from a projection's `init`
        // (#744, D5).
        var module = TrulicParser.Parse("""
            module Test.ForeignValueInit

            union Other {
              Nix
            }

            union Ev {
              Reset
              Bump
            }

            shape Counter {
              Latest: Ev

              transitions {
                init {
                  Latest: Other.Nix,
                }

                Ev {
                  Bump: _ => unchanged
                  Reset: _ => unchanged
                }
              }
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(17, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS1503");
    }

    [Fact]
    public void OffendingTableRowResult_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS1503()
    {
        // Round-2 adversarial sweep: a table row's result flows to the return
        // type through the flow expansion.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueTable

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            pure Make(flag: Boolean): Status {
              return table (flag) {
                (true) => Other.Nix
                (_) => Status.Draft
              };
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(14, diag.Location.Line);

        // Every function with a body returns through the call record
        // (#1278 D, #1281), so the value is the frame's argument: CS1503.
        AssertEmittedCSharpFails(module, "CS1503");
    }

    [Fact]
    public void OffendingIfBranchImplicitReturn_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS1503()
    {
        // An if STATEMENT's branch blocks lower via
        // EmitBlock, so a branch's trailing expression is an early `return`.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueIfBranch

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            pure Make(flag: Boolean): Status {
              if (flag) {
                Other.Nix;
              }
              return Status.Draft;
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(14, diag.Location.Line);

        // Every function with a body returns through the call record
        // (#1278 D, #1281), so the value is the frame's argument: CS1503.
        AssertEmittedCSharpFails(module, "CS1503");
    }

    [Fact]
    public void OffendingTransitionVerifyInput_IsRefusedAtAnalysis_AndItsManifestCSharpIsCS1503()
    {
        // The verify row's positional arguments feed
        // the typed transition call (EmitTransitionRunBody).
        var module = TrulicParser.Parse("""
            module Test.ForeignValueTransitionVerify

            union Other {
              Nix
            }

            union Ev {
              Reset
              Bump
            }

            union Lvl {
              Low
              High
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

                verify "goes" {
                  Go(Doc.Start, Other.Nix) is { State: Ev.Bump }
                }
              }
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(33, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS1503");
    }

    [Fact]
    public void OffendingFactRowEvent_IsRefusedAtAnalysis_AndItsManifestCSharpIsCS0029()
    {
        // The events of a row of facts are one list of the declared event
        // union, which `Replay` folds, so a foreign event is a raw CS0029 in
        // that list's initializer. Re-expressed from a projection's verify
        // row (#744, D5), whose events were each an `Apply` argument (CS1503).
        var module = TrulicParser.Parse("""
            module Test.ForeignValueFactRow

            union Other {
              Nix
            }

            union Ev {
              Reset
              Bump
            }

            shape Counter {
              Latest: Ev

              transitions {
                init {
                  Latest: Ev.Reset,
                }

                Ev {
                  Bump: _ => unchanged
                  Reset: _ => unchanged
                }

                verify "folds" {
                  [ Other.Nix ] is { Latest: Ev.Reset }
                }
              }
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(26, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS0029");
    }

    [Fact]
    public void OffendingListElement_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS1503()
    {
        // EmitCoerced lowers `[…]` against a
        // declared `List<T>` to `TrulicList.Of<T>(…)`, so a foreign element
        // is a raw CS1503 over generated C#.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueList

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            pure Make(flag: Boolean): List<Status> {
              return [Other.Nix];
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(13, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS1503");
    }

    [Fact]
    public void CorrectedContainerModule_PassesAnalysis_Compiles_AndExecutes()
    {
        // The container silence corpus at the strongest level: same-union
        // elements in list and option positions analyse clean, compile, and
        // return the right values.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueContainerOk

            union Status {
              Draft
              Active
            }

            pure Firsts(flag: Boolean): List<Status>
              verify "lists" {
                (true) is [Status.Draft, Status.Active]
              }
            {
              return [Status.Draft, Status.Active];
            }

            pure Maybe(flag: Boolean): Option<Status>
              verify "options" {
                (true) is Some(Status.Active)
              }
            {
              return Some(Status.Active);
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on code that must stay legal:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var assembly = Compile(module);
        var functions = assembly.GetType("Test.ForeignValueContainerOk.ForeignValueContainerOkFunctions");
        Assert.NotNull(functions);
        var statusType = assembly.GetType("Test.ForeignValueContainerOk.Status");
        Assert.NotNull(statusType);

        var firsts = functions!.GetMethod("Firsts", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(firsts);
        var list = (System.Collections.IEnumerable)firsts!.Invoke(null, [true])!;
        Assert.Equal(
            [Construct(statusType!, "Draft", []), Construct(statusType!, "Active", [])],
            list.Cast<object>().ToList());

        var maybe = functions.GetMethod("Maybe", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(maybe);
        var option = maybe!.Invoke(null, [true])!;
        Assert.Equal(
            Construct(statusType!, "Active", []),
            option.GetType().GetProperty("Value")!.GetValue(option));
    }

    [Fact]
    public void OffendingIndexedWithPath_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS1503()
    {
        // `Items[0]: …` lowers to `.SetItem(0, …)`,
        // so the value answers to the list's element type.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueIndexed

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            shape Box {
              Items: List<Status>
            }

            pure Set(b: Box): Box {
              return b with { Items[0]: Other.Nix };
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(17, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS1503");
    }

    [Fact]
    public void OffendingConstructedWithBase_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS0029()
    {
        // The `with` base is a CONSTRUCTION, which the binder types, so the
        // update's fields are checked instead of the whole update declining.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueCtorBase

            union Other {
              Active
            }

            union Status {
              Draft
              Active
            }

            shape Doc {
              S: Status
            }

            pure Make(flag: Boolean): Doc {
              return Doc { S: Status.Draft } with { S: Other.Active };
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(17, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS0029");
    }

    [Fact]
    public void OffendingAliasTypedTarget_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS1503()
    {
        // An alias RENAMES the union, so the position accepts exactly its
        // variants; declining here leaks.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueAlias

            union Other {
              Draft
            }

            union Status {
              Draft
              Active
            }

            type StatusAlias: Status

            pure Make(flag: Boolean): StatusAlias {
              return Other.Draft;
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(15, diag.Location.Line);

        // Every function with a body returns through the call record
        // (#1278 D, #1281), so the value is the frame's argument: CS1503.
        AssertEmittedCSharpFails(module, "CS1503");
    }

    [Fact]
    public void OffendingSelectiveImportArgument_IsRefused_AndItsEmittedCSharpIsCS1503()
    {
        // `import Lib { Take }` selects the function
        // but not its parameter's union, so the consumer's symbol table cannot
        // resolve the declared type while the emitted call is still typed
        // by it. Compiled through the project pipeline (both modules), which
        // is what the consumer's generated call actually goes through.
        var lib = TrulicParser.Parse("""
            module Test.SelectiveLib

            union Status {
              Draft
              Active
            }

            pure Take(s: Status): Integer {
              return 1;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.SelectiveConsumer

            import Test.SelectiveLib { Take }

            union Other {
              Nix
            }

            pure Use(flag: Boolean): Integer {
              return Take(Other.Nix);
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([lib, consumer]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(10, diag.Location.Line);

        AssertProjectCSharpFails([lib, consumer], "CS1503");
    }

    [Fact]
    public void OffendingArgument_WithACompetingDeclarationElsewhere_IsRefused_AndItsEmittedCSharpIsCS1503()
    {
        // An UNRELATED, unimported module declares
        // the same type name as the callee's parameter. A global,
        // name-only fallback goes undecidable here and the rule falls silent
        // while the emitted call still fails CS1503. The parameter
        // resolves through the CALLEE's module, where the name has exactly one
        // meaning, so the refusal replaces the host error as it must.
        var lib = TrulicParser.Parse("""
            module Test.CompetingLib

            union Status {
              Draft
              Active
            }

            pure Take(s: Status): Integer {
              return 1;
            }
            """);
        var competitor = TrulicParser.Parse("""
            module Test.CompetingUnrelated

            union Status {
              Zip
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.CompetingConsumer

            import Test.CompetingLib { Take }

            union Other {
              Nix
            }

            pure Use(flag: Boolean): Integer {
              return Take(Other.Nix);
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([lib, competitor, consumer]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Take'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(10, diag.Location.Line);

        // The exact host error the refusal replaces …
        AssertProjectCSharpFails([lib, competitor, consumer], "CS1503");

        // … and the legal twin, same three modules, compiles clean.
        var legalConsumer = TrulicParser.Parse("""
            module Test.CompetingConsumer

            import Test.CompetingLib { Take, Status }

            pure Use(flag: Boolean): Integer {
              return Take(Status.Draft);
            }
            """);
        Assert.Empty(
            SemanticAnalyzer.Analyze([lib, competitor, legalConsumer]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error
                    && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
                .Select(d => d.Code + ": " + d.Message));
        AssertProjectCSharpCompiles([lib, competitor, legalConsumer]);
    }

    [Fact]
    public void ConsumerOwnedRivalUnionName_IsRefused_AndItsEmittedCSharpIsCS1503()
    {
        // Both sides resolve positively but denote
        // DIFFERENT declarations that share a name; nominal comparison
        // equates them and the call reaches Roslyn as CS1503. There is no legal
        // twin for this shape: while the consumer owns the name `Status` it
        // cannot import the library's, so this cannot be a matrix cell — see
        // VisibilityAxis_IsADefendedEnumeration, which names the exclusion.
        var lib = TrulicParser.Parse("""
            module Test.RivalLib

            union Status {
              Draft
              Active
            }

            pure Take(s: Status): Integer {
              return 1;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.RivalConsumer

            import Test.RivalLib { Take }

            union Status {
              Draft
            }

            pure Use(flag: Boolean): Integer {
              return Take(Status.Draft);
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([lib, consumer]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(10, diag.Location.Line);

        AssertProjectCSharpFails([lib, consumer], "CS1503");
    }

    [Fact]
    public void OffendingDeepPathThroughAPrivateType_IsRefused_AndItsEmittedCSharpIsCS0029()
    {
        // The path steps through `Inner`, which the
        // consumer never selected. Resolving hop 2 in the consumer's table
        // fails and declines the whole path, leaking CS0029.
        var lib = TrulicParser.Parse("""
            module Test.DeepLib

            union Status {
              Draft
              Active
            }

            shape Inner {
              V: Status
            }

            shape Outer {
              In: Inner
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.DeepConsumer

            import Test.DeepLib { Outer, Status }

            union Other {
              Nix
            }

            pure Bump(o: Outer): Outer {
              return o with { In.V: Other.Nix };
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([lib, consumer]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(10, diag.Location.Line);

        AssertProjectCSharpFails([lib, consumer], "CS0029");

        // The legal twin over the same modules compiles clean, so the refusal
        // replaces a host error rather than rejecting a construct that is
        // broken either way.
        var legal = TrulicParser.Parse("""
            module Test.DeepConsumer

            import Test.DeepLib { Outer, Status }

            pure Bump(o: Outer): Outer {
              return o with { In.V: Status.Active };
            }
            """);
        Assert.Empty(
            SemanticAnalyzer.Analyze([lib, legal]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error
                    && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
                .Select(d => d.Code + ": " + d.Message));
        AssertProjectCSharpCompiles([lib, legal]);
    }

    [Fact]
    public void AmbiguousOriginScope_Declines_AndTheProgramIsStillRefused()
    {
        // The over-fire to guard against: the DECLARING module's own scope is
        // ambiguous. TRULIC2082 refuses the program, type checking still runs,
        // and this rule must NOT add an ownership claim it never determined.
        var a = TrulicParser.Parse("module Test.AmbA\n\nunion Status {\n  Draft\n}\n");
        var b = TrulicParser.Parse("module Test.AmbB\n\nunion Status {\n  Zip\n}\n");
        var lib = TrulicParser.Parse("""
            module Test.AmbLib

            import Test.AmbA
            import Test.AmbB

            pure Take(s: Status): Integer {
              return 1;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.AmbConsumer

            import Test.AmbLib { Take }

            union Other {
              Nix
            }

            pure Use(flag: Boolean): Integer {
              return Take(Other.Nix);
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([a, b, lib, consumer]).Diagnostics;
        Assert.Contains(
            diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.CrossImportCollision);
        Assert.DoesNotContain(
            diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
    }

    [Fact]
    public void AmbiguousCallee_Declines_InBothImportOrders()
    {
        // Two imported modules both export `Take`.
        // First-wins callee resolution makes the refusal appear or vanish
        // purely with IMPORT ORDER — and in the order where it appears the
        // emitted C# compiles CLEAN, making it a false positive on a
        // non-overridable error. Both orders must decline, and the order
        // asymmetry is what this test exists to forbid.
        var a = TrulicParser.Parse("""
            module Test.CalleeA

            union Status {
              Draft
            }

            pure Take(s: Status): Integer {
              return 1;
            }
            """);
        var b = TrulicParser.Parse("""
            module Test.CalleeB

            union Other {
              Nix
            }

            pure Take(s: Other): Integer {
              return 1;
            }
            """);

        static Trulic.Compiler.Ast.ModuleDecl Consumer(string first, string second) =>
            TrulicParser.Parse(
                "module Test.CalleeConsumer\n\n"
                + $"import {first}\n"
                + $"import {second}\n\n"
                + "pure Use(flag: Boolean): Integer {\n  return Take(Other.Nix);\n}\n");

        foreach (var consumer in new[]
        {
            Consumer("Test.CalleeA", "Test.CalleeB"),
            Consumer("Test.CalleeB", "Test.CalleeA"),
        })
        {
            var diagnostics = SemanticAnalyzer.Analyze([a, b, consumer]).Diagnostics;
            Assert.DoesNotContain(
                diagnostics,
                d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
            // The collision is still reported, so the author is not left silent.
            Assert.Contains(
                diagnostics,
                d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.CrossImportCollision);
        }

        // The unambiguous control still fires and still replaces CS1503.
        var control = TrulicParser.Parse("""
            module Test.CalleeConsumer

            import Test.CalleeA

            union Other {
              Nix
            }

            pure Use(flag: Boolean): Integer {
              return Take(Other.Nix);
            }
            """);
        Assert.Single(
            SemanticAnalyzer.Analyze([a, control]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        AssertProjectCSharpFails([a, control], "CS1503");
    }

    [Fact]
    public void SharedAliasWithDisjointExports_StillResolves_AndReplacesCS1503()
    {
        // Two imports bind the same alias `Shared`,
        // but only one exports `Take`, so `Shared.Take` has exactly one
        // claimant — the symbol table and the emitter key qualified functions
        // by (alias, member). Keying ambiguity on the alias alone declines
        // the whole namespace, which turns a false positive into a
        // missed detection. The program is otherwise legal, so this is a true
        // replacement: no collision is reported, and the legal twin builds.
        var x = TrulicParser.Parse("""
            module Xa.Shared

            union Status {
              Draft
              Active
            }

            pure Take(s: Status): Integer {
              return 1;
            }
            """);
        var y = TrulicParser.Parse("""
            module Ya.Shared

            union Thing {
              One
            }

            pure OtherFn(t: Thing): Integer {
              return 1;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.SharedAliasConsumer

            import Xa.Shared
            import Ya.Shared

            union Other {
              Nix
            }

            pure Use(flag: Boolean): Integer {
              return Shared.Take(Other.Nix);
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([x, y, consumer]).Diagnostics;
        // The two imports do NOT collide — nothing else refuses this program …
        Assert.DoesNotContain(
            diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.CrossImportCollision);
        // … so TRULIC2099 must carry it, and replace the exact host error.
        var diag = Assert.Single(
            diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(11, diag.Location.Line);
        AssertProjectCSharpFails([x, y, consumer], "CS1503");

        // Legal twin over the same three modules compiles clean.
        var legal = TrulicParser.Parse("""
            module Test.SharedAliasConsumer

            import Xa.Shared
            import Ya.Shared

            pure Use(flag: Boolean): Integer {
              return Shared.Take(Status.Draft);
            }
            """);
        Assert.Empty(
            SemanticAnalyzer.Analyze([x, y, legal]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error
                    && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
                .Select(d => d.Code + ": " + d.Message));
        AssertProjectCSharpCompiles([x, y, legal]);
    }

    [Fact]
    public void SelectiveImportBindingATypeName_StillResolvesTheFunction_AndReplacesCS1503()
    {
        // `Xf.Shared` declares BOTH a shape `Take` and
        // a function `Take`; `import Xf.Shared { Take }` binds the TYPE, so the
        // function is never imported and `Shared.Take` has exactly one claimant
        // — Y's. A reconstruction that tests the selection list per
        // declaration kind claims X's function too, and suppresses the
        // refusal on a program that carries NO collision diagnostic at all.
        var x = TrulicParser.Parse("""
            module Xf.Shared

            union Marker {
              M
            }

            shape Take {
              N: Integer
            }

            pure Take(m: Marker): Integer {
              return 1;
            }
            """);
        var y = TrulicParser.Parse("""
            module Yf.Shared

            union Status {
              Draft
              Active
            }

            pure Take(s: Status): Integer {
              return 1;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.PartitionConsumer

            import Xf.Shared { Take }
            import Yf.Shared

            union Other {
              Nix
            }

            pure Use(flag: Boolean): Integer {
              return Shared.Take(Other.Nix);
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([x, y, consumer]).Diagnostics;
        // Nothing is contested — no collision refuses this program …
        Assert.DoesNotContain(
            diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.CrossImportCollision
                || d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.DuplicateDeclaration);
        // … so TRULIC2099 must carry it, and replace the exact host error.
        var diag = Assert.Single(
            diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(11, diag.Location.Line);
        AssertProjectCSharpFails([x, y, consumer], "CS1503");

        // Legal twin over the same three modules compiles clean.
        var legal = TrulicParser.Parse("""
            module Test.PartitionConsumer

            import Xf.Shared { Take }
            import Yf.Shared

            pure Use(flag: Boolean): Integer {
              return Shared.Take(Status.Draft);
            }
            """);
        Assert.Empty(
            SemanticAnalyzer.Analyze([x, y, legal]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error
                    && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
                .Select(d => d.Code + ": " + d.Message));
        AssertProjectCSharpCompiles([x, y, legal]);
    }

    [Fact]
    public void DuplicateTransitionEntry_Declines_AndTheProgramAnalysesCleanAndCompiles()
    {
        // Nothing reports a duplicate transition
        // entry, and first-wins here disagrees with what the manifest emitter
        // calls — so TRULIC2099 would be the program's ONLY error, on code that
        // compiles. Clean analysis AND a clean build are both asserted, because
        // either alone would leave the false positive's replacement claim
        // unexamined.
        var module = TrulicParser.Parse("""
            module Test.DupEntry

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

                Go(next: Other) {
                  Bump => Reset
                    with { Level: Lvl.Low }
                }

                verify "goes" {
                  Go(Doc.Start, Other.Nix) is { State: Ev.Bump }
                }
              }
            }
            """);

        Assert.Empty(
            SemanticAnalyzer.Analyze([module]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code + ": " + d.Message));
        AssertProjectCSharpCompiles([module]);
    }

    [Fact]
    public void OffendingGenericConstructField_IsRefused_AndItsEmittedCSharpIsCS1503()
    {
        // `Box<Status> { Value: … }` assigns a
        // `Status`, not the uninstantiated `T`.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueGeneric

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            shape Box<T> {
              Value: T
            }

            pure Make(flag: Boolean): Box<Status> {
              return Box<Status> { Value: Other.Nix };
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(17, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS1503");
    }

    /// <summary>Compiles a whole PROJECT's emit (the pipeline a cross-module
    /// program really goes through) and asserts the given Roslyn error id.</summary>
    private static void AssertProjectCSharpFails(
        IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules, string roslynId)
    {
        var result = CompileProject(modules);
        Assert.False(result.Success);
        Assert.Contains(
            result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
            d => d.Id == roslynId);
    }

    /// <summary>The legal twin of <see cref="AssertProjectCSharpFails"/>: the
    /// same project emit must build with no Roslyn error at all, so a refusal
    /// is shown to REPLACE a host error rather than to reject a shape the
    /// emitter cannot lower either way.</summary>
    private static void AssertProjectCSharpCompiles(
        IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules)
    {
        var result = CompileProject(modules);
        Assert.Empty(
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.Id + ": " + d.GetMessage()));
    }

    private static Microsoft.CodeAnalysis.Emit.EmitResult CompileProject(
        IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules)
    {
        var emitted = CodeGenPipeline.EmitProject(
            modules, modules.Select(m => m.Name + ".trulic").ToList(), config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "ForeignValueProject_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        return compilation.Emit(peStream);
    }

    [Fact]
    public void OffendingModule_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS0029()
    {
        var module = TrulicParser.Parse(Offending);

        // 1. Analysis refuses it — one diagnostic per bad site, with the code
        // and locations the fix promises.
        var diags = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue)
            .ToList();
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal([19, 23], diags.Select(d => d.Location.Line).OrderBy(l => l).ToList());

        // 2. …and this is what the author would be shown without it: raw Roslyn
        // conversion errors over generated C#. Pinning it here is what makes
        // the diagnostic a REPLACEMENT rather than an addition — if codegen
        // ever started accepting this shape, the premise of the rule would
        // need revisiting.
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "ForeignValueBad_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.False(result.Success);
        Assert.Contains(
            result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
            d => d.Id == "CS0029");
    }

    [Fact]
    public void OffendingTransitionUpdate_IsRefusedAtAnalysis_AndItsEmittedCSharpIsCS0029()
    {
        // The arrow's own `with { … }` update —
        // TransitionEmitter splices the value into `self with { S = … }`.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueArrow

            union Ev {
              Reset
              Bump
            }

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            shape Doc {
              State: Ev
              S: Status

              transitions on State {
                Go {
                  Reset => Bump
                    with { S: Other.Nix }
                }
              }
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(24, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS0029");
    }

    [Fact]
    public void OffendingVerifyInput_IsRefusedAtAnalysis_AndItsManifestCSharpIsCS1503()
    {
        // A verify row's input is the subject
        // application's argument — ManifestEmitter splices it verbatim into
        // `Weight(Other.Nix)` in the generated verify manifest.
        var module = TrulicParser.Parse("""
            module Test.ForeignValueVerify

            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            pure Weight(s: Status): Integer
              verify "smoke" {
                (Other.Nix) is 1
              }
            {
              return 1;
            }
            """);

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(14, diag.Location.Line);

        AssertEmittedCSharpFails(module, "CS1503");
    }

    /// <summary>Compiles the module's FULL emit — domain code and verify
    /// manifests — and asserts it fails with the given Roslyn error id, pinning
    /// what the author would be shown without the Trulic diagnostic.</summary>
    private static void AssertEmittedCSharpFails(Trulic.Compiler.Ast.ModuleDecl module, string roslynId)
    {
        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ForeignValueLeak_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.False(result.Success);
        Assert.Contains(
            result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
            d => d.Id == roslynId);
    }

    private static object Construct(Type unionType, string variant, object[] args)
    {
        if (args.Length == 0)
        {
            var field = unionType.GetField(variant, BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(field);
            return field!.GetValue(null)!;
        }

        var factory = unionType.GetMethod(variant, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(factory);
        return factory!.Invoke(null, args)!;
    }

    private static Assembly Compile(Trulic.Compiler.Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "ForeignValueOk_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}
