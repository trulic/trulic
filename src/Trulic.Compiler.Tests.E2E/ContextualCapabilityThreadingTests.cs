using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A call to a <c>contextual</c> callee carries the capability arguments its
/// emitted signature requires (#655), or the caller is refused for not holding
/// them (TRULIC2119, #655's last paragraph and #657).
/// <para>
/// <c>FunctionEmitter</c> appends one required parameter per declared capability
/// (ADR-0011); a body call site emitting the written arguments alone makes an
/// ordinary call C# with too few arguments (CS7036) on a program analysis
/// accepts. The manifest emitter threads capabilities too, so the two call
/// paths read one signature and must agree about it.
/// </para>
/// <para>
/// A cell states BOTH verdicts: the exact Trulic diagnostic codes analysis
/// reports, and the exact Roslyn codes the emit produces. Clean on both is the
/// default. A cell with a Trulic code is REFUSED, so it never reaches the
/// emitter and its Roslyn set is empty by construction; a cell with a Roslyn
/// code is a program analysis accepts and the host rejects.
/// <see cref="Trulic.Compiler.Analysis.CallCapabilityAnalyzer"/> states which
/// relations TRULIC2119 refuses and which scopes it leaves to the host.
/// </para>
/// <para>
/// Every non-clean cell names the issue that explains it, asserted in BOTH
/// directions, so a change that fixes one fails here rather than passing
/// silently.
/// </para>
/// </summary>
public class ContextualCapabilityThreadingTests
{
    private const string Moment = "2026-01-01T00:00:00Z";
    private const string Cause = "11111111-1111-1111-1111-111111111111";

    private static string Prog(string calleeCaps, string callerCaps, string callerVerify, string call)
    {
        var calleeMoment = calleeCaps.Length > 0 ? $", Moment: \"{Moment}\"" : "";
        return $$"""
            module App

            contextual Read(n: Integer): Boolean
              {{calleeCaps}}
            {
              return n > 0

              verify "reads" {
                (1{{calleeMoment}}) == true
                (0{{calleeMoment}}) == false
              }
            }

            contextual Pick(n: Integer): Integer
              {{callerCaps}}
            {
              return match {{call}} {
                true => 1
                false => 2
              }

              verify "smoke" {
            {{callerVerify}}
              }
            }
            """;
    }

    private const string ShapeReceiver = """
        module App

        shape Settings {
          N: Integer

          example One {
            N: 1
          }
        }

        contextual Read(s: Settings): Boolean
          using [Moment]
        {
          return s.N > 0

          verify "reads" {
            (Settings.One, Moment: "2026-01-01T00:00:00Z") == true
          }
        }

        contextual Pick(s: Settings): Integer
          using [Moment]
        {
          return match Read(s) {
            true => 1
            false => 2
          }

          verify "smoke" {
            (Settings.One, Moment: "2026-01-01T00:00:00Z") == 1
          }
        }
        """;

    /// <param name="Trulic">
    /// The exact set of Trulic error codes analysis must report. Empty means
    /// analysis accepts the program. A non-empty set means it is REFUSED, so
    /// nothing is emitted and <paramref name="Roslyn"/> must be empty.
    /// </param>
    /// <param name="Roslyn">
    /// The exact set of C# error codes the emit must produce. Empty is clean;
    /// a non-empty set is a defect asserted in both directions against the issue
    /// named beside it.
    /// </param>
    public sealed record Cell(string Source, string[] Trulic, string[] Roslyn, string Why);

