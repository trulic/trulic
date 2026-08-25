using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Inside a transition, a subject field reaches the generated method's
/// <c>self</c> whatever the path is spelled like (#652, fixed in #602 review
/// round 26).
/// <para>
/// The <c>self.</c> rewrite had a case for a bare identifier and none for a
/// dotted path — a capitalized head parses as a
/// <c>QualifiedIdentifierExpr</c>, and the walk simply had no case for that
/// node. A dotted path was rewritten only as a side effect of the
/// qualified-call UFCS branch, and only when that lowering SUCCEEDED, which
/// makes a lowering-eligibility test stand in for a scoping question.
/// </para>
/// <para>
/// The reported instance was an intrinsic on a field path. The axis is the
/// POSITION the path appears in, and crossing it found three more: a plain
/// nested field read, a nested read inside a guard, and an intrinsic on a
/// depth-one field — each emitting its head verbatim into the transitions class
/// (CS0103) on an analysis-clean program. The bare-field control beside them was
/// always correct, which is what made the absence invisible.
/// </para>
/// </summary>
public class TransitionFieldPathTests
{
    private static string Doc(string withBody, string extraFields = "", string extraExample = "") => $$"""
        module App

        union State {
          Open
          Closed
        }

        shape Inner {
          Flags: List<Integer>
          N: Integer
        }

        shape Doc {
          Info: Inner
          Status: State
          Count: Integer
        {{extraFields}}
          example Ready {
            Info: Inner { Flags: [1], N: 5 }
            Status: State.Open
            Count: 0
        {{extraExample}}
          }

          transitions on Status {
            verify "closing sets the count" {
              Close(Doc.Ready) is { Count: 1 }
            }

            Close() {
              Open => Closed
                with {
        {{withBody}}
                }
            }
          }
        }
        """;

    private static readonly Dictionary<string, string> Positions = new(StringComparer.Ordinal)
    {
        // The reported instance: an intrinsic whose RECEIVER is a field path.
        // `TryRewriteUfcsCall` refuses reserved intrinsic names, so the only
        // branch that rewrote a dotted path never fired.
        ["an intrinsic on a nested field path"] = Doc("""
                      Count: match Info.Flags.contains(1) {
                        true => 1
                        false => 2
                      }
            """),

        // Not a call at all. No UFCS branch could ever have reached this one,
        // which is what shows the defect is the missing node case rather than
        // the intrinsic refusal.
        ["a nested field read as a value"] = Doc("          Count: Info.N"),

        // The same path inside a guard rather than a value position.
        ["a nested field read inside a guard"] = Doc("""
                      Count: match Info.N > 0 {
                        true => 1
                        false => 2
                      }
            """),

        // Depth ONE — no nesting, just a capitalized head, which is enough to
        // make the parser produce a qualified identifier instead of a member
        // access. The reported instance held depth fixed at two.
        ["an intrinsic on a depth-one field"] = Doc("""
                      Count: match Tags.contains(1) {
                        true => 1
                        false => 2
                      }
            """, "  Tags: List<Integer>\n", "    Tags: [1]\n"),

        // The control. A bare field was always rewritten correctly, so without
        // this cell the grid could pass on a rewrite that had stopped running.
        ["a bare field (control)"] = Doc("          Count: Count + 1"),
    };

    public static TheoryData<string> PositionNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Positions.Keys)
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(PositionNames))]
    public void EveryFieldPathPositionReachesSelf(string position)
    {
        var modules = new List<ModuleDecl> { TrulicParser.Parse(Positions[position]) };

        var analysis = SemanticAnalyzer.Analyze(modules);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(Array.Empty<string>(), analysisErrors);

        var emitted = CodeGenPipeline.EmitProject(modules, ["App.trulic"], config: null).ToList();

        var compilation = CSharpCompilation.Create(
            "TransitionFieldPath_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        var errors = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Id} {d.Location}: {d.GetMessage()}")
            .ToArray();

        Assert.True(result.Success,
            $"'{position}' names a field of the transition subject, which the generated method "
            + "receives as `self`. A head left unrewritten is a name the transitions class does "
            + "not have:\n" + string.Join(Environment.NewLine, errors));
    }

    /// <summary>
    /// #710 RETIRED by #835's slot rule. The cells above cross where a `with`
    /// value's field path is SPELLED; this one crosses the value's TYPE.
    /// Nothing compared it against the field it wrote, so a `String` parameter
    /// went into an `Integer` field, analysis stayed clean, and Roslyn reported
    /// CS0029 instead of Trulic. A transition `with` is a declared scalar slot
    /// like any other, and TRULIC2115 now answers it.
    /// </summary>
    [Fact]
    public void WithUpdateValueTypeMismatch_IsRefused()
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.WithUpdateTypeMismatch
                union DoorState {
                  Open
                  Shut
                }
                error DoorError {
                  Blocked
                }
                shape Door {
                  Payload: Integer
                  Status: DoorState

                  example Opened {
                    Payload: 1
                    Status: DoorState.Open
                  }

                  transitions on Status {
                    verify "close" {
                      Close(Door.Opened, "x") is { Status: DoorState.Shut }
                    }

                    Close(n: String) {
                      Open => Shut
                        with { Payload: n }
                    }
                  }
                }
                """)]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal(
            [Trulic.Compiler.Diagnostics.DiagnosticCodes.ScalarSlotTypeMismatch],
            outcome.DiagnosticCodes);
    }
}
