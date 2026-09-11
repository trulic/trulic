using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// TRULIC2119 over an <c>extern</c> caller, at the altitude the author meets it
/// (#655, #657).
/// <para>
/// The analyzer-level pin calls one rule directly, which answers on a program
/// the pipeline may refuse for other reasons first. This asserts the whole
/// <c>SemanticAnalyzer</c> verdict instead: TRULIC2119 is the ONLY error, so
/// the extern arm is reached on a program `compile check` genuinely judges
/// rather than one it was going to turn away anyway.
/// </para>
/// </summary>
public class ExternCallerPipelineTests
{
    private const string Library = """
        module Probe.Lib

        contextual Ready(n: Integer): Boolean
          using [Moment]
          verify "ready" {
            (1, moment: "2026-01-01T00:00:00Z") == true
          }
        {
          return n > 0;
        }
        """;

    private const string Host = """
        extern module Probe.Host impl "Host.impl.cs"

        import Probe.Lib

        error HostError {
          NotReady
        }

        public extern Hash(n: Integer): Result<Bytes, HostError>
          check Ready(n)
            rejects HostError.NotReady
          verify "hashes" {
            (1) == Bytes.Empty
            (0) rejects HostError.NotReady
          }
        """;

    [Fact]
    public void AnExternCheckClauseCallingAContextualFunction_IsRefusedAndNothingElseIs()
    {
        var modules = new List<ModuleDecl> { TrulicParser.Parse(Library), TrulicParser.Parse(Host) };

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.CallerLacksCalleeCapability, error.Code);
        Assert.Contains("An extern function holds no capability.", error.Message, StringComparison.Ordinal);
        Assert.Equal(
            "Call a function that requires no capability. An extern function cannot declare "
            + "one without losing its host implementation.",
            error.Help);
    }

    /// <summary>
    /// The same module with the capability-bearing call removed. Without this
    /// the cell above could pass on a fixture the pipeline refuses for a reason
    /// nobody read.
    /// </summary>
    [Fact]
    public void TheSameExternWithoutTheCall_IsAccepted()
    {
        var modules = new List<ModuleDecl>
        {
            TrulicParser.Parse(Library),
            TrulicParser.Parse(Host.Replace("check Ready(n)", "check n > 0", StringComparison.Ordinal)),
        };

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }
}
