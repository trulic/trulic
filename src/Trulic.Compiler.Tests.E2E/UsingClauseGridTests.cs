using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The <c>using</c> clause grid: function kind × clause shape × the way a
/// module uses the function. Only a <c>contextual</c> function declares
/// capabilities, and a clause names each capability once (language reference
/// § Available Capabilities). Each refused cell analysed clean before the fix
/// and failed in the host: a <c>pure</c> function gets no capability
/// parameter, and a repeated capability declares the same C# parameter twice.
/// Every other cell analyses clean, compiles, and passes each of its rows.
/// <para>
/// The kind axis is <see cref="FunctionKind"/> itself, so a new kind fails
/// <see cref="KindAxis_IsEveryFunctionKind"/> until it has cells. The shape
/// and use axes are hand-kept. A use that passes or reads a capability
/// (<c>cap-row</c>, <c>nested</c>, <c>body</c>) is crossed only with the
/// shapes that declare <c>Moment</c>, the capability those uses pass or read:
/// over any other shape the row or the body names a capability the function
/// does not declare, which is a different refusal. In a <c>body</c> cell,
/// <c>F</c>'s body branches on <c>Moment</c>, and its rows supply it by label;
/// a legal cell also runs the rows with the two values swapped, and both
/// fail, so the value the row supplies is the one the body reads.
/// </para>
/// </summary>
public class UsingClauseGridTests
{
    private const string Instant = "\"2026-03-01T00:00:00Z\"";
    private const string Id = "\"00000000-0000-0000-0000-000000000001\"";

    /// <summary>Each clause shape: its spelling, and the capabilities it lists.</summary>
    private static readonly (string Name, string? Clause, string[] Capabilities)[] Shapes =
    [
        ("none", null, []),
        ("empty", "using []", []),
        ("one", "using [Moment]", ["Moment"]),
        ("two", "using [Moment, CauseId]", ["Moment", "CauseId"]),
        ("dup-adjacent", "using [Moment, Moment]", ["Moment", "Moment"]),
        ("dup-separated", "using [Moment, CauseId, Moment]", ["Moment", "CauseId", "Moment"]),
        ("unknown", "using [Seed]", ["Seed"]),
    ];

    private static readonly string[] Uses = ["row", "cap-row", "nested", "call", "body"];

    private const string March = "\"2026-03-01T00:00:00Z\"";
    private const string January = "\"2026-01-01T00:00:00Z\"";

    /// <summary>The kinds that take a body. <c>extern</c> takes no clause at
    /// all, which <see cref="Extern_TakesNoUsingClause"/> pins.</summary>
    private static readonly FunctionKind[] BodyKinds = [FunctionKind.Pure, FunctionKind.Contextual];

