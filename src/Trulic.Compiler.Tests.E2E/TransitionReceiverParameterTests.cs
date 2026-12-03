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