    private static readonly Dictionary<string, Cell> Cells = new(StringComparer.Ordinal)
    {
        ["caller and callee declare the same capability"] = new(
            Prog("using [Moment]", "using [Moment]",
                $"    (1, Moment: \"{Moment}\") == 1\n    (0, Moment: \"{Moment}\") == 2",
                "Read(n)"),
            [], [], "the reported shape"),

        ["the caller declares more than the callee needs"] = new(
            Prog("using [Moment]", "using [Moment, CauseId]",
                $"    (1, Moment: \"{Moment}\", CauseId: \"{Cause}\") == 1\n"
                + $"    (0, Moment: \"{Moment}\", CauseId: \"{Cause}\") == 2",
                "Read(n)"),
            [], [], "only the callee's declared capabilities are passed, in its declared order"),

        ["a shape argument"] = new(ShapeReceiver, [], [], "the caller passes the clock after the shape"),

        ["the callee declares no capabilities (control)"] = new(
            Prog("", "using [Moment]",
                $"    (1, Moment: \"{Moment}\") == 1\n    (0, Moment: \"{Moment}\") == 2",
                "Read(n)"),
            [], [], "nothing to thread; without this the grid could pass on a rule that threads always"),

        // The caller has no `causeId` to pass. Threading a name that is not in
        // scope would turn CS7036 into CS0103, so the emitter declines — and the
        // program is now refused before it reaches the emitter at all.
        ["the caller lacks a capability the callee needs"] = new(
            Prog("using [Moment, CauseId]", "using [Moment]",
                $"    (1, Moment: \"{Moment}\") == 1\n    (0, Moment: \"{Moment}\") == 2",
                "Read(n)"),
            ["TRULIC2119"], [], "#657 — the caller cannot supply 'CauseId'"),

        ["a pure caller of a capability-bearing callee"] = new(
            PureCaller("using [Moment]", "Stamp(s)"),
            ["TRULIC2119"], [], "#655's last paragraph — a pure function holds no capability"),

        ["a pure caller of a callee that needs nothing (control)"] = new(
            PureCaller("", "Stamp(s)"),
            [], [], "purity alone refuses nothing; the relation is over the CAPABILITIES"),

        // A pattern head is a binder, not a call site, so a variant that shares
        // a capability-bearing function's name is legal on both sides. The
        // payload is what makes the cell able to fail: a payload-less variant
        // never parses as a call.
        ["a match arm pattern spelled like the callee"] = new(
            PatternHead("""
                  return match s {
                    Ready(a) => a
                    Idle => 0
                  };
                """),
            [], [], "probes/979-a-pattern-head-spelled-like-a-contextual-function"),

        ["a table row pattern spelled like the callee"] = new(
            PatternHead("""
                  return table (s, flag) {
                    (Ready(a), true) => a
                    (Ready(a), _) => a
                    (Idle, _) => 0
                  };
                """),
            [], [], "probes/979-a-pattern-head-spelled-like-a-contextual-function"),

        // A read model's fact holds no capability even where its block
        // declares one (#744): the fold takes the record and its facts only.
        // Re-expressed from "a projection handler" (D5), a scope this rule did
        // not reach, which the host refused (CS7036).
        ["a read model's fact"] = new(
            OutsideAFunction("""
                union Ev {
                  Tick(N: Integer)
                }

                shape Counter {
                  Total: Integer

                  transitions {
                    using [Moment]
                    init { Total: 0 }

                    Ev {
                      Tick: _ => with { Total: Bump(Total) }
                    }

                    verify "counts" {
                      [
                        Ev.Tick { N: 1 },
                      ] is { Total: 1 }
                    }
                  }
                }
                """),
            ["TRULIC2119"], [], "probes/979-a-contextual-call-in-a-read-model-fact"),

        // A pure subject and a static example supply no capabilities.
        ["a verify row's expectation"] = new(
            OutsideAFunction("""
                pure Id(n: Integer): Integer
                {
                  return n

                  verify "id" {
                    (1) == Bump(1)
                  }
                }
                """),
            ["TRULIC2119"], [], "probes/979-a-contextual-call-in-a-verify-row"),

        ["an example value"] = new(
            OutsideAFunction("""
                shape Item {
                  N: Integer

                  example One {
                    N: Bump(1)
                  }
                }
                """),
            ["TRULIC2119"], [], "probes/979-a-contextual-call-in-an-example-value"),

        // A declaration's check runs wherever a value of the type is built,
        // so it holds no capability (#979).
        ["a shape's declaration check"] = new(
            ReadyCaller("""
                shape Item {
                  N: Integer

                  check Ready(N)
                    rejects ItemError.NotReady

                  example One {
                    N: 1
                  }
                }
                """),
            ["TRULIC2119"], [], "probes/979-a-contextual-call-in-a-shape-check"),

        // The ENTITY twin of the cell above. §4.4 says "shape or entity", and a
        // claim about entities that only shapes measure is a claim about a gate.
        ["an entity's declaration check"] = new(
            ReadyCaller("""
                entity Item {
                  Id: Uuid
                  N: Integer

                  check Ready(N)
                    rejects ItemError.NotReady

                  example One {
                    Id: "11111111-1111-1111-1111-111111111111"
                    N: 1
                  }
                }
                """),
            ["TRULIC2119"], [], "an entity's check runs wherever a value is built, as a shape's does"),

        // The same scope with a FUNCTION of the shape's name beside it. Types
        // and functions have separate namespaces, so both declarations answer
        // to `App.Guard`; the check is still the shape's, and the pure
        // function's empty capability set is not what governs it.
        ["a shape's declaration check, a function sharing its name"] = new(
            ReadyCaller("""
                shape Guard {
                  N: Integer

                  check Ready(N)
                    rejects ItemError.NotReady

                  example One {
                    N: 1
                  }
                }

                pure Guard(n: Integer): Integer
                {
                  return n

                  verify "guard" {
                    (1) == 1
                  }
                }
                """),
            ["TRULIC2119"], [], "a name is not an identity: the check keeps its own scope"),

        ["a refined alias's check"] = new(
            ReadyCaller("""
                type Positive: Integer
                  check Ready(value) rejects InvalidPositive("value must be ready")
                """),
            ["TRULIC2119"], [], "probes/979-a-contextual-call-in-an-alias-check"),

        ["a transition arrow's check"] = new(
            TransitionCaller(""),
            ["TRULIC2119"], [], "probes/979-a-contextual-call-in-a-transition-arrow"),

        ["a transition arrow's check, block declaring the capability"] = new(
            TransitionCaller("    using [Moment]\n"),
            [], [],
            "probes/979-a-contextual-call-in-a-transition-arrow-with-a-clause"),

        // The RECEIVER SHAPE axis. The answer does not depend on it: the
        // emitter keys its capability map by the member's BARE name, so every
        // row here reads the same.
        ["a shape argument from a parameter"] = new(
            Receiver("  return Read(s);"),
            ["TRULIC2119"], [], "the caller needs the clock"),

        ["a shape argument from a let"] = new(
            Receiver("  let t = s;\n  return Read(t);"),
            ["TRULIC2119"], [], "an inferred binding carries the type the binder gave it"),

        ["a shape argument from a call result"] = new(
            Receiver("  return Read(Echo(s));"),
            ["TRULIC2119"], [], "the caller needs the clock for a nested call"),

        ["a receiver whose type the callee does not take"] = new(
            $$"""
                module App

                shape Settings {
                  N: Integer

                  example One {
                    N: 1
                  }
                }

                shape Widget {
                  W: Integer

                  example One {
                    W: 1
                  }
                }

                contextual Read(s: Settings): Boolean
                  using [Moment]
                {
                  return s.N > 0

                  verify "reads" {
                    (Settings.One, Moment: "{{Moment}}") == true
                  }
                }

                pure Pick(other: Widget): Boolean
                {
                  return other.Read()

                  verify "picks" {
                    (Widget.One) == false
                  }
                }
                """,
            ["TRULIC2119", "TRULIC2123"], [],
            "the capability and closed-member rules report their independent refusals"),
    };

