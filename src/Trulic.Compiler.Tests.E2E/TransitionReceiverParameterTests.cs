using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config.ConfigSeverityPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class TransitionReceiverParameterTests
{
    [Theory]
    [InlineData("shape", "  Status: St\n", " on Status", "Off => On")]
    [InlineData("entity", "  Id: Uuid\n  Status: St\n", " on Status", "Off => On")]
    [InlineData("shape", "  Note: String\n", "", "_ => unchanged")]
    public void StateTakingRecordEntries_RejectSelfAtEachParameter(
        string kind, string fields, string target, string arrow)
    {
        var source = $$"""
            module Probe.Receiver
            union St {
              Off
              On
            }
            {{kind}} Device {
            {{fields}}  transitions{{target}} {
                Move(self: String): {{arrow}}
                Wait(self: String): {{arrow}}
              }
            }
            """;
        var firstParameterLine = 8 + fields.Count(c => c == '\n');
        Assert.Collection(Errors(source),
            diagnostic => AssertReceiverError(diagnostic, "Move", firstParameterLine),
            diagnostic => AssertReceiverError(diagnostic, "Wait", firstParameterLine + 1));
    }

    [Fact]
    public void StateTakingUnionEntry_RejectsSelfAtTheParameter()
    {
        var source = """
            module Probe.Receiver
            union St {
              Off
              On
              transitions {
                Move(self: String): Off => On
              }
            }
            """;
        AssertReceiverError(Assert.Single(Errors(source)), "Move", 6);
    }

    [Fact]
    public void CopiedEntries_ReportOnlyTheWrittenDeclaration()
    {
        const string lifecycle = """
            module Probe.Lifecycle
            union St {
              Off
              On
              transitions {
                Move(self: String): Off => On
              }
            }
            """;
        const string governor = """
            module Probe.Governor
            import Probe.Lifecycle { St }
            shape Device {
              Status: St
              Note: String
              transitions on Status {
                Move(note: String)
                  with { Note: note }
              }
            }
            """;
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(lifecycle), TrulicParser.Parse(governor)]);
        var error = Assert.Single(result.ModuleDiagnostics,
            item => item.Diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("Probe.Lifecycle", error.ModuleName);
        AssertReceiverError(error.Diagnostic, "Move", 6);
    }

    [Fact]
    public void ReceiverReads_AndOrdinaryParameters_ExecuteTheirRows()
    {
        const string source = """
            module Probe.Receiver

            pure Echo(self: String): String
              verify "echo" { ("echo") == "echo" }
            {
              return self;
            }

            union St {
              On(Reason: String)

              transitions {
                Start(self: String): init => On(self)

                verify "start" { Start("created") is On("created") }
              }
            }

            shape Device {
              Status: Status
              Note: String

              example Idle {
                Status: Status.Off
                Note: "from host"
              }

              transitions on Status {
                Move(reason: String): Off => On(self.Note + reason)

                verify "move" {
                  Move(Device.Idle, " and parameter") is { Status: Status.On("from host and parameter") }
                }
              }
            }

            union Status {
              Off
              On(Reason: String)
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(
            ["echo: Pass", "move: Pass", "start: Pass"],
            ListSlotElementGridTests.RunRows([source], withActual: false).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The written list against its own signature (#1585): every host kind,
    /// a creation entry where the host may hold one (only a union creates
    /// its state), and a second parameter that is distinct, repeats the
    /// first, or takes the emitted name of the block's capability.
    /// </summary>
    public static TheoryData<string, bool, string> SecondParameterCells()
    {
        var cells = new TheoryData<string, bool, string>();
        foreach (var host in new[] { "union", "shape", "entity" })
        foreach (var creation in new[] { false, true })
        foreach (var second in new[] { "b", "a", "moment" })
            if (host == "union" || !creation)
                cells.Add(host, creation, second);
        return cells;
    }

    [Fact]
    public void SecondParameterGrid_HasEveryCellItsAxesAdmit() => Assert.Equal(12, SecondParameterCells().Count);

    [Theory]
    [MemberData(nameof(SecondParameterCells))]
    public void SecondParameter_IsReportedAtItselfWhenItsEmittedNameIsTaken(string host, bool creation, string second)
    {
        var entry = $"{(creation ? "Make" : "Move")}(a: String, {second}: String): {(creation ? "init" : "Off")} => On(a)";
        var block = $$"""
              transitions{{(host == "union" ? "" : " on Status")}} {
                using [Moment]
                {{entry}}
              }
            """;
        var source = $$"""
            module Probe
            union St {
              Off
              On(Reason: String)
            {{(host == "union" ? block : "")}}
            }
            {{(host == "union" ? "" : $"{host} Device {{\n{(host == "entity" ? "  Id: Uuid\n" : "")}  Status: St\n{block}\n}}")}}
            """;
        var errors = Errors(source);
        if (second == "b")
        {
            Assert.Empty(errors);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal("TRULIC2003", error.Code);
        var taken = second == "a" ? "a parameter named 'a'" : "the capability 'Moment' as 'moment'";
        Assert.Equal($"Transition '{entry[..4]}' already takes {taken}. Rename this parameter.", error.Message);
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(entry, StringComparison.Ordinal));
        Assert.Equal(new SourceLocation(line + 1, lines[line].LastIndexOf($"{second}: String", StringComparison.Ordinal) + 1), error.Location);
    }

    [Fact]
    public void DecoratingParameterNamedLikeTheUnionsCapability_IsReportedAtTheParameter()
    {
        const string source = """
            module Probe
            union St {
              Off
              On(Reason: String)
              transitions {
                using [Moment]
                Move(note: String): Off => On(note)
              }
            }
            shape Device {
              Status: St
              Note: String
              transitions on Status {
                Move(moment: String) with { Note: moment }
              }
            }
            """;
        var error = Assert.Single(Errors(source));
        Assert.Equal("TRULIC2003", error.Code);
        Assert.Equal(
            "Transition 'Move' already takes the capability 'Moment' of union 'St' as 'moment'. Rename this parameter.",
            error.Message);
        Assert.Equal(new SourceLocation(14, 10), error.Location);
    }

    /// <summary>
    /// The union's capability is checked as the block's own would be: once
    /// per parameter, the repeated name first, and only on a clauses-only
    /// entry, since an arrow here is refused and inherits nothing.
    /// </summary>
    [Theory]
    [InlineData("Move(moment: String, moment: String) with { Note: moment }",
        "14:10 Transition 'Move' already takes the capability 'Moment' of union 'St' as 'moment'. Rename this parameter.",
        "14:26 Transition 'Move' already takes a parameter named 'moment'. Rename this parameter.")]
    [InlineData("Move(moment: String): Off => On(moment)",
        "14:5 transition 'Move' in the `transitions on Status` block of shape 'Device' declares an arrow, but union 'St' "
            + "declares its graph in its own `transitions` block; this block adds clauses only")]
    public void DecoratingEntry_ReportsTheUnionsCapabilityAsItsOwnBlockWould(string entry, params string[] expected)
    {
        var source = $$"""
            module Probe
            union St {
              Off
              On(Reason: String)
              transitions {
                using [Moment]
                Move(note: String): Off => On(note)
              }
            }
            shape Device {
              Status: St
              Note: String
              transitions on Status {
                {{entry}}
              }
            }
            """;
        var errors = Errors(source);
        Assert.Equal(expected, errors
            .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Message}"));
        Assert.All(errors, d => Assert.Equal("TRULIC2003", d.Code));
    }

    [Fact]
    public void DecoratingParameterNamedLikeTheUnionsCapability_KeepsTheBlocksOtherErrors()
    {
        const string source = """
            module Probe
            union St {
              Off
              On(Reason: String)
              transitions {
                using [Moment]
                Move(note: String): Off => On(note)
              }
            }
            entity Device {
              Id: Uuid
              Status: St
              Note: String
              transitions on Status {
                Move(moment: String) with { Wrong: moment }
              }
            }
            """;
        Assert.Collection(Errors(source).OrderBy(d => d.Location.Column),
            collision =>
            {
                Assert.Equal("TRULIC2003", collision.Code);
                Assert.Equal(new SourceLocation(15, 10), collision.Location);
            },
            field =>
            {
                Assert.Equal("TRULIC2010", field.Code);
                Assert.Equal("Field 'Wrong' does not exist on 'Device'.", field.Message);
                Assert.Equal(new SourceLocation(15, 33), field.Location);
            });
    }

    [Fact]
    public void RepeatedParameter_IsReportedOnceAtTheSecond_EvenWhenADecoratingBlockCopiesIt()
    {
        const string source = """
            module Probe
            union St {
              Off
              On(Reason: String)
              transitions {
                Move(reason: String, reason: String): Off => On(reason)
              }
            }
            shape Device {
              Status: St
              Note: String
              transitions on Status {
                Move with { Note: "moved" }
              }
            }
            """;
        var error = Assert.Single(Errors(source));
        Assert.Equal("TRULIC2003", error.Code);
        Assert.Equal("Transition 'Move' already takes a parameter named 'reason'. Rename this parameter.", error.Message);
        Assert.Equal(new SourceLocation(6, 26), error.Location);
    }

    [Fact]
    public void DistinctNames_ForwardTheValueAndTheCapability_AndMomentStaysFreeWithoutIt()
    {
        const string source = """
            module Probe

            union Stamped {
              Off
              On(Reason: String, At: Instant)

              transitions {
                using [Moment]
                Move(note: String): Off => On { Reason: note, At: Moment }

                verify "stamped" {
                  Move(Off, "note", Moment: "2026-01-20T00:00:00Z") is On { Reason: "note", At: "2026-01-20T00:00:00Z" }
                }
              }
            }

            union Plain {
              Off
              On(Reason: String)

              transitions {
                Make(moment: String): init => On(moment)
                Move(moment: String): Off => On(moment)

                verify "make" { Make("made") is On("made") }
                verify "move" { Move(Off, "moved") is On("moved") }
              }
            }
            """;
        Assert.Empty(Errors(source));
        Assert.Equal(
            ["make: Pass", "move: Pass", "stamped: Pass"],
            ListSlotElementGridTests.RunRows([source], withActual: false).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ReservedReceiver_IsNonOverridable()
    {
        const string code = DiagnosticCodes.ReservedTransitionReceiverParameter;
        Assert.StartsWith("TRULIC2", code, StringComparison.Ordinal);
        Assert.False(ConfigSeverityPolicyFunctions.IsOverridable(2, code));
    }

    private static Diagnostic[] Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();

    private static void AssertReceiverError(Diagnostic diagnostic, string entry, int line)
    {
        Assert.Equal("TRULIC2192", diagnostic.Code);
        Assert.Equal($"Transition '{entry}' already takes its state as 'self'. Rename this parameter.", diagnostic.Message);
        Assert.Equal(new SourceLocation(line, 10), diagnostic.Location);
    }
}
