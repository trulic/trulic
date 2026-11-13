using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A transition row's head is its entry, even where a visible function shares
/// its name (language reference §3.5.1). The grid crosses how the function
/// <c>Take</c> is visible (none, declared in the module, or imported by name,
/// whole, through an alias, through an alias with a list) with the block that
/// owns the entry <c>Take</c> (a union's own block, a shape's whole-record
/// block, a shape's and an entity's <c>transitions on Status</c>, and a
/// shape's block that decorates its union's entry). Each cell holds one row of
/// each position: an equality or <c>is</c> row, a <c>rejects</c> row, a row
/// whose argument calls the function, and a <c>forall</c> claim. Every cell
/// analyses clean, compiles and runs every row Verified (the proof tier refuses
/// the claim over a decorated entry, pinned as such), and its generated
/// claims are those of the same module with the entry named <c>Z</c>.
/// The axes are hand-kept, and nothing derives them: an import form or an
/// owner the language adds is not crossed until a value here names it.
/// </summary>
public sealed class TransitionEntryNamedLikeAFunctionGridTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-entry-named-" + Guid.NewGuid().ToString("N"));

    public TransitionEntryNamedLikeAFunctionGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The function. It does not return its input, so the row whose
    /// argument calls it shows which declaration the call reached.</summary>
    private const string Function = """
        pure Take(n: Integer): Integer
          verify "take" {
            (1) == 101
          }
        {
          return n + 100;
        }
        """;

    private const string Library = "module Test.Lib\n\n" + Function + "\n";

    /// <summary>Each import form: the import line, whether the module declares
    /// the function itself, and how the argument row spells the call.</summary>
    private static readonly Dictionary<string, (string Import, bool Local, string Argument)> Imports = new()
    {
        ["none"] = ("", false, "101"),
        ["local"] = ("", true, "Take(1)"),
        ["by name"] = ("import Test.Lib { Take }", false, "Take(1)"),
        ["whole"] = ("import Test.Lib", false, "Take(1)"),
        ["alias"] = ("import Test.Lib as L", false, "L.Take(1)"),
        ["alias with list"] = ("import Test.Lib as L { Take }", false, "Take(1)"),
    };

    private static readonly string[] Owners = ["union", "record", "field", "entity", "decorating"];

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var import in Imports.Keys)
            foreach (var owner in Owners)
                data.Add(import, owner);
        return data;
    }

    /// <summary>The block owning entry <paramref name="e"/>, with one row of
    /// each position; <paramref name="argument"/> is 101 written as a call of
    /// the function where one is visible.</summary>
    private static string Owner(string owner, string e, string argument) => owner switch
    {
        "union" => $$"""
            union Seat {
              Open
              Shut(N: Integer)

              transitions {
                init Open
                {{e}}(n: Integer): Open => Shut(n)
                  check n > 0 rejects Bad.Low

                verify "rows" {
                  {{e}}(Open, 1) == Shut(1)
                  {{e}}(Open, 0) rejects Bad.Low
                  {{e}}(Open, {{argument}}) == Shut(101)
                }
                verify "claim" forall (n) where n > 0 {
                  {{e}}(Open, n) == Shut(n)
                }
              }
            }
            """,
        "record" => $$"""
            shape Seat {
              N: Integer

              transitions {
                {{e}}(n: Integer): _ => with { N: n }
                  check n > 0 rejects Bad.Low

                verify "rows" {
                  {{e}}(Seat { N: 0 }, 1) is { N: 1 }
                  {{e}}(Seat { N: 0 }, 0) rejects Bad.Low
                  {{e}}(Seat { N: 0 }, {{argument}}) is { N: 101 }
                }
                verify "claim" forall (n) where n > 0 {
                  {{e}}(Seat { N: 0 }, n) == Seat { N: n }
                }
              }
            }
            """,
        "field" or "entity" => FieldMachine(owner == "entity" ? "entity" : "shape", e, argument),
        "decorating" => $$"""
            union Door {
              Open
              Shut

              transitions {
                init Open
                {{e}}(n: Integer): Open => Shut
                  check n > 0 rejects Bad.Low

                verify "door" {
                  {{e}}(Open, 1) == Shut
                  {{e}}(Open, 0) rejects Bad.Low
                  {{e}}(Open, {{argument}}) == Shut
                }
              }
            }

            shape Seat {
              Status: Door
              N: Integer

              transitions on Status {
                {{e}}(m: Integer)
                  check m > 0 rejects Bad.Low
                  with { N: m }

                verify "rows" {
                  {{e}}(Seat { Status: Door.Open, N: 0 }, 1, 1) is { Status: Door.Shut, N: 1 }
                  {{e}}(Seat { Status: Door.Open, N: 0 }, 1, 0) rejects Bad.Low
                  {{e}}(Seat { Status: Door.Open, N: 0 }, 1, {{argument}}) is { Status: Door.Shut, N: 101 }
                }
                verify "claim" forall (m) where m > 0 {
                  {{e}}(Seat { Status: Door.Open, N: 0 }, 1, m) == Seat { Status: Door.Shut, N: m }
                }
              }
            }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(owner), owner, null),
    };

    private static string FieldMachine(string keyword, string e, string argument)
    {
        var id = keyword == "entity" ? "Id: 1, " : "";
        return $$"""
            union Door {
              Open
              Shut
            }

            {{keyword}} Seat {
            {{(keyword == "entity" ? "  Id: Integer\n" : "")}}  Status: Door
              N: Integer

              transitions on Status {
                {{e}}(n: Integer): Open => Shut
                  check n > 0 rejects Bad.Low
                  with { N: n }

                verify "rows" {
                  {{e}}(Seat { {{id}}Status: Door.Open, N: 0 }, 1) is { Status: Door.Shut, N: 1 }
                  {{e}}(Seat { {{id}}Status: Door.Open, N: 0 }, 0) rejects Bad.Low
                  {{e}}(Seat { {{id}}Status: Door.Open, N: 0 }, {{argument}}) is { Status: Door.Shut, N: 101 }
                }
                verify "claim" forall (n) where n > 0 {
                  {{e}}(Seat { {{id}}Status: Door.Open, N: 0 }, n) == Seat { {{id}}Status: Door.Shut, N: n }
                }
              }
            }
            """;
    }

    private static string Module(string import, string owner, string entry)
    {
        var (line, local, argument) = Imports[import];
        return "module Test.Use\n\n"
            + (line.Length > 0 ? line + "\n\n" : "")
            + "error Bad {\n  Low\n}\n\n"
            + (local ? Function + "\n\n" : "")
            + Owner(owner, entry, argument)
            + "\n";
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(string import, string owner)
    {
        var folder = $"{import}-{owner}".Replace(' ', '-');
        var paired = Run(folder, Module(import, owner, "Take"));
        var control = Run(folder + "-control", Module(import, owner, "Z"));

        AssertRowsVerified(paired, Module(import, owner, "Take"), owner);
        AssertRowsVerified(control, Module(import, owner, "Z"), owner);
        Assert.Equal(
            Claims(control).Select(c => c with { Entry = Renamed(c.Entry) }).Select(c => c.Key),
            Claims(paired).Select(c => c.Key));
    }

    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(6, Imports.Count);
        Assert.Equal(5, Owners.Length);
        Assert.Equal(30, Cells().Count);
    }

    /// <summary>The module reported in #1374's review: an entry named like a
    /// function its module imports by name, with no parameter of its own.</summary>
    [Fact]
    public void TheReportedModule_Runs()
    {
        var run = Run("reported", """
            module Test.Use

            import Test.Lib { Take }

            union Seat {
              Open
              Shut

              transitions {
                init Open
                Take: Open => Shut

                verify "v" {
                  Take(Open) == Shut
                }
              }
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(
            ["Test.Lib.Take Verified", "Test.Use.Seat Verified"],
            run.Results.Where(r => r.Claim == ModuleVcClaim.None)
                .Select(r => $"{r.TargetFunction} {r.State}")
                .Order(StringComparer.Ordinal));
    }

    private VerifyRun Run(string folder, string use)
    {
        var directory = Path.Combine(_root, folder);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Lib.trulic"), Library.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(directory, "Use.trulic"), use.ReplaceLineEndings("\n"));
        return VerifyRunner.Run(directory);
    }

    /// <summary>Every row Verified, except the claim over a decorated entry, which
    /// the proof tier refuses because it does not encode the union's clauses on
    /// the shape (§3.6.1).</summary>
    private static void AssertRowsVerified(VerifyRun run, string use, string owner)
    {
        var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => $"{d.Code} {d.Message}")));
        var authored = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(AuthoredRowCount(Library) + AuthoredRowCount(use), authored.Count);
        Assert.All(authored, row => Assert.Equal(
            owner == "decorating" && row.EntryName == "forall_Seat_claim"
                ? "Refused RefusedOperator"
                : "Verified ",
            $"{row.State} {row.Reason}"));
    }

    private sealed record Claim(string Entry, VerificationState State, VerificationFailureReason? Reason)
    {
        public string Key => $"{Entry} {State} {Reason}";
    }

    private static List<Claim> Claims(VerifyRun run) =>
        run.Results.Where(r => r.Claim != ModuleVcClaim.None)
            .Select(r => new Claim(r.EntryName, r.State, r.Reason))
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .ToList();

    private static string Renamed(string entry) =>
        string.Join(".", entry.Split('.').Select(segment => segment == "Z" ? "Take" : segment));

    private static int AuthoredRowCount(string source) =>
        TrulicParser.Parse(source).Declarations.Sum(declaration => declaration switch
        {
            FunctionDecl fn => fn.VerifyBlocks.Sum(b => b.Assertions.Count),
            UnionDecl { Transitions: { } t } => Rows(t),
            ShapeDecl { Transitions: { } t } => Rows(t),
            EntityDecl { Transitions: { } t } => Rows(t),
            _ => 0,
        });

    /// <summary>A block's rows and its claims: each reports one result.</summary>
    private static int Rows(TransitionsBlock block) =>
        block.VerifyBlocks.Sum(b => b.Assertions.Count) + block.ForallBlocks.Sum(b => b.Assertions.Count);
}
