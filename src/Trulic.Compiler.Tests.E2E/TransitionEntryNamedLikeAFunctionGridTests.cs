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
/// A transition row's head remains its entry when a visible function shares
/// its name (language reference §3.5.1). The grid crosses six import forms with
/// five block owners. Each cell runs ordinary and <c>forall</c> rows with calls
/// in entry arguments, UFCS arguments and expectations. It also compares the
/// generated claims with a control whose entry is named <c>Z</c>.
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

    /// <summary>Each import form: what the module writes before its declarations
    /// (an import, or the function itself), and how a row spells 101 as a call of
    /// the function where one is visible.</summary>
    private static readonly Dictionary<string, (string Prelude, Calls Calls)> Imports = new()
    {
        ["none"] = ("", new("101", "101", "101")),
        ["local"] = (Function, new("Take(1)", "Take(1)", "1.Take()")),
        ["by name"] = ("import Test.Lib { Take }", new("Take(1)", "Take(1)", "1.Take()")),
        ["whole"] = ("import Test.Lib", new("Take(1)", "Take(1)", "1.Take()")),
        ["alias"] = ("import Test.Lib as L", new("L.Take(1)", "Take(1)", "1.Take()")),
        ["alias with list"] = ("import Test.Lib as L { Take }", new("Take(1)", "Take(1)", "1.Take()")),
    };

    private sealed record Calls(string Argument, string Expected, string Ufcs);

    private static readonly string[] Owners = ["union", "record", "field", "entity", "decorating"];

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var import in Imports.Keys)
            foreach (var owner in Owners)
                data.Add(import, owner);
        return data;
    }

    private static string Owner(string owner, string e, Calls c) => owner switch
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
                  {{e}}(Open, {{c.Argument}}) == Shut(101)
                  {{e}}(Open, {{c.Ufcs}}) == Shut(101)
                  {{e}}(Open, 101) == Shut({{c.Expected}})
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
                  {{e}}(Seat { N: 0 }, {{c.Argument}}) is { N: 101 }
                  {{e}}(Seat { N: 0 }, {{c.Ufcs}}) is { N: 101 }
                  {{e}}(Seat { N: 0 }, 101) is { N: {{c.Expected}} }
                }
                verify "claim" forall (n) where n > 0 {
                  {{e}}(Seat { N: 0 }, n) == Seat { N: n }
                }
              }
            }
            """,
        "field" or "entity" => FieldMachine(owner == "entity" ? "entity" : "shape", e, c),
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
                  {{e}}(Open, {{c.Argument}}) == Shut
                  {{e}}(Open, {{c.Ufcs}}) == Shut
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
                  {{e}}(Seat { Status: Door.Open, N: 0 }, 1, {{c.Argument}}) is { Status: Door.Shut, N: 101 }
                  {{e}}(Seat { Status: Door.Open, N: 0 }, 1, {{c.Ufcs}}) is { Status: Door.Shut, N: 101 }
                  {{e}}(Seat { Status: Door.Open, N: 0 }, 1, 101) is { Status: Door.Shut, N: {{c.Expected}} }
                }
                verify "claim" forall (m) where m > 0 {
                  {{e}}(Seat { Status: Door.Open, N: 0 }, 1, m) == Seat { Status: Door.Shut, N: m }
                }
              }
            }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(owner), owner, null),
    };

    private static string FieldMachine(string keyword, string e, Calls c)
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
                  {{e}}(Seat { {{id}}Status: Door.Open, N: 0 }, {{c.Argument}}) is { Status: Door.Shut, N: 101 }
                  {{e}}(Seat { {{id}}Status: Door.Open, N: 0 }, {{c.Ufcs}}) is { Status: Door.Shut, N: 101 }
                  {{e}}(Seat { {{id}}Status: Door.Open, N: 0 }, 101) is { Status: Door.Shut, N: {{c.Expected}} }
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
        var (prelude, calls) = Imports[import];
        return "module Test.Use\n\n"
            + (prelude.Length > 0 ? prelude + "\n\n" : "")
            + "error Bad {\n  Low\n}\n\n"
            + Owner(owner, entry, calls)
            + "\n";
    }

    internal static void Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(string root, string import, string owner)
    {
        var folder = $"{import}-{owner}".Replace(' ', '-');
        var paired = RunIn(root, folder, Module(import, owner, "Take"));
        var control = RunIn(root, folder + "-control", Module(import, owner, "Z"));

        AssertRowsVerified(paired, Module(import, owner, "Take"), owner);
        AssertRowsVerified(control, Module(import, owner, "Z"), owner);
        Assert.Equal(
            ClaimKeys(control, Renamed),
            ClaimKeys(paired, static entry => entry));
    }

    [Fact]
    public void TheGrid_HasItsDeclaredSize()
    {
        Assert.Equal(6, Imports.Count);
        Assert.Equal(5, Owners.Length);
        Assert.Equal(30, Cells().Count);
    }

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

    private VerifyRun Run(string folder, string use) => RunIn(_root, folder, use);

    private static VerifyRun RunIn(string root, string folder, string use)
    {
        var directory = Path.Combine(root, folder);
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

    private static IEnumerable<string> ClaimKeys(VerifyRun run, Func<string, string> rename) =>
        run.Results.Where(r => r.Claim != ModuleVcClaim.None)
            .Select(r => $"{rename(r.EntryName)} {r.State} {r.Reason}")
            .Order(StringComparer.Ordinal);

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

    private static int Rows(TransitionsBlock block) =>
        block.VerifyBlocks.Sum(b => b.Assertions.Count) + block.ForallBlocks.Sum(b => b.Assertions.Count);

    public abstract class PartBase : IDisposable
    {
        protected string Root { get; } =
            Path.Combine(Path.GetTempPath(), "trulic-entry-named-" + Guid.NewGuid().ToString("N"));

        protected PartBase() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            GC.SuppressFinalize(this);
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [GridPart]
    public sealed class Cell_RunsItsRowsAsTheModuleWithAnotherEntryName_Part0 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(TransitionEntryNamedLikeAFunctionGridTests.Cells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(string import, string owner) =>
            TransitionEntryNamedLikeAFunctionGridTests.Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(Root, import, owner);
    }

    [GridPart]
    public sealed class Cell_RunsItsRowsAsTheModuleWithAnotherEntryName_Part1 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(TransitionEntryNamedLikeAFunctionGridTests.Cells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(string import, string owner) =>
            TransitionEntryNamedLikeAFunctionGridTests.Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(Root, import, owner);
    }

    [GridPart]
    public sealed class Cell_RunsItsRowsAsTheModuleWithAnotherEntryName_Part2 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(TransitionEntryNamedLikeAFunctionGridTests.Cells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(string import, string owner) =>
            TransitionEntryNamedLikeAFunctionGridTests.Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(Root, import, owner);
    }

    [GridPart]
    public sealed class Cell_RunsItsRowsAsTheModuleWithAnotherEntryName_Part3 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(TransitionEntryNamedLikeAFunctionGridTests.Cells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(string import, string owner) =>
            TransitionEntryNamedLikeAFunctionGridTests.Cell_RunsItsRowsAsTheModuleWithAnotherEntryName(Root, import, owner);
    }
}