    /// <summary>
    /// The refused cells, by kind and shape, with every diagnostic in order.
    /// <c>{U}</c> is the line of the <c>using</c> clause. A <c>call</c> to a contextual function over
    /// <c>unknown</c> also draws <c>TRULIC2119</c>, since the caller cannot
    /// hold <c>Seed</c>; a pure callee requires no capability at a call.
    /// </summary>
    private static readonly Dictionary<(FunctionKind, string), string[]> Refused = new()
    {
        [(FunctionKind.Pure, "one")] =
        [
            "TRULIC2008 ({U},3): Function 'F' is pure and declares `using [Moment]`, but only a contextual function takes capabilities.",
        ],
        [(FunctionKind.Pure, "two")] =
        [
            "TRULIC2008 ({U},3): Function 'F' is pure and declares `using [Moment, CauseId]`, but only a contextual function takes capabilities.",
        ],
        [(FunctionKind.Pure, "dup-adjacent")] =
        [
            "TRULIC2008 ({U},3): Function 'F' is pure and declares `using [Moment, Moment]`, but only a contextual function takes capabilities.",
            "TRULIC2008 ({U},3): Function 'F' names capability 'Moment' more than once in its `using` clause.",
        ],
        [(FunctionKind.Pure, "dup-separated")] =
        [
            "TRULIC2008 ({U},3): Function 'F' is pure and declares `using [Moment, CauseId, Moment]`, but only a contextual function takes capabilities.",
            "TRULIC2008 ({U},3): Function 'F' names capability 'Moment' more than once in its `using` clause.",
        ],
        [(FunctionKind.Pure, "unknown")] =
        [
            "TRULIC2008 ({U},3): Function 'F' is pure and declares `using [Seed]`, but only a contextual function takes capabilities.",
            "TRULIC2008 ({U},3): Unknown capability 'Seed' in function 'F'",
        ],
        [(FunctionKind.Contextual, "dup-adjacent")] =
        [
            "TRULIC2008 ({U},3): Function 'F' names capability 'Moment' more than once in its `using` clause.",
        ],
        [(FunctionKind.Contextual, "dup-separated")] =
        [
            "TRULIC2008 ({U},3): Function 'F' names capability 'Moment' more than once in its `using` clause.",
        ],
        [(FunctionKind.Contextual, "unknown")] =
        [
            "TRULIC2008 ({U},3): Unknown capability 'Seed' in function 'F'",
        ],
    };

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in BodyKinds)
        foreach (var shape in Shapes)
        foreach (var use in Uses)
            if (use is "row" or "call" || shape.Capabilities.Contains("Moment"))
                data.Add(kind.ToString(), shape.Name, use);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_RefusesExactlyTheBrokenClauses(string kindName, string shapeName, string use)
    {
        var kind = Enum.Parse<FunctionKind>(kindName);
        var shape = Shapes.Single(s => s.Name == shapeName);
        var source = Source(kind, shape.Clause, shape.Capabilities, use);

        if (!Refused.TryGetValue((kind, shapeName), out var expected))
        {
            var rows = ListSlotElementGridTests.RunRows([source], withActual: true, fullNames: true);
            Assert.Equal(ExpectedRows(use), rows);
            if (use == "body")
            {
                var swapped = Source(kind, shape.Clause, shape.Capabilities, use, swapMoments: true);
                Assert.Equal(
                    ["Hold_rows: Pass", "HoldU_rows: Pass", "F_rows_Case1: Fail 0", "F_rows_Case2: Fail 2"],
                    ListSlotElementGridTests.RunRows([swapped], withActual: true, fullNames: true));
            }
            return;
        }

        var module = TrulicParser.Parse(source);
        var usingLine = source.Split('\n').TakeWhile(line => !line.StartsWith("  using [", StringComparison.Ordinal)).Count() + 1;
        var wanted = expected
            .Concat(use == "call" && shapeName == "unknown" && kind == FunctionKind.Contextual
                ? ["TRULIC2119 ({C},10): Function 'Caller' calls contextual function 'F', which requires capability 'Seed'. 'Caller' declares `using [Moment, CauseId]`."]
                : [])
            .Select(line => line
                .Replace("{U}", usingLine.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{C}", CallLine(source).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
            .ToList();
        var actual = Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}")
            .ToList();
        Assert.Equal(wanted, actual);
    }

    /// <summary>The kind axis is every <see cref="FunctionKind"/>: the body
    /// kinds the grid crosses, and <c>extern</c>.</summary>
    [Fact]
    public void KindAxis_IsEveryFunctionKind() =>
        Assert.Equal(
            Enum.GetValues<FunctionKind>().OrderBy(k => k).ToList(),
            BodyKinds.Append(FunctionKind.Extern).OrderBy(k => k).ToList());

    /// <summary>
    /// An extern declares no capability: the parser takes no <c>using</c>
    /// clause after an extern signature, whatever it lists, so no extern cell
    /// reaches analysis.
    /// </summary>
    [Fact]
    public void Extern_TakesNoUsingClause()
    {
        foreach (var shape in Shapes.Where(s => s.Clause is not null))
        {
            var source = $"extern module Test.Ext impl \"Ext.impl.cs\"\n\nextern E(n: Integer): Integer\n  {shape.Clause}\n";
            var error = Assert.Throws<ParseException>(() => TrulicParser.Parse(source));
            Assert.Equal(("expected a declaration, found `using`", 4, 3), (error.Message, error.Line, error.Column));
        }
    }

    /// <summary>The refusal names the remedy: declare the function contextual,
    /// or delete the clause; for a repeat, name the capability once.</summary>
    [Fact]
    public void Refusals_NameTheirRemedy()
    {
        var pure = Source(FunctionKind.Pure, "using [Moment, Moment]", ["Moment", "Moment"], "row");
        var help = Analysis.SemanticAnalyzer.Analyze([TrulicParser.Parse(pure)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.InvalidCapability)
            .Select(d => d.Help)
            .ToList();
        Assert.Equal(
            ["Declare 'F' contextual, or delete the `using` clause.", "Name 'Moment' once."],
            help);
    }

    /// <summary>
    /// An unknown capability is reported once per name, in the order the
    /// clause first names it, however often the clause repeats it; its help
    /// lists the capabilities a clause can name (§ Available Capabilities). A
    /// function's clause and a <c>transitions</c> block's clause share the
    /// check, and each error stands at its clause.
    /// </summary>
    [Fact]
    public void UnknownCapability_IsReportedOncePerName()
    {
        const string help = "Name a declared capability: CauseId, Collation, Moment.";
        var function = Source(FunctionKind.Contextual, "using [Seed, Moment, Seed, Bogus]", ["Seed", "Moment", "Seed", "Bogus"], "row");
        var functionLine = function.Split('\n').TakeWhile(line => !line.StartsWith("  using [", StringComparison.Ordinal)).Count() + 1;
        Assert.Equal(
            [
                (functionLine, "Unknown capability 'Seed' in function 'F'", help),
                (functionLine, "Unknown capability 'Bogus' in function 'F'", help),
            ],
            Unknowns(function));

        var transitions = TransitionsSource("shape", "using [Seed, Seed]");
        var transitionsLine = transitions.Split('\n').TakeWhile(line => !line.Contains("using [Seed, Seed]", StringComparison.Ordinal)).Count();
        Assert.Equal(
            [(transitionsLine, "Unknown capability 'Seed' in transitions on 'Door'", help)],
            Unknowns(transitions));

        static List<(int, string, string?)> Unknowns(string source) =>
            [.. Analysis.SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
                .Where(d => d.Code == DiagnosticCodes.InvalidCapability)
                .Select(d => (d.Location.Line, d.Message, d.Help))];
    }

    /// <summary>
    /// A <c>transitions</c> block's <c>using</c> clause is checked as a
    /// function's: a repeated or unknown capability is refused at analysis on
    /// each host, and a clause that lists known capabilities once compiles and
    /// its rows pass. Before the fix, neither refusal fired, and both failed in
    /// the host; a decorating block's repeat built, because decoration joins
    /// the union's list with the block's and drops repeats. Each refusal
    /// stands at the block that writes the clause, and only there: a union's
    /// unknown capability is not reported again on the block that decorates
    /// it. <c>decorated</c> writes the clause on the union and decorates it
    /// with an empty block; <c>decorating</c> writes it on the decorating block.
    /// </summary>
    [Theory]
    [InlineData("shape", "using [Moment]", null)]
    [InlineData("shape", "using [Moment, Moment]", "Transitions on 'Door' name capability 'Moment' more than once in their `using` clause.")]
    [InlineData("shape", "using [Moment, CauseId, Moment]", "Transitions on 'Door' name capability 'Moment' more than once in their `using` clause.")]
    [InlineData("shape", "using [Seed]", "Unknown capability 'Seed' in transitions on 'Door'")]
    [InlineData("whole", "using [Moment]", null)]
    [InlineData("whole", "using [Moment, Moment]", "Transitions on 'Door' name capability 'Moment' more than once in their `using` clause.")]
    [InlineData("entity", "using [Moment]", null)]
    [InlineData("entity", "using [Moment, Moment]", "Transitions on 'Door' name capability 'Moment' more than once in their `using` clause.")]
    [InlineData("entity", "using [Seed]", "Unknown capability 'Seed' in transitions on 'Door'")]
    [InlineData("union", "using [Moment]", null)]
    [InlineData("union", "using [Moment, Moment]", "Transitions on 'Light' name capability 'Moment' more than once in their `using` clause.")]
    [InlineData("union", "using [Seed]", "Unknown capability 'Seed' in transitions on 'Light'")]
    [InlineData("decorated", "using [Moment]", null)]
    [InlineData("decorated", "using [Moment, Moment]", "Transitions on 'S' name capability 'Moment' more than once in their `using` clause.")]
    [InlineData("decorated", "using [Seed]", "Unknown capability 'Seed' in transitions on 'S'")]
    [InlineData("decorating", "using [Moment]", null)]
    [InlineData("decorating", "using [Moment, Moment]", "Transitions on 'Door' name capability 'Moment' more than once in their `using` clause.")]
    [InlineData("decorating", "using [Seed]", "Unknown capability 'Seed' in transitions on 'Door'")]
    public void TransitionsClause_RefusesExactlyTheBrokenClauses(string host, string clause, string? message)
    {
        var source = TransitionsSource(host, clause);
        if (message is null)
        {
            Assert.Equal(
                host == "decorating" ? ["go: Pass", "go: Pass"] : ["go: Pass"],
                ListSlotElementGridTests.RunRows([source], withActual: true));
            return;
        }

        var module = TrulicParser.Parse(source);
        // The error stands at the `transitions` keyword of the block that
        // writes the clause, the line above it.
        var line = source.Split('\n').TakeWhile(l => !l.Contains(clause, StringComparison.Ordinal)).Count();
        var actual = Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} ({d.Location.Line}): {d.Message}")
            .ToList();
        Assert.Equal([$"{DiagnosticCodes.InvalidCapability} ({line}): {message}"], actual);
    }

    /// <summary>
    /// The union and the block that decorates it each write a clause. Each
    /// clause is checked on its own: naming the union's capability again on
    /// the decorating block is not a repeat, and an unknown capability in both
    /// clauses is one error at each.
    /// </summary>
    [Fact]
    public void BothClauses_AreEachCheckedInTheirOwnClause()
    {
        Assert.Equal(
            ["go: Pass", "go: Pass"],
            ListSlotElementGridTests.RunRows([TransitionsSource("both", "using [Moment]")], withActual: true));

        var source = TransitionsSource("both", "using [Seed]");
        var lines = source.Split('\n');
        var clauses = Enumerable.Range(0, lines.Length).Where(i => lines[i].Contains("using [Seed]", StringComparison.Ordinal)).ToList();
        var actual = Analysis.SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} ({d.Location.Line}): {d.Message}")
            .ToList();
        // Each error stands at the `transitions` keyword above its clause;
        // the index of the clause line is that keyword's 1-based line.
        Assert.Equal(
            [
                $"TRULIC2008 ({clauses[0]}): Unknown capability 'Seed' in transitions on 'S'",
                $"TRULIC2008 ({clauses[1]}): Unknown capability 'Seed' in transitions on 'Door'",
            ],
            actual);
    }

    private static string Source(FunctionKind kind, string? clause, string[] capabilities, string use, bool swapMoments = false)
    {
        // A body cell supplies Moment on every row, so no row reads the
        // default the run would supply.
        var (late, early) = swapMoments ? (January, March) : (March, January);
        var rows = use == "body" ? $"(1, Moment: {late}) == 1\n    (2, Moment: {early}) == 0" : "(1) == 1" + use switch
        {
            "cap-row" => $"\n    (2, Moment: {Instant}) == 2\n    (3, {Instant}) == 3",
            "nested" => $"\n    (2) == it(2{string.Concat(capabilities.Select(c => c == "Moment" ? $", Hold({Instant})" : $", HoldU({Id})"))})",
            _ => "",
        };
        var verify = $"\n  verify \"rows\" {{\n    {rows}\n  }}";
        var body = use == "body"
            ? "  if (Moment > \"2026-02-01T00:00:00Z\") {\n    return n;\n  }\n  return 0;"
            : "  return n;";
        var caller = use == "call"
            ? """


              /// Calls F.
              contextual Caller(n: Integer): Integer
                using [Moment, CauseId]
                verify "calls" {
                  (1) == 1
                  (2) == 2
                }
              {
                return F(n);
              }
              """
            : "";
        return $$"""
            module Test.Using

            /// Holds an instant.
            pure Hold(t: Instant): Instant
              verify "rows" {
                ({{Instant}}) == {{Instant}}
              }
            {
              return t;
            }

            /// Holds an id.
            pure HoldU(u: Uuid): Uuid
              verify "rows" {
                ({{Id}}) == {{Id}}
              }
            {
              return u;
            }

            /// Under test.
            {{kind.ToString().ToLowerInvariant()}} F(n: Integer): Integer{{(clause is null ? "" : "\n  " + clause)}}{{verify}}
            {
            {{body}}
            }{{caller}}

            """.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Every row a legal cell runs, and its outcome.</summary>
    private static List<string> ExpectedRows(string use) => use switch
    {
        "cap-row" => ["Hold_rows: Pass", "HoldU_rows: Pass", "F_rows_Case1: Pass", "F_rows_Case2: Pass", "F_rows_Case3: Pass"],
        "nested" => ["Hold_rows: Pass", "HoldU_rows: Pass", "F_rows_Case1: Pass", "F_rows_Case2: Pass"],
        "call" => ["Hold_rows: Pass", "HoldU_rows: Pass", "F_rows: Pass", "Caller_calls_Case1: Pass", "Caller_calls_Case2: Pass"],
        "body" => ["Hold_rows: Pass", "HoldU_rows: Pass", "F_rows_Case1: Pass", "F_rows_Case2: Pass"],
        _ => ["Hold_rows: Pass", "HoldU_rows: Pass", "F_rows: Pass"],
    };

    private static int CallLine(string source) =>
        source.Split('\n').TakeWhile(line => !line.Contains("return F(n);", StringComparison.Ordinal)).Count() + 1;

    private static string TransitionsSource(string host, string clause)
    {
        var entityId = host == "entity" ? $"Id: {Id}, " : "";
        var decoratingRows = host is "decorating" or "both"
            ? "    verify \"go\" {\n      Go(Door { St: S.Open }) is { St: S.Shut }\n    }"
            : "";
        var block = host switch
        {
            "union" => $$"""
                union Light {
                  Off
                  On

                  transitions {
                    {{clause}}
                    Go: Off => On

                    verify "go" {
                      Go(Off) is On
                    }
                  }
                }
                """,
            "whole" => $$"""
                /// A door.
                shape Door {
                  N: Integer

                  transitions {
                    {{clause}}
                    Go: _ => with { N: N + 1 }

                    verify "go" {
                      Go(Door { N: 1 }) is { N: 2 }
                    }
                  }
                }
                """,
            "decorated" or "decorating" or "both" => $$"""
                union S {
                  Open
                  Shut

                  transitions {
                    {{(host is "decorated" or "both" ? clause : "")}}
                    Go: Open => Shut

                    verify "go" {
                      Go(Open) is Shut
                    }
                  }
                }

                /// A door.
                shape Door {
                  St: S

                  transitions on St {
                    {{(host is "decorating" or "both" ? clause : "")}}
                {{decoratingRows}}
                  }
                }
                """,
            _ => $$"""
                union S {
                  Open
                  Shut
                }

                /// A door.
                {{host}} Door {
                  {{(host == "entity" ? "Id: Uuid\n  " : "")}}St: S

                  transitions on St {
                    {{clause}}
                    Go: Open => Shut

                    verify "go" {
                      Go(Door { {{entityId}}St: S.Open }) is { St: S.Shut }
                    }
                  }
                }
                """,
        };
        return ("module Test.Using\n\n" + block + "\n").Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}
