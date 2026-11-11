using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A call on a Color Color value (<c>Bytes: Bytes</c>) that both a static
/// member of the value's type and a user function taking the value first
/// answer is refused with <c>TRULIC2130</c> (#1088). The fire half is a grid:
/// static member kind (built-in constructor, built-in value, union variant)
/// × function source (local, imported) × argument count (the function's, or
/// another). The built-in members are read from the tables the emitter
/// lowers; the variants from a local and an imported union.
/// <c>ColorColorCallE2ETests</c> holds the silence half, emitted and run.
/// <para>
/// Omitted cells: a local union with an imported function (the imported
/// module cannot name the consumer's union), and a head the lexer reserves
/// (<c>List.Repeat</c>: no value can be named <c>List</c>). The head is a
/// function parameter in the grid; <see cref="AnotherBinder_IsRefusedToo"/>
/// holds a lambda parameter and an arm payload for one member (a <c>let</c>
/// cannot bind a capitalized name), and <see cref="AFieldInATransition_IsRefusedToo"/>
/// a field read in a transition arrow.
/// <see cref="ThePopulation_OmitsOnlyTheReservedHead"/> holds that list.
/// </para>
/// <para>
/// A value name starts lowercase (#1241, D16), so every Color Color value
/// here is also refused at its declaration, once, by <c>TRULIC2165</c>, which
/// names the rename. These cells hold what the CALL gets beside it, so
/// <see cref="Errors"/> sets that code aside; <see cref="ACallBothReadingsAnswer_IsRefusedOnce"/>
/// pins that it is there, once. A field keeps its PascalCase spelling, so
/// <see cref="AFieldInATransition_IsRefusedToo"/> is the reading a valid
/// program can still write.
/// </para>
/// </summary>
public sealed class ColorColorCallTests
{
    public sealed record Cell(
        string Head, string Member, string Kind, int Written, bool Imported,
        bool CountAgrees, string Union)
    {
        public override string ToString() =>
            $"{Head}.{Member}({Written}) {Kind} {(Imported ? "imported" : "local")} fn "
            + (CountAgrees ? "same count" : "another count");
    }

    /// <summary>The built-in static members, read from the lowering tables
    /// and the surface table.</summary>
    private static IEnumerable<(string Head, string Member, string Kind, int Written)> BuiltInMembers()
    {
        // The count the constructor lowers at where the surface table names one.
        // The rule does not read the count, so one argument serves elsewhere.
        foreach (var (head, member) in ExpressionEmitter.IntrinsicConstructorNames)
            yield return (head, member, "constructor", BuiltInConstructors.Named(head, member)?.Arity ?? 1);
        foreach (var (head, member) in ExpressionEmitter.IntrinsicValueNames)
            yield return (head, member, "value", 0);
        foreach (var owner in BuiltInConstructors.All)
        foreach (var value in owner.Constructors.Where(c => c.IsValue))
            yield return (owner.Name, value.Name, "value", 0);
    }

    private static readonly HashSet<string> Keywords = [.. Token.Keywords.Keys];

    private static IEnumerable<Cell> Cells()
    {
        foreach (var imported in new[] { false, true })
        foreach (var agrees in new[] { true, false })
        {
            foreach (var (head, member, kind, written) in BuiltInMembers().Distinct()
                         .Where(m => !Keywords.Contains(m.Head)))
                yield return new Cell(head, member, kind, written, imported, agrees, "");
            // A variant with a payload and a nullary one, of an imported union.
            yield return new Cell("Status", "Ready", "variant", 1, imported, agrees, "imported");
            yield return new Cell("Status", "Draft", "variant", 0, imported, agrees, "imported");
            if (imported) continue;
            yield return new Cell("Tier", "Gold", "variant", 1, imported, agrees, "local");
            yield return new Cell("Tier", "Basic", "variant", 0, imported, agrees, "local");
        }
    }

    public static TheoryData<Cell> FireCells() => [.. Cells()];