    /// <summary>
    /// One capability-bearing callee over a shape receiver, plus a pure caller
    /// whose body the row supplies. The receiver's shape is the axis.
    /// </summary>
    private static string Receiver(string body) => $$"""
        module App

        shape Settings {
          N: Integer

          example One {
            N: 1
          }
        }

        contextual Read(s: Settings): Boolean
          using [Moment]
        {
          return s.N > 0

          verify "reads" {
            (Settings.One, Moment: "{{Moment}}") == true
          }
        }

        pure Echo(s: Settings): Settings
        {
          return s

          verify "echoes" {
            (Settings.One) == Settings.One
          }
        }

        pure Pick(s: Settings): Boolean
        {
        {{body}}

        verify "picks" {
          (Settings.One) == true
        }
        }
        """;

    /// <summary>A capability-bearing predicate plus one declaration that calls
    /// it from a scope that is not a function.</summary>
    private static string ReadyCaller(string caller) => $$"""
        module App

        error ItemError {
          NotReady
        }

        contextual Ready(n: Integer): Boolean
          using [Moment]
        {
          return n > 0

          verify "ready" {
            (1, Moment: "{{Moment}}") == true
          }
        }

        {{caller}}
        """;

    /// <summary>A transition arrow whose check calls a capability-bearing
    /// function, with and without a clause on the block.</summary>
    private static string TransitionCaller(string clause) => $$"""
        module App

        union Status {
          Draft
          Live
        }

        error GoError {
          NotReady
        }

        contextual Ready(n: Integer): Boolean
          using [Moment]
        {
          return n > 0

          verify "ready" {
            (1, Moment: "{{Moment}}") == true
            (0, Moment: "{{Moment}}") == false
          }
        }

        entity Item {
          Id: Uuid
          N: Integer
          Status: Status

          transitions on Status {
        {{clause}}    Go {
              Draft => Live
                check Ready(N)
                  rejects GoError.NotReady
            }

            verify "goes live" {
              Go(Item.Start) is { Status: Status.Live }
              Go(Item.Blocked) rejects GoError.NotReady
            }
          }

          example Start {
            Id: "11111111-1111-1111-1111-111111111111"
            N: 1
            Status: Status.Draft
          }

          example Blocked {
            Id: "22222222-2222-2222-2222-222222222222"
            N: 0
            Status: Status.Draft
          }
        }
        """;

