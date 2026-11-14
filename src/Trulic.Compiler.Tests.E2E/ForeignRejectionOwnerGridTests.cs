using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A check may reject with a rejection that another declaration owns: a
/// member of a declared error, or an inline rejection of another alias or
/// record, written <c>Code.Low</c> (language reference §4.2: where no clause
/// closes the set, the owner the head names is the error it raises). The grid
/// crosses the owner the head names with the position of the check. A cell
/// that analysis accepts compiles, runs every row Pass, and, where the check
/// belongs to a type, the type's <c>Create</c> returns the head's rejection.
/// A transition rejects only with a declared error (TRULIC2103), so its cells
/// of another owner are that refusal.
/// </summary>
public sealed class ForeignRejectionOwnerGridTests
{
    private static readonly string[] Owners =
        ["declared error", "alias", "record", "imported alias", "imported alias, qualified head"];

    private static readonly string[] Positions =
        [
            "shape", "entity", "alias", "shape with its own rejection", "function", "transition",
            "handling form, one owner", "handling form",
        ];

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var owner in Owners)
            foreach (var position in Positions)
                data.Add(owner, position);
        return data;
    }

    private static string? Refusal(string owner, string position) =>
        position == "transition" && owner != "declared error" ? "TRULIC2103" : null;

    [Fact]
    public void ThePopulation_IsEveryOwnerAtEveryPosition()
    {
        var outcomes = Cells().GroupBy(row => Refusal((string)row[0], (string)row[1]) ?? "clean")
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(
            new Dictionary<string, int> { ["clean"] = 36, ["TRULIC2103"] = 4 }.OrderBy(p => p.Key),
            outcomes.OrderBy(p => p.Key));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACheck_RejectsWithTheRejectionItsHeadNames(string owner, string position)
    {
        var sources = Sources(owner, position);
        if (Refusal(owner, position) is { } code)
        {
            var errors = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
                .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
                .Select(d => (d.Code, d.Message))
                .ToList();
            var ownerName = OwnerName(owner);
            Assert.Equal(
                [(code, $"Transition in entity 'Job' rejects '{ownerName}', which is not a declared error union; "
                    + $"a transition's rejection type must be an 'error' declaration — declare '{ownerName}' as an 'error'")],
                errors);
            return;
        }

        var (assembly, rows) = CompileAndRun(sources);
        Assert.Equal(Enumerable.Repeat("Pass", RowCount(owner, position)), rows);
        if (CreateRefusal(position) is not { } refused)
            return;
        var type = assembly.GetTypes().Single(t => t.Name == refused.Type && t.DeclaringType is null);
        var create = type.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;
        var outcome = AliasLandingE2ETests.Outcome(create.Invoke(null, refused.Arguments));
        Assert.False(outcome.IsOk);
        var payload = outcome.Payload!;
        if (position is "shape with its own rejection" or "handling form")
        {
            Assert.Equal("CreateRejection", payload.GetType().BaseType!.Name);
            payload = payload.GetType().GetProperty("Kind")!.GetValue(payload)!;
        }
        Assert.Equal("Low", payload.GetType().Name);
        Assert.Contains(OwnerName(owner), payload.GetType().FullName!.Split('.', '+'));
    }

    private static string OwnerName(string owner) => owner switch
    {
        "declared error" => "E",
        "record" => "Acct",
        _ => "Code",
    };

    /// <summary>The head the check writes.</summary>
    private static string Head(string owner) => owner == "imported alias, qualified head"
        ? "L.Code.Low"
        : $"{OwnerName(owner)}.Low";

    /// <summary>The spelling the clause and the rows write: a clause takes
    /// no module qualifier, so the qualified cell imports the alias by
    /// name as well.</summary>
    private static string Clause(string owner) => $"{OwnerName(owner)}.Low";

    private static (string Type, object[] Arguments)? CreateRefusal(string position) => position switch
    {
        "shape" or "entity" => ("Box", [1L, 0L]),
        "shape with its own rejection" => ("Box", [0L]),
        "alias" or "handling form, one owner" or "handling form" => ("Other", [0L]),
        _ => null,
    };

    private static int RowCount(string owner, string position) =>
        (owner == "declared error" ? 0 : 2) + position switch
        {
            "shape with its own rejection" => 3,
            "handling form, one owner" => 4,
            "handling form" => 6,
            _ => 2,
        };

    private const string Code = """
        type Code: Integer
          check value > 0 rejects Low
          verify "code" {
            (1) == 1
            (0) rejects Low
          }

        """;

    private static List<string> Sources(string owner, string position)
    {
        var head = Head(owner);
        var clause = Clause(owner);
        var imported = owner.StartsWith("imported", StringComparison.Ordinal);
        var declarations = owner switch
        {
            "declared error" => "error E {\n  Low\n}\n\n",
            "alias" => Code,
            "record" => """
                shape Acct {
                  B: Integer
                  check B > 0 rejects Low
                }

                pure MakeAcct(b: Integer): Integer
                  rejects Acct.Low
                  verify "acct" {
                    (1) == 1
                    (0) rejects Acct.Low
                  }
                {
                  let a = Acct { B: b };
                  return a.B;
                }

                """,
            _ => "",
        };
        var import = owner switch
        {
            "imported alias" => "import Fro.Lib\n\n",
            "imported alias, qualified head" => "import Fro.Lib as L { Code }\n\n",
            _ => "",
        };
        var body = position switch
        {
            "shape" or "entity" => $$"""
                {{position}} Box {
                  Id: Integer
                  N: Integer
                  check N > 0 rejects {{head}}
                }

                pure F(n: Integer): Integer
                  rejects {{clause}}
                  verify "f" {
                    (1) == 1
                    (0) rejects {{clause}}
                  }
                {
                  let b = Box { Id: 1, N: n };
                  return b.N;
                }
                """,
            "shape with its own rejection" => $$"""
                shape Box {
                  N: Integer
                  check N < 10 rejects Big
                  check N > 0 rejects {{head}}
                }

                pure F(n: Integer): Integer
                  rejects {{clause}} | Box.Big
                  verify "f" {
                    (1) == 1
                    (0) rejects {{clause}}
                    (10) rejects Box.Big
                  }
                {
                  let b = Box { N: n };
                  return b.N;
                }
                """,
            "alias" => $$"""
                type Other: Integer
                  check value > 0 rejects {{head}}

                pure F(n: Integer): Other
                  rejects {{clause}}
                  verify "f" {
                    (1) == 1
                    (0) rejects {{clause}}
                  }
                {
                  return n;
                }
                """,
            "handling form" => $$"""
                type Other: Integer
                  check value < 100 rejects Big
                  check value > 0 rejects {{head}}
                  verify "other" {
                    (1) == 1
                    (0) rejects {{clause}}
                    (100) rejects Big
                  }

                pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                    (100) == -2
                  }
                {
                  return match Other(i) {
                    {{clause}} => -1
                    Other.Big => -2
                    o => o.Value
                  };
                }
                """,
            "handling form, one owner" => $$"""
                type Other: Integer
                  check value > 0 rejects {{head}}
                  verify "other" {
                    (1) == 1
                    (0) rejects {{clause}}
                  }

                pure G(i: Integer): Integer
                  verify "g" {
                    (5) == 5
                    (0) == -1
                  }
                {
                  return match Other(i) {
                    {{clause}} => -1
                    o => o.Value
                  };
                }
                """,
            "transition" => $$"""
                union Phase {
                  Open
                  Done
                }

                entity Job {
                  Id: Integer
                  Status: Phase

                  transitions on Status {
                    Finish(n: Integer): Open => Done
                      check n > 0 rejects {{head}}

                    verify "finish" {
                      Finish(Job.Fresh, 1) is { Status: Phase.Done }
                      Finish(Job.Fresh, 0) rejects {{clause}}
                    }
                  }

                  example Fresh {
                    Id: 1
                    Status: Phase.Open
                  }
                }
                """,
            "function" => $$"""
                pure F(n: Integer): Integer
                  rejects {{clause}}
                  check n > 0 rejects {{head}}
                  verify "f" {
                    (1) == 1
                    (0) rejects {{clause}}
                  }
                {
                  return n;
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, null),
        };
        var sources = new List<string> { $"module Fro.An\n\n{import}{declarations}{body}\n" };
        if (imported)
            sources.Add($"module Fro.Lib\n\n{Code}");
        return sources;
    }

    /// <summary>Analyses, emits, compiles and runs every row of the
    /// modules; the rows' outcomes in manifest order.</summary>
    private static (Assembly Assembly, List<string> Rows) CompileAndRun(IReadOnlyList<string> sources)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the cell:\n" + string.Join("\n", errors));
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ForeignRejectionOwner_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, stream, emitted, "The cell did not compile");
        var assembly = Assembly.Load(stream.ToArray());
        var rows = EmittedManifest.EntriesIn(assembly)
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                return context.Outcome == VerifyOutcome.Pass ? "Pass" : $"{entry.Name}: {context.Outcome} {context.Message}";
            })
            .ToList();
        return (assembly, rows);
    }
}