    [Fact]
    public void ThePopulation_OmitsOnlyTheReservedHead()
    {
        var builtIns = BuiltInMembers().Distinct().ToList();
        Assert.Equal(["List.Repeat"],
            builtIns.Where(m => Keywords.Contains(m.Head)).Select(m => $"{m.Head}.{m.Member}"));
        var cells = Cells().ToList();
        Assert.Equal(4 * (builtIns.Count - 1) + 4 * 2 + 2 * 2, cells.Count);
        Assert.Equal(["constructor", "value", "variant"], cells.Select(c => c.Kind).Distinct().Order());
    }

    [Theory]
    [MemberData(nameof(FireCells))]
    public void ACallBothReadingsAnswer_IsRefusedOnce(Cell cell)
    {
        var (app, lib) = Program(cell);
        var diagnostics = Errors(app, lib);
        var valueName = Assert.Single(AllErrors(app, lib), d => d.Code == DiagnosticCodes.PascalCaseValueName);
        Assert.Equal(CallLine - 1, valueName.Location.Line);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2130", diagnostic.Code);
        Assert.Equal(CallLine, diagnostic.Location.Line);
        var reading = cell.Kind switch
        {
            "constructor" => $"the built-in constructor '{cell.Head}.{cell.Member}'",
            "value" => $"the built-in value '{cell.Head}.{cell.Member}'",
            _ => $"the variant '{cell.Member}' of '{cell.Head}'",
        };
        // The fix names the function's own count: the value alone, or more.
        var takesMore = cell.Written + (cell.CountAgrees ? 0 : 1) > 0;
        var arguments = takesMore ? $"{cell.Head}, …" : cell.Head;
        Assert.Equal(
            $"'{cell.Head}.{cell.Member}' has two readings: {reading}, and the function "
                + $"'{cell.Member}' called with the value '{cell.Head}' first. Write "
                + $"'{cell.Member}({arguments})' to call the function, or rename the value to "
                + "read the type's member.",
            diagnostic.Message);
    }

    private const int CallLine = 6;

    private static (string App, string Lib) Program(Cell cell)
    {
        var extra = cell.Written + (cell.CountAgrees ? 0 : 1);
        var parameters = string.Concat(Enumerable.Range(0, extra).Select(i => $", a{i}: String"));
        var function = $$"""
            pure {{cell.Member}}(v: {{cell.Head}}{{parameters}}): Integer {
              return 1;
            }

            """;
        var arguments = string.Join(", ", Enumerable.Range(0, cell.Written).Select(_ => "\"00\""));
        const string tier = """
            union Tier {
              Basic
              Gold(N: String)
            }

            """;
        var app = $$"""
            module Test.App

            import Test.Lib

            pure Use({{cell.Head}}: {{cell.Head}}): Integer {
              return {{cell.Head}}.{{cell.Member}}({{arguments}});
            }

            {{(cell.Union == "local" ? tier : "")}}{{(cell.Imported ? "" : function)}}
            """;
        var lib = $$"""
            module Test.Lib

            union Status {
              Draft
              Ready(N: String)
            }

            {{(cell.Imported ? function : "")}}
            """;
        return (app, lib);
    }

    [Theory]
    [InlineData("return xs.map(Bytes => Bytes.FromHex(\"00\")).Length;", "xs: List<Bytes>")]
    // No arm-binder row: an arm binder is lowercase (#1241, D16), so
    // `Some(Bytes)` names a case and binds nothing.
    public void AnotherBinder_IsRefusedToo(string body, string parameter)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Test.App

            pure FromHex(v: Bytes, s: String): Integer {
              return 1;
            }