    private static string PureCaller(string calleeCaps, string call)
    {
        var calleeMoment = calleeCaps.Length > 0 ? $", Moment: \"{Moment}\"" : "";
        return $$"""
            module App

            contextual Stamp(s: String): String
              {{calleeCaps}}
            {
              return s

              verify "stamp" {
                ("x"{{calleeMoment}}) == "x"
              }
            }

            pure Caller(s: String): String
            {
              return {{call}}

              verify "caller" {
                ("p") == "p"
              }
            }
            """;
    }

    /// <summary>
    /// A pure fold whose pattern head is spelled like a capability-bearing
    /// <c>contextual</c> function. The variant CARRIES a payload, which is what
    /// makes the pattern parse as a call in the first place.
    /// </summary>
    private static string PatternHead(string body) => $$"""
        module App

        union Signal {
          Ready(Amount: Integer)
          Idle
        }

        contextual Ready(n: Integer): Boolean
          using [Moment]
        {
          return n > 0

          verify "ready" {
            (1, Moment: "{{Moment}}") == true
          }
        }

        pure Fold(s: Signal, flag: Boolean): Integer
        {
        {{body}}

        verify "folds" {
          (Signal.Ready(2), true) == 2
          (Signal.Idle, false) == 0
        }
        }
        """;

    /// <summary>
    /// One capability-bearing callee, plus a declaration that calls it from a
    /// scope holding no <c>using [...]</c> clause.
    /// </summary>
    private static string OutsideAFunction(string caller) => $$"""
        module App

        contextual Bump(n: Integer): Integer
          using [Moment]
        {
          return n + 1

          verify "bump" {
            (1, Moment: "{{Moment}}") == 2
          }
        }

        {{caller}}
        """;

