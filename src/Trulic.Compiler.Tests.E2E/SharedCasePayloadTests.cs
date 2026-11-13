using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A bare case that two unions declare (<c>Held</c> of <c>S</c> and of
/// <c>T</c>) is the case of the union its slot asks for, so its payload is
/// judged as a qualified one is: a path is <c>TRULIC2010</c>, an unknown field
/// and a missing one are <c>TRULIC2070</c>. Before, the payload rules named no
/// case for the bare name, and each of these reached the host compiler. The
/// cells cross the payload's mistake with the two places a bare case fills a
/// slot: a <c>return</c> and a transition arrow's target. The whole payload is
/// the control: it compiles and its row runs.
/// </summary>
public sealed class SharedCasePayloadTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-shared-case-" + Guid.NewGuid().ToString("N"));

    public SharedCasePayloadTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Unions = """
        module Test.SharedCase

        shape Inner {
          A: Integer
        }

        union S {
          Held(H: Inner)
          Pair(H: Inner, N: Integer)
          Done
        }

        union T {
          Held(H: Inner)
          Pair(H: Inner, N: Integer)
          Done
        }

        """;

    /// <summary>The value each mistake writes, and the errors it gets, each at
    /// the column of its marker in the value.</summary>
    public static TheoryData<string, string> Cells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var place in new[] { "return", "arrow" })
            foreach (var mistake in new[] { "path", "unknown field", "missing field" })
                cells.Add(place, mistake);
        return cells;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ASharedBareCase_IsJudgedAsTheCaseItsSlotNames(string place, string mistake)
    {
        var value = mistake switch
        {
            "path" => "Held { H.A: 1 }",
            "unknown field" => "Held { Hx: Inner { A: 1 } }",
            _ => "Pair { H: Inner { A: 1 } }",
        };
        var source = Unions + Module(place, value);
        var line = source[..source.IndexOf(value, StringComparison.Ordinal)].Count(c => c == '\n') + 1;
        var head = source.IndexOf(value, StringComparison.Ordinal) - source.LastIndexOf('\n', source.IndexOf(value, StringComparison.Ordinal));
        var field = head + "Held { ".Length;
        string[] expected = mistake switch
        {
            "path" => [$"TRULIC2010 ({line},{field}) This construction sets 'H.A', a path; it builds the record, so it sets each field whole."],
            "unknown field" =>
            [
                $"TRULIC2070 ({line},{head}) Variant 'S.Held' construction is missing field 'H'.",
                $"TRULIC2070 ({line},{field}) Variant 'S.Held' has no field 'Hx'. Declared fields: H.",
            ],
            _ => [$"TRULIC2070 ({line},{head}) Variant 'S.Pair' construction is missing field 'N'."],
        };

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column).ThenBy(d => d.Code, StringComparer.Ordinal)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}");
        Assert.Equal(expected, errors);
    }

    [Theory]
    [InlineData("return")]
    [InlineData("arrow")]
    public void ASharedBareCaseSetWhole_CompilesAndItsRowRuns(string place)
    {
        File.WriteAllText(Path.Combine(_root, "Shared.trulic"), Unions + Module(place, "Held { H: Inner { A: 1 } }"));
        var run = VerifyRunner.Run(_root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        Assert.NotEmpty(run.Results);
        Assert.Empty(run.Results.Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
    }

    private static string Module(string place, string value) => place == "return"
        ? $$"""
            pure G(): S
              verify "builds" {
                () == S.Held { H: Inner { A: 1 } }
              }
            {
              return {{value}};
            }
            """
        : $$"""
            shape M {
              St: S

              transitions on St {
                init { St: S.Done }
                Go: Done => {{value}}

                verify "goes" {
                  Go(M { St: S.Done }) is { St: S.Held { H: Inner { A: 1 } } }
                }
              }
            }
            """;
}