            pure Use({{parameter}}): Integer {
              {{body}}
            }
            """, "module Test.Lib\n"));
        Assert.Equal("TRULIC2130", diagnostic.Code);
    }

    /// <summary>
    /// Arguments the static member accepts, per member. A member missing here
    /// fails <see cref="EveryStaticMemberHasArguments"/>, so a new member of
    /// the population cannot drop out of the silence grid.
    /// </summary>
    private static readonly Dictionary<string, string> StaticArguments = new(StringComparer.Ordinal)
    {
        ["Bytes.FromHex"] = "\"00ff\"",
        ["Bytes.FromString"] = "\"ab\"",
        ["Zone.Of"] = "\"UTC\"",
        ["Zone.FixedOffset"] = "1, 30",
        ["CalendarDuration.Of"] = "1, 2, 3",
        ["CalendarDuration.Years"] = "1",
        ["CalendarDuration.Months"] = "1",
        ["CalendarDuration.Days"] = "1",
        ["Status.Ready"] = "\"a\"",
        ["Tier.Gold"] = "\"a\"",
    };

    /// <summary>One silence cell: the member, how it is written (a call or a
    /// value), and which competitor stands beside it.</summary>
    public sealed record SilentCell(string Head, string Member, bool Called, string Competitor)
    {
        public override string ToString() => $"{Head}.{Member} {Competitor}";
    }

    /// <summary>The fire grid's population, each member crossed with the
    /// competitors that leave one reading: a function of the member's name
    /// whose first parameter takes another type, and (for a call) a value that
    /// is not Color Color with a function that takes it first (UFCS). That
    /// value is spelled two ways: under another name, and under the type's name
    /// with another declared type (<c>Bytes: Blob</c>, the #706 shape), which
    /// is the one that tells a Color Color value from any typed head. A value
    /// member and a nullary variant are written without parentheses.</summary>
    internal static IEnumerable<SilentCell> SilentCells()
    {
        foreach (var c in Cells().Where(c => !c.Imported && c.CountAgrees))
        {
            var called = c.Kind != "value" && c.Written > 0;
            yield return new SilentCell(c.Head, c.Member, called, "another first type");
            // UFCS needs a call, so a value member has no such cell.
            if (!called) continue;
            yield return new SilentCell(c.Head, c.Member, called, "not Color Color");
            yield return new SilentCell(c.Head, c.Member, called, "named like the type");
        }
    }

    public static TheoryData<SilentCell> SilenceCells() => [.. SilentCells()];

    [Fact]
    public void EveryStaticMemberHasArguments()
    {
        var called = SilentCells().Where(c => c.Called).Select(c => $"{c.Head}.{c.Member}")
            .Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(StaticArguments.Keys.Order(StringComparer.Ordinal), called);
    }

    [Theory]
    [MemberData(nameof(SilenceCells))]
    public void OneReadingAcrossThePopulation_IsSilent(SilentCell cell)
    {
        var codes = Errors(SilentProgram(cell), SilentLib).Select(d => d.Code);
        // A value named like a built-in with constructors, of another type, is
        // that rule's collision (TRULIC2110), and the only report.
        if (cell.Competitor == "named like the type" && BuiltInConstructors.Of(cell.Head) is not null)
            Assert.Equal(["TRULIC2110"], codes);
        else
            Assert.Empty(codes);
    }

    internal const string SilentLib = """
        module Test.Lib

        union Status {
          Draft
          Ready(N: String)
        }
        """;

    /// <summary>The program of a silence cell. The call returns the head's
    /// type on either reading, so <c>Use</c> returns it.</summary>
    internal static string SilentProgram(SilentCell cell)
    {
        var arguments = cell.Called ? StaticArguments[$"{cell.Head}.{cell.Member}"] : "";
        var spelling = cell.Called ? $"({arguments})" : "";
        var head = cell.Competitor == "not Color Color" ? "Other" : cell.Head;
        var ufcs = cell.Competitor != "another first type";
        var valueType = cell.Competitor == "named like the type" ? "Blob" : cell.Head;
        var extra = string.Concat(arguments.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select((a, i) => $", a{i}: {(a.Trim().StartsWith('"') ? "String" : "Integer")}"));
        var function = ufcs
            ? $"pure {cell.Member}(v: {valueType}{extra}): {valueType} {{\n  return v;\n}}\n"
            : $"pure {cell.Member}(s: String): Integer {{\n  return 1;\n}}\n";
        var blob = valueType == "Blob" ? "shape Blob {\n  A: Integer\n}\n\n" : "";
        var tier = cell.Head == "Tier" ? "union Tier {\n  Basic\n  Gold(N: String)\n}\n\n" : "";
        return $$"""
            module Test.App

            import Test.Lib