    public static TheoryData<string> CellNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Cells.Keys)
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(CellNames))]
    public void EveryCapabilityRelationEmitsItsDeclaredResult(string cellName)
    {
        var cell = Cells[cellName];
        var modules = new List<ParsedModule> { TrulicParser.Parse(cell.Source) };

        var analysis = SemanticAnalyzer.Analyze(modules);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(cell.Trulic.OrderBy(c => c, StringComparer.Ordinal).ToArray(), analysisErrors);

        // A refused program is never emitted, so its Roslyn set is empty by
        // construction rather than by measurement. Stating both here keeps a
        // cell from claiming a host verdict the pipeline would never reach.
        if (cell.Trulic.Length > 0)
        {
            Assert.Empty(cell.Roslyn);
            return;
        }

        var emitted = CodeGenPipeline.EmitProject(modules, ["App.trulic"], config: null).ToList();

        var compilation = CSharpCompilation.Create(
            "CapabilityThreading_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        var codes = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(cell.Roslyn.OrderBy(c => c, StringComparer.Ordinal).ToArray(), codes);
    }

    [Fact]
    public void TheCallerPassesTheIntegerAndTheClock()
    {
        var modules = new List<ParsedModule>
        {
            TrulicParser.Parse(Prog("using [Moment]", "using [Moment]",
                $"    (1, Moment: \"{Moment}\") == 1\n    (0, Moment: \"{Moment}\") == 2",
                "Read(n)")),
        };
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject(modules, ["App.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "CapabilityThreadingExec_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "call with an integer and a clock");
        var assembly = System.Reflection.Assembly.Load(pe.ToArray());

        var pick = assembly.GetType("App.AppFunctions")!.GetMethod(
            "Pick",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.NotNull(pick);

        var moment = DateTimeOffset.Parse(Moment, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(1L, pick!.Invoke(null, [1L, moment]));
        Assert.Equal(2L, pick.Invoke(null, [0L, moment]));
    }

    /// <summary>
    /// The remedy TRULIC2119's <c>help:</c> line names, taken literally and
    /// then RUN. The refused module from the pure-caller cell is rewritten with
    /// the caller declared <c>contextual … using [Moment]</c> and nothing else
    /// changed; it must analyse clean, compile, and answer.
    /// <para>
    /// Without this the refusal could be correct and its advice useless — a
    /// diagnostic that names a remedy no test applies is a claim about a claim.
    /// </para>
    /// </summary>
    [Fact]
    public void TheRemedyTheDiagnosticNames_BuildsAndAnswers()
    {
        var refused = new List<ParsedModule> { TrulicParser.Parse(PureCaller("using [Moment]", "Stamp(s)")) };
        Assert.Contains(
            SemanticAnalyzer.Analyze(refused).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.CallerLacksCalleeCapability);

        var remedied = PureCaller("using [Moment]", "Stamp(s)")
            .Replace("pure Caller(s: String): String", "contextual Caller(s: String): String\n  using [Moment]", StringComparison.Ordinal)
            .Replace("    (\"p\") == \"p\"", $"    (\"p\", Moment: \"{Moment}\") == \"p\"", StringComparison.Ordinal);
        var modules = new List<ParsedModule> { TrulicParser.Parse(remedied) };

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject(modules, ["App.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "CapabilityRemedy_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "the remedy TRULIC2119 names");
        var assembly = System.Reflection.Assembly.Load(pe.ToArray());

        var caller = assembly.GetType("App.AppFunctions")!.GetMethod(
            "Caller",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.NotNull(caller);

        var moment = DateTimeOffset.Parse(Moment, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("p", caller!.Invoke(null, ["p", moment]));
    }
}