            pure Use({{head}}: {{valueType}}): {{valueType}} {
              return {{head}}.{{cell.Member}}{{spelling}};
            }

            {{tier}}{{blob}}{{function}}
            """;
    }

    /// <summary>A field read in a transition arrow, the head the transition
    /// rewrite keeps static for a variant (#1087).</summary>
    [Fact]
    public void AFieldInATransition_IsRefusedToo()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.App

            union Stage {
              Idle
              Live(Ok: Boolean)
            }

            union Mark {
              Plain
              Tagged(N: Integer)
            }

            pure Tagged(m: Mark, n: Integer): Mark {
              return m;
            }

            entity Gauge {
              Id: Integer
              Stage: Stage
              Mark: Mark
              Level: Integer

              transitions on Stage {
                Go(amount: Integer) {
                  Idle => Live(Mark == Mark.Tagged(Level))
                  Live => Live(true)
                }
              }
            }
            """, "module Test.Lib\n"));
        Assert.Equal("TRULIC2130", diagnostic.Code);
    }

    /// <summary>The suggested fix carries the function's count, not the
    /// written one: a function that takes the value alone gets the exact call,
    /// and one that takes more keeps the ellipsis.</summary>
    [Theory]
    [InlineData("Bytes.FromHex(\"00\")", "pure FromHex(b: Bytes): Integer {\n  return 1;\n}",
        "'Bytes.FromHex' has two readings: the built-in constructor 'Bytes.FromHex', and the function 'FromHex' called with the value 'Bytes' first. Write 'FromHex(Bytes)' to call the function, or rename the value to read the type's member.")]
    [InlineData("Bytes.Empty()", "pure Empty(b: Bytes, s: String): Integer {\n  return 1;\n}",
        "'Bytes.Empty' has two readings: the built-in value 'Bytes.Empty', and the function 'Empty' called with the value 'Bytes' first. Write 'Empty(Bytes, …)' to call the function, or rename the value to read the type's member.")]
    public void TheFix_NamesTheFunctionsCount(string call, string function, string message)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Test.App

            pure Use(Bytes: Bytes): Integer {
              return {{call}};
            }

            {{function}}
            """, "module Test.Lib\n"));
        Assert.Equal("TRULIC2130", diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
    }

    /// <summary>An <c>extern</c> takes no receiver (the UFCS rewrite does not
    /// lower one), so it gives no second reading: the constructor answers. An
    /// extern lives only in an <c>extern module</c>, which holds no function
    /// that could write the call (TRULIC2040), so the extern is always
    /// imported.</summary>
    [Fact]
    public void AnExternFunction_LeavesTheConstructor()
    {
        Assert.Empty(Errors(
            "module Test.App\n\nimport Test.Lib\n\n"
                + "pure Use(Bytes: Bytes): Integer {\n  return Bytes.FromHex(\"00ff\").Length;\n}\n",
            "extern module Test.Lib impl \"Lib.impl.cs\"\n\n"
                + "public extern FromHex(b: Bytes, s: String): Integer\n"));
    }

    /// <summary>The UFCS rewrite reads the same answer in a
    /// <c>verify … forall</c> row, so the refusal reaches it too.</summary>
    [Fact]
    public void AClaim_IsRefusedToo()
    {
        var errors = Errors("""
            module Test.App

            union Tier {
              Basic
              Gold(N: Integer)
            }

            pure Gold(t: Tier, n: Integer): Tier {
              return t;
            }

            pure Same(t: Tier): Tier
              verify "stays" forall (Tier: Tier) {
                (Tier) == Tier.Gold(1)
              }
            {
              return t;
            }
            """, "module Test.Lib\n");
        var diagnostic = Assert.Single(errors);
        Assert.Equal("TRULIC2130", diagnostic.Code);
        Assert.Equal(14, diagnostic.Location.Line);
    }

    /// <summary>
    /// Before this rule, the count decided a function of another count
    /// (TRULIC2128). One cause gets one report, whatever the count.
    /// </summary>
    [Fact]
    public void AFunctionOfAnotherCount_GetsTheAmbiguityAlone()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.App

            import Test.Lib

            pure Use(Bytes: Bytes): Integer {
              return Bytes.FromHex("00ff");
            }

            pure FromHex(b: Bytes, x: Integer, y: Integer): Integer {
              return x + y;
            }
            """, "module Test.Lib\n"));
        Assert.Equal("TRULIC2130", diagnostic.Code);
    }

    /// <summary>
    /// Silence at analysis. Each program is also emitted and run in
    /// <c>ColorColorCallE2ETests</c>.
    /// </summary>
    [Theory]
    // No competing function.
    [InlineData("Bytes: Bytes", "Bytes.FromHex(\"00ff\").Length", "")]
    // A value that is not Color Color, with a user function (UFCS).
    [InlineData("Blobby: Bytes", "Blobby.FromHex(\"00ff\")",
        "pure FromHex(b: Bytes, s: String): Integer {\n  return 1;\n}\n")]
    // The bare call.
    [InlineData("Bytes: Bytes", "FromHex(Bytes, \"00ff\")",
        "pure FromHex(b: Bytes, s: String): Integer {\n  return 1;\n}\n")]
    // A function whose first parameter takes another type.
    [InlineData("Bytes: Bytes", "Bytes.FromHex(\"00ff\").Length",
        "pure FromHex(s: String): Integer {\n  return 1;\n}\n")]
    public void OneReadingOnly_IsSilent(string parameter, string expression, string function)
    {
        Assert.Empty(Errors($$"""
            module Test.App

            import Test.Lib

            pure Use({{parameter}}): Integer {
              return {{expression}};
            }

            {{function}}
            """, "module Test.Lib\n"));
    }

    /// <summary>No severity knob picks a reading. Pinned through the
    /// dogfooded policy, which places a code in its band by range.</summary>
    [Fact]
    public void TheRefusal_IsNonOverridable()
    {
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, DiagnosticCodes.ColorColorCallAmbiguity));
        Assert.StartsWith("TRULIC2", DiagnosticCodes.ColorColorCallAmbiguity, StringComparison.Ordinal);
    }

    /// <summary>
    /// A value whose type wraps the union it is named like reads the variant
    /// (#1127), unless that type answers the member too: <c>Value</c> on an
    /// <c>Option</c>, through an alias as well, or a field of a generic shape.
    /// Then the path has two readings and TRULIC2130 refuses it, once.
    /// </summary>
    [Theory]
    [InlineData(
        "pure Inner(Status: Option<Status>): Status {\n  return Status.Value;\n}",
        "Status.Value", "Value", "Option<Status>", 14, 10)]
    [InlineData(
        "type MaybeStatus: Option<Status>\n\npure Inner(Status: MaybeStatus): Option<Status> {\n  return Status.Value;\n}",
        "Status.Value", "Value", "MaybeStatus", 16, 10)]
    [InlineData(
        "pure Outer(Status: Box<Status>): Status {\n  return Status.Draft;\n}",
        "Status.Draft", "Draft", "Box<Status>", 14, 10)]
    public void AWrapperThatAnswersTheMember_IsRefusedOnce(
        string function, string path, string member, string type, int line, int column)
    {
        var errors = Errors($$"""
            module Test.Wrapper

            union Status {
              Value
              Draft
              Other
            }

            shape Box<T> {
              Draft: T
            }

            {{function}}
            """, "module Test.Empty");
        Assert.Equal(
            [$"TRULIC2130 {line}:{column} '{path}' has two readings: the variant '{member}' of 'Status', "
             + $"and the member '{member}' of the value 'Status' of type '{type}'. Rename the value: "
             + $"then '{path}' reads the variant, and the new name reads the member."],
            errors.Select(e => $"{e.Code} {e.Location.Line}:{e.Location.Column} {e.Message}").ToList());
    }

    /// <summary>The errors the program gets, less the PascalCase value
    /// name's (see the class remarks).</summary>
    private static List<Diagnostic> Errors(string app, string lib) =>
        AllErrors(app, lib).Where(d => d.Code != DiagnosticCodes.PascalCaseValueName).ToList();

    private static List<Diagnostic> AllErrors(string app, string lib) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(app), TrulicParser.Parse(lib)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001")
            .ToList();
}
