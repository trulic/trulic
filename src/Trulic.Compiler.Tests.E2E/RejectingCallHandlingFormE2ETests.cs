using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The handling form (language reference §4.2, #860): a <c>match</c> whose
/// subject is a rejecting call names the rejection kinds of the callee's error
/// union in its arms, and a binding arm (<c>v =&gt; …</c>) takes the success
/// value.
/// <para>
/// The clean grid crosses three axes: the SUBJECT (a bare call, a call through
/// an import qualifier, a civil conversion), the ARM SHAPE, and the HOST (a
/// function body in expression form, the statement form, a projection
/// handler). Every cell analyses clean, compiles under Roslyn, and the host
/// answers for an accepted and for a rejected input. The refusal grid crosses
/// the subject with each refusal the form has, and pins the code, the name the
/// message carries, and the exact location.
/// </para>
/// <para>
/// The kinds each subject names are read from the error union's declaration
/// (<see cref="KindsOf"/>), and <see cref="EverySubject_NamesTheKindsItsErrorUnionDeclares"/>
/// crosses them against <see cref="VariantDomains"/>. The arm-shape, host and
/// refusal axes are hand-kept and nothing crosses them: a shape missing here is
/// a shape no test runs. A payload kind has no cell over the civil conversion,
/// because its built-in error union declares no payload.
/// </para>
/// </summary>
public class RejectingCallHandlingFormE2ETests
{
    /// <summary>A rejecting subject and how to call its host.</summary>
    /// <param name="Owner">The error union, as an arm spells a qualified kind.</param>
    /// <param name="Value">The success type, which the host returns.</param>
    /// <param name="Other">A value of the success type that no input produces, as Trulic spells it.</param>
    /// <param name="Threshold">A value of the success type below the accepted one.</param>
    public sealed record Subject(
        string Id,
        string Owner,
        string Value,
        bool HasPayloadKind,
        string Parameters,
        string Call,
        string HandlerCall,
        string Other,
        string Threshold);

    private static readonly Subject[] Subjects =
    [
        new("bare-call", "MathError", "Integer", HasPayloadKind: true,
            "n: Integer", "Risky(n)", "Risky(evt.G)", "0", "3"),
        new("qualified-call", "L.MathError", "Integer", HasPayloadKind: true,
            "n: Integer", "L.Risky(n)", "L.Risky(evt.G)", "0", "3"),
        new("civil-conversion", "DaylightSavingFault", "Instant", HasPayloadKind: false,
            "local: LocalDateTime, zone: Zone", "local.at(zone)", "evt.At.at(Zone.Of(\"Europe/Stockholm\"))",
            "Instant(\"2000-01-01T00:00:00Z\")", "Instant(\"2001-01-01T00:00:00Z\")"),
    ];

    /// <summary>
    /// The kinds a subject's error union declares, in declaration order, read
    /// from the owner of variant domains rather than written here.
    /// </summary>
    private static List<string> KindsOf(Subject subject) =>
        subject.Owner == "DaylightSavingFault"
            ? VariantDomains.DaylightSavingFaultDomain().EffectiveVariants.Select(v => v.Name).ToList()
            : LibraryDomain().EffectiveVariants.Select(v => v.Name).ToList();

    private static VariantDomain LibraryDomain()
    {
        var library = TrulicParser.Parse(LibrarySource);
        return VariantDomains.DomainOf(
                   library.Name,
                   library.Declarations.OfType<ErrorDecl>().Single(),
                   VariantDomains.InjectionScope.Build([library]))
               ?? throw new InvalidOperationException("the library declares its error union");
    }

    private const string LibrarySource = """
        module Hf.Lib

        /// A failure.
        error MathError {
          DivideByZero
          Bad(Why: String)
        }

        /// Doubles a number, refusing zero and negatives.
        pure Risky(n: Integer): Integer
          rejects MathError
          check n != 0 rejects MathError.DivideByZero
          verify "doubles a positive number" {
            (2) == 4
            (0) rejects MathError.DivideByZero
            (-3) rejects MathError.Bad
          }
        {
          if (n < 0) {
            reject MathError.Bad("negative");
          }
          return n * 2;
        }
        """;

    /// <summary>
    /// An arm shape. <c>K1</c>/<c>K2</c> are the subject's first and second
    /// kind, <c>OWNER</c> its error union, <c>OTHER</c> a value of the success
    /// type no input produces, <c>LIMIT</c> a value below the accepted one.
    /// <paramref name="AcceptedIsValue"/> says whether an accepted input
    /// answers with its value (or with <c>OTHER</c>).
    /// </summary>
    public sealed record Shape(string Id, string Arms, bool AcceptedIsValue, bool NeedsPayloadKind = false);

    private static readonly Shape[] Shapes =
    [
        new("kinds-and-wildcard", "K1 => fallback\nK2 => fallback\n_ => OTHER", AcceptedIsValue: false),
        new("kinds-and-binding", "K1 => fallback\nK2 => fallback\nv => v", AcceptedIsValue: true),
        // The binding closes only the success value: a kind after it is
        // reachable (a second binding there is TRULIC2049, see Refusals).
        new("kind-after-the-binding", "K1 => fallback\nv => v\nK2 => fallback", AcceptedIsValue: true),
        new("qualified-kinds-and-binding", "OWNER.K1 => fallback\nOWNER.K2 => fallback\nv => v", AcceptedIsValue: true),
        new("payload-kind-positional", "K1 => fallback\nBad(why) => fallback + why.length - why.length\nv => v",
            AcceptedIsValue: true, NeedsPayloadKind: true),
        new("payload-kind-named", "K1 => fallback\nBad { Why: why } => fallback + why.length - why.length\nv => v",
            AcceptedIsValue: true, NeedsPayloadKind: true),
        new("binding-in-guard-and-body", "K1 => fallback\nK2 => fallback\nv when v > LIMIT => v\n_ => OTHER",
            AcceptedIsValue: true),
        // Read only in the guard, the binding is still read, so TRULIC2100
        // stays silent.
        new("binding-read-only-in-the-guard", "K1 => fallback\nK2 => fallback\nv when v > LIMIT => OTHER\n_ => OTHER",
            AcceptedIsValue: false),
    ];

    private static readonly string[] Hosts = ["expression", "statement", "projection-handler"];

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var subject in Subjects)
            foreach (var shape in Shapes)
            {
                if (shape.NeedsPayloadKind && !subject.HasPayloadKind)
                    continue;
                foreach (var host in Hosts)
                    data.Add(subject.Id, shape.Id, host);
            }
        return data;
    }

    private static string ArmsFor(Subject subject, Shape shape)
    {
        var kinds = KindsOf(subject);
        return shape.Arms
            .Replace("OWNER", subject.Owner, StringComparison.Ordinal)
            .Replace("TYPO", Misspelled(kinds[0]), StringComparison.Ordinal)
            .Replace("K1", kinds[0], StringComparison.Ordinal)
            .Replace("K2", kinds[1], StringComparison.Ordinal)
            .Replace("OTHER", subject.Other, StringComparison.Ordinal)
            .Replace("LIMIT", subject.Threshold, StringComparison.Ordinal);
    }

    /// <summary>A kind with its last letter dropped, as a typo spells it.</summary>
    private static string Misspelled(string kind) => kind[..^1];

    /// <summary>
    /// The program for one cell: the library (always, so the import exists
    /// for every subject) and the app module holding the host.
    /// </summary>
    private static (IReadOnlyList<ModuleDecl> Modules, IReadOnlyList<string> Paths, string App) Program(
        Subject subject, string arms, string host, string rows = "", string declarations = "")
    {
        var app = $$"""
            module Hf.App

            import Hf.Lib as L
            {{declarations}}
            {{HostSource(subject, arms, host, rows)}}
            """;
        if (subject.Id == "bare-call")
        {
            app = app.Replace("import Hf.Lib as L", LibrarySource
                .Replace("module Hf.Lib", "", StringComparison.Ordinal), StringComparison.Ordinal);
            return ([TrulicParser.Parse(app)], ["App.trulic"], app);
        }
        return (
            [TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app)],
            ["Lib.trulic", "App.trulic"],
            app);
    }

    private static string Indent(string text, string indent) =>
        string.Join("\n" + indent, text.Split('\n'));

    /// <param name="rows">The answers the host owes, one <c>(input, answer)</c>
    /// pair per row, as Trulic spells them; empty for a refusal.</param>
    private static string HostSource(Subject subject, string arms, string host, string rows)
    {
        var verify = FunctionVerify(subject, rows);
        switch (host)
        {
            case "expression":
                return $$"""
                    /// The host.
                    pure Host({{subject.Parameters}}, fallback: {{subject.Value}}): {{subject.Value}}{{verify}}
                    {
                      return match {{subject.Call}} {
                        {{Indent(arms, "    ")}}
                      };
                    }
                    """;
            case "statement":
            {
                var blockArms = string.Join("\n", arms.Split('\n').Select(arm =>
                {
                    var split = arm.IndexOf(" => ", StringComparison.Ordinal);
                    return $"{arm[..split]} => {{\n  return {arm[(split + 4)..]};\n}}";
                }));
                return $$"""
                    /// The host.
                    pure Host({{subject.Parameters}}, fallback: {{subject.Value}}): {{subject.Value}}{{verify}}
                    {
                      match {{subject.Call}} {
                        {{Indent(blockArms, "    ")}}
                      };
                    }
                    """;
            }
            case "projection-handler":
            {
                var payload = subject.Value == "Integer" ? "G: Integer" : "At: LocalDateTime";
                var initial = subject.Value == "Integer" ? "-1" : "Instant(\"1999-01-01T00:00:00Z\")";
                var handlerArms = arms.Replace("fallback", "state.Last", StringComparison.Ordinal);
                return $$"""
                    /// The last value seen.
                    shape Seen {
                      Last: {{subject.Value}}
                    }

                    /// An input event.
                    union Ev {
                      Tick({{payload}})
                    }

                    projection Seen handles Ev {
                      init {
                        Last: {{initial}},
                      }

                      when Tick(evt) {
                        return Seen {
                          Last: match {{subject.HandlerCall}} {
                            {{Indent(handlerArms, "        ")}}
                          },
                        };
                      }{{ProjectionVerify(subject, rows)}}
                    }
                    """;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(host), host, "unknown host");
        }
    }

    // -----------------------------------------------------------------
    // Inputs and answers, in the host's C# vocabulary
    // -----------------------------------------------------------------

    private static readonly DateTimeOffset Fallback = new(1999, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset OtherInstant = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The host's inputs and answers for a subject, in C# and as a Trulic
    /// <c>verify</c> row spells them: an input the callee accepts and the
    /// success value it gives, an input it rejects with each kind, an accepted
    /// input whose value is not above the threshold (and its value), the
    /// host's fallback, and the value no input produces.
    /// </summary>
    private sealed record Answers(
        object Accepted, object Value, object Rejected, object RejectedOtherwise,
        object Low, object LowValue, object Fallback, object Other,
        string[] Inputs, string[] Values, string FallbackText);

    private static Answers AnswersFor(Subject subject) =>
        subject.Value == "Integer"
            ? new Answers(2L, 4L, 0L, -3L, 1L, 2L, -1L, 0L,
                ["2", "0", "-3", "1"], ["4", "2"], "-1")
            : new Answers(
                new System.DateTime(2026, 1, 15, 10, 0, 0),
                new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.Zero),
                new System.DateTime(2026, 3, 29, 2, 30, 0),
                new System.DateTime(2026, 10, 25, 2, 30, 0),
                new System.DateTime(2000, 6, 1, 10, 0, 0),
                new DateTimeOffset(2000, 6, 1, 8, 0, 0, TimeSpan.Zero),
                Fallback,
                OtherInstant,
                ["LocalDateTime(\"2026-01-15T10:00\")", "LocalDateTime(\"2026-03-29T02:30\")",
                 "LocalDateTime(\"2026-10-25T02:30\")", "LocalDateTime(\"2000-06-01T10:00\")"],
                ["Instant(\"2026-01-15T09:00:00Z\")", "Instant(\"2000-06-01T08:00:00Z\")"],
                "Instant(\"1999-01-01T00:00:00Z\")");

    /// <summary>
    /// What each input answers under a shape of the clean grid, one
    /// <c>input|answer</c> line per input, so <c>trulic compile</c> re-takes
    /// the cell. An input is the subject's first argument.
    /// </summary>
    private static string RowsFor(Subject subject, Shape shape)
    {
        var given = AnswersFor(subject);
        var accepted = shape.AcceptedIsValue ? given.Values[0] : subject.Other;
        var low = shape.AcceptedIsValue && shape.Id != "binding-in-guard-and-body" ? given.Values[1] : subject.Other;
        return string.Join("\n",
            $"{given.Inputs[0]}|{accepted}",
            $"{given.Inputs[1]}|{given.FallbackText}",
            $"{given.Inputs[2]}|{given.FallbackText}",
            $"{given.Inputs[3]}|{low}");
    }

    private static IEnumerable<(string Input, string Answer)> Pairs(string rows) =>
        rows.Length == 0
            ? []
            : rows.Split('\n').Select(row => (row[..row.IndexOf('|', StringComparison.Ordinal)],
                row[(row.IndexOf('|', StringComparison.Ordinal) + 1)..]));

    private static string FunctionVerify(Subject subject, string rows)
    {
        if (rows.Length == 0)
            return "";
        var zone = subject.Value == "Integer" ? "" : ", Zone.Of(\"Europe/Stockholm\")";
        var fallback = AnswersFor(subject).FallbackText;
        return "\n  verify \"answers for each input\" {\n"
            + string.Concat(Pairs(rows).Select(p => $"    ({p.Input}{zone}, {fallback}) == {p.Answer}\n"))
            + "  }";
    }

    private static string ProjectionVerify(Subject subject, string rows)
    {
        if (rows.Length == 0)
            return "";
        var field = subject.Value == "Integer" ? "G" : "At";
        return "\n\n  verify \"answers for each input\" {\n"
            + string.Concat(Pairs(rows).Select(p => $"    [Ev.Tick {{ {field}: {p.Input} }}] is {{ Last: {p.Answer} }}\n"))
            + "  }";
    }

    private static object FallbackFor(Subject subject) => AnswersFor(subject).Fallback;

    private static object[] HostArguments(Subject subject, object input) =>
        subject.Value == "Integer"
            ? [input, FallbackFor(subject)]
            : [input, global::Trulic.Runtime.Zone.Of("Europe/Stockholm")!, FallbackFor(subject)];

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_IsCleanCompilesAndAnswers(string subjectId, string shapeId, string host)
    {
        var subject = Subjects.Single(s => s.Id == subjectId);
        var shape = Shapes.Single(s => s.Id == shapeId);
        var (modules, paths, _) = Program(subject, ArmsFor(subject, shape), host, RowsFor(subject, shape));
        var assembly = Load(modules, paths, $"{subjectId}/{shapeId}/{host}");

        var given = AnswersFor(subject);
        var answers = new (object Input, object Expected)[]
        {
            (given.Accepted, shape.AcceptedIsValue ? given.Value : given.Other),
            (given.Rejected, given.Fallback),
            (given.RejectedOtherwise, given.Fallback),
            (given.Low, shape.AcceptedIsValue && shape.Id != "binding-in-guard-and-body" ? given.LowValue : given.Other),
        };

        if (host == "projection-handler")
        {
            var projection = assembly.GetType("Hf.App.SeenProjection")
                ?? throw new InvalidOperationException("SeenProjection not emitted");
            var apply = projection.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!;
            var initial = projection.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
                .GetValue(null);
            var tick = assembly.GetType("Hf.App.Ev")!.GetMethod("Tick", BindingFlags.Public | BindingFlags.Static)!;
            foreach (var (input, expected) in answers)
            {
                var state = apply.Invoke(null, [initial, tick.Invoke(null, [input])])!;
                Assert.Equal(expected, Member(state, "Last"));
            }
            return;
        }

        var function = Function(assembly, "Hf.App", "AppFunctions", "Host");
        foreach (var (input, expected) in answers)
            Assert.Equal(expected, function.Invoke(null, HostArguments(subject, input)));
    }

    // -----------------------------------------------------------------
    // Literal and comparison arms read the success value
    // -----------------------------------------------------------------

    /// <summary>
    /// A literal or comparison arm applies to the success value: <c>4 =&gt; …</c>
    /// means "the call succeeded with 4". So the arms below answer 100 for an
    /// input the callee doubles to 4, 200 for one it doubles above 4, and the
    /// fallback for each rejection.
    /// </summary>
    [Theory]
    [InlineData("expression")]
    [InlineData("statement")]
    public void ALiteralOrComparisonArm_ReadsTheSuccessValue(string host)
    {
        var subject = Subjects.Single(s => s.Id == "bare-call");
        var arms = "DivideByZero => fallback\nBad(why) => fallback\n4 => 100\n> 4 => 200\n_ => 0";
        var (modules, paths, _) = Program(subject, arms, host, "2|100\n3|200\n1|0\n0|-1\n-3|-1");
        var assembly = Load(modules, paths, $"literal arms/{host}");
        var function = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(100L, function.Invoke(null, [2L, -1L]));
        Assert.Equal(200L, function.Invoke(null, [3L, -1L]));
        Assert.Equal(0L, function.Invoke(null, [1L, -1L]));
        Assert.Equal(-1L, function.Invoke(null, [0L, -1L]));
        Assert.Equal(-1L, function.Invoke(null, [-3L, -1L]));
    }

    /// <summary>
    /// A success type that is an alias over a primitive. The alias emits as a
    /// record over its base, so a literal or comparison arm must test the
    /// primitive it wraps, as it does over an alias-typed subject.
    /// <paramref name="Inputs"/> and <paramref name="Answers"/> pair up, in
    /// Trulic's spelling and in C#'s. <paramref name="Over"/>, when set, is
    /// a second alias between <paramref name="Alias"/> and the primitive, so
    /// the arms test the primitive through two <c>Value</c> hops.
    /// </summary>
    public sealed record AliasSuccess(
        string Id, string Alias, string Base, string Arms,
        string[] Inputs, string[] Answers, object[] HostInputs, object[] HostAnswers,
        string? Over = null);

    private static readonly AliasSuccess[] AliasSuccesses =
    [
        new("integer-alias", "Count", "Integer",
            "DivideByZero => -1\n4 => 100\n> 4 => 200\nc when c > 1 => c\n_ => 7",
            ["2", "3", "1", "-1", "0"], ["100", "200", "2", "7", "-1"],
            [2L, 3L, 1L, -1L, 0L], [100L, 200L, 2L, 7L, -1L]),
        new("decimal-alias", "Ratio", "Decimal",
            "DivideByZero => -1.0\n1.5 => 100.0\n> 3.0 => 200.0\nr when r > 1.0 => r\n_ => 7.0",
            ["0.75", "2.0", "1.0", "0.25", "0.0"], ["100.0", "200.0", "2.0", "7.0", "-1.0"],
            [0.75m, 2.0m, 1.0m, 0.25m, 0.0m], [100.0m, 200.0m, 2.0m, 7.0m, -1.0m]),
        new("integer-alias-two-hops", "Tally", "Integer",
            "DivideByZero => -1\n4 => 100\n> 4 => 200\nc when c > 1 => c\n_ => 7",
            ["2", "3", "1", "-1", "0"], ["100", "200", "2", "7", "-1"],
            [2L, 3L, 1L, -1L, 0L], [100L, 200L, 2L, 7L, -1L],
            Over: "Count"),
    ];

    public static TheoryData<string, string> AliasSuccessCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var alias in AliasSuccesses)
            foreach (var host in Hosts)
                data.Add(alias.Id, host);
        return data;
    }

    private static string AliasSuccessSource(AliasSuccess alias, string host)
    {
        var two = alias.Base == "Integer" ? "2" : "2.0";
        var zero = alias.Base == "Integer" ? "0" : "0.0";
        var rows = alias.Inputs.Zip(alias.Answers).ToList();
        var arms = alias.Arms.Split('\n');
        string body;
        switch (host)
        {
            case "expression":
                body = $$"""
                    /// The host.
                    pure Host(n: {{alias.Base}}): {{alias.Base}}
                      verify "answers for each input" {
                    {{string.Concat(rows.Select(r => $"    ({r.First}) == {r.Second}\n"))}}  }
                    {
                      return match Risky(n) {
                        {{string.Join("\n    ", arms)}}
                      };
                    }
                    """;
                break;
            case "statement":
                body = $$"""
                    /// The host.
                    pure Host(n: {{alias.Base}}): {{alias.Base}}
                      verify "answers for each input" {
                    {{string.Concat(rows.Select(r => $"    ({r.First}) == {r.Second}\n"))}}  }
                    {
                      match Risky(n) {
                        {{string.Join("\n    ", arms.Select(arm =>
                        {
                            var split = arm.IndexOf(" => ", StringComparison.Ordinal);
                            return $"{arm[..split]} => {{\n      return {arm[(split + 4)..]};\n    }}";
                        }))}}
                      };
                    }
                    """;
                break;
            case "projection-handler":
                body = $$"""
                    /// The last answer.
                    shape Seen {
                      Last: {{alias.Base}}
                    }

                    /// An input event.
                    union Ev {
                      Tick(G: {{alias.Base}})
                    }

                    projection Seen handles Ev {
                      init {
                        Last: {{zero}},
                      }

                      when Tick(evt) {
                        return Seen {
                          Last: match Risky(evt.G) {
                            {{string.Join("\n        ", arms)}}
                          },
                        };
                      }

                      verify "answers for each input" {
                    {{string.Concat(rows.Select(r => $"    [Ev.Tick {{ G: {r.First} }}] is {{ Last: {r.Second} }}\n"))}}  }
                    }
                    """;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(host), host, "unknown host");
        }
        return $$"""
            module Hf.Alias

            /// A failure.
            error MathError {
              DivideByZero
            }

            {{(alias.Over is null
                ? $"/// A success value over a primitive.\ntype {alias.Alias}: {alias.Base}"
                : $"/// A count.\ntype {alias.Over}: {alias.Base}\n\n/// A success value over the count.\ntype {alias.Alias}: {alias.Over}")}}

            /// Doubles a number, refusing zero.
            pure Risky(n: {{alias.Base}}): {{alias.Alias}}
              rejects MathError
              check n != {{zero}} rejects MathError.DivideByZero
              verify "doubles a nonzero number" {
                ({{two}}) == {{alias.Alias}}({{two}} * {{two}})
                ({{zero}}) rejects MathError.DivideByZero
              }
            {
              return {{alias.Alias}}(n * {{two}});
            }

            {{body}}
            """;
    }

    /// <summary>
    /// A literal or comparison arm over an alias-typed success value tests the
    /// primitive the alias wraps, in every host, and a binding still takes the
    /// alias value.
    /// </summary>
    [Theory]
    [MemberData(nameof(AliasSuccessCells))]
    public void ALiteralOrComparisonArm_OverAnAliasSuccess_ReadsThePrimitive(string aliasId, string host)
    {
        var alias = AliasSuccesses.Single(a => a.Id == aliasId);
        var source = AliasSuccessSource(alias, host);
        if (alias.Over is not null)
        {
            // Two alias hops: the value pattern reaches the primitive through
            // the success alias's `Value` and the inner alias's `Value`.
            var emitted = string.Concat(CodeGenPipeline
                .EmitProject([TrulicParser.Parse(source)], ["Alias.trulic"], config: null)
                .Select(e => e.SourceText));
            Assert.Contains("IsError: false, Value: { Value: { Value: 4 } }", emitted, StringComparison.Ordinal);
        }
        var assembly = Load([TrulicParser.Parse(source)], ["Alias.trulic"], $"{aliasId}/{host}");
        var answers = alias.HostInputs.Zip(alias.HostAnswers).ToList();

        if (host == "projection-handler")
        {
            var projection = assembly.GetType("Hf.Alias.SeenProjection")
                ?? throw new InvalidOperationException("SeenProjection not emitted");
            var apply = projection.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!;
            var initial = projection.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
                .GetValue(null);
            var tick = assembly.GetType("Hf.Alias.Ev")!.GetMethod("Tick", BindingFlags.Public | BindingFlags.Static)!;
            foreach (var (input, expected) in answers)
            {
                var state = apply.Invoke(null, [initial, tick.Invoke(null, [input])])!;
                Assert.Equal(expected, Member(state, "Last"));
            }
            return;
        }

        var function = Function(assembly, "Hf.Alias", "AliasFunctions", "Host");
        foreach (var (input, expected) in answers)
            Assert.Equal(expected, function.Invoke(null, [input]));
    }

    // -----------------------------------------------------------------
    // A Boolean success value
    // -----------------------------------------------------------------

    /// <summary>
    /// Over a Boolean success value, unguarded <c>true</c> and <c>false</c>
    /// arms close the success value only: the kinds still need their arms, and
    /// a kind arm after the pair is reachable. Only <c>_</c> closes both.
    /// </summary>
    private static string BooleanSuccessSource(string arms) => $$"""
        module Hf.Flag

        /// A failure.
        error MathError {
          Bad
        }

        /// Whether a nonzero number is positive.
        pure Positive(n: Integer): Boolean
          rejects MathError
          check n != 0 rejects MathError.Bad
          verify "tells the sign" {
            (2) == true
            (-2) == false
            (0) rejects MathError.Bad
          }
        {
          return n > 0;
        }

        /// The host.
        pure Host(n: Integer): Integer
          verify "answers" {
            (2) == 1
            (-2) == 0
            (0) == 2
          }
        {
          return match Positive(n) {
            {{arms}}
          };
        }
        """;

    [Theory]
    [InlineData("Bad => 2\n    true => 1\n    false => 0")]
    [InlineData("true => 1\n    false => 0\n    Bad => 2")]
    public void TrueAndFalseArms_CloseTheSuccessValueOnly_AndRun(string arms)
    {
        var module = TrulicParser.Parse(BooleanSuccessSource(arms));
        var reported = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code.StartsWith("TRULIC20", StringComparison.Ordinal)
                        || d.Code.StartsWith("TRULIC21", StringComparison.Ordinal))
            .Select(d => $"{d.Code} {d.Location}: {d.Message}")
            .ToList();
        Assert.Empty(reported);

        var assembly = Load([module], ["Flag.trulic"], "boolean success");
        var host = Function(assembly, "Hf.Flag", "FlagFunctions", "Host");
        Assert.Equal(1L, host.Invoke(null, [2L]));
        Assert.Equal(0L, host.Invoke(null, [-2L]));
        Assert.Equal(2L, host.Invoke(null, [0L]));
    }

    [Fact]
    public void TrueAndFalseArms_WithoutTheKinds_AreTRULIC2077()
    {
        var reported = SemanticAnalyzer.Analyze([TrulicParser.Parse(BooleanSuccessSource("true => 1\n    false => 0"))])
            .Diagnostics
            .Where(d => d.Code.StartsWith("TRULIC20", StringComparison.Ordinal)
                        || d.Code.StartsWith("TRULIC21", StringComparison.Ordinal))
            .ToList();
        var missing = Assert.Single(reported);
        Assert.Equal("TRULIC2077", missing.Code);
        Assert.Contains("'Bad'", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AValueArmAfterTrueAndFalse_IsTRULIC2049_AndAKindArmIsNot()
    {
        var reported = SemanticAnalyzer.Analyze([TrulicParser.Parse(BooleanSuccessSource(
                "true => 1\n    false => 0\n    v => if (v) { 1 } else { 0 }\n    Bad => 2"))])
            .Diagnostics
            .Where(d => d.Code.StartsWith("TRULIC20", StringComparison.Ordinal)
                        || d.Code.StartsWith("TRULIC21", StringComparison.Ordinal))
            .ToList();
        var dead = Assert.Single(reported);
        Assert.Equal("TRULIC2049", dead.Code);
        Assert.Contains("Match arm 3 is unreachable because the `true` and `false` arms", dead.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------
    // A transition host
    // -----------------------------------------------------------------

    /// <summary>
    /// In a transition arrow, a binding takes the success value beside a
    /// field it is spelled like: a value name is lowercase and a field
    /// PascalCase (#1241, D16), so <c>ready</c> binds and <c>Ready</c> is
    /// the field the update writes. The arrow's verify rows run.
    /// </summary>
    [Fact]
    public void ABindingInATransition_TakesTheSuccessValue_BesideTheFieldItIsSpelledLike_AndRuns()
    {
        const string source = """
            module Hf.Move

            /// A failure.
            error MathError {
              Bad
            }

            /// A state.
            union St {
              Draft
              Done
            }

            /// Takes two from a number above three.
            pure Less(n: Integer): Integer
              rejects MathError
              check n > 3 rejects MathError.Bad
              verify "takes two" {
                (4) == 2
                (3) rejects MathError.Bad
              }
            {
              return n - 2;
            }

            /// A job.
            shape Job {
              Status: St
              Ready: Integer

              transitions on Status {
                Finish(n: Integer) {
                  Draft => Done
                    with { Ready: match Less(n) {
                      Bad => 0
                      ready => ready
                    } }
                }

                verify "finishing records the success value" {
                  Finish(Job { Status: St.Draft, Ready: 7 }, 4) is { Status: St.Done, Ready: 2 }
                  Finish(Job { Status: St.Draft, Ready: 7 }, 3) is { Status: St.Done, Ready: 0 }
                }
              }
            }
            """;
        var dir = Path.Combine(Path.GetTempPath(), "trulic-handling-transition-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Move.trulic"), source);
            var run = Trulic.Verification.VerifyRunner.Run(dir);
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
            var rows = run.Results.Where(r => r.EntryName.StartsWith("Job_", StringComparison.Ordinal)).ToList();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, row => Assert.Equal(Trulic.Verification.VerificationState.Verified, row.State));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // -----------------------------------------------------------------
    // An extern callee
    // -----------------------------------------------------------------

    // An extern call is the handling form too: its error union is the declared
    // one with the injected `Unexpected` kind, or the built-in `ExternFault`.
    // It has its own cells rather than a row of `Subjects`, because that union
    // always carries a third kind: the two-kind arm shapes would leave
    // `Unexpected` uncovered, and each refusal row's code set would differ for
    // this subject alone. The host axis is the same.

    private const string ExternSource = """
        extern module Hf.Ext impl "Ext.impl.cs"

        /// A failure.
        error MathError {
          DivideByZero
          Bad(Why: String)
        }

        /// Doubles a number in the host, refusing zero and negatives.
        public extern Risky(n: Integer): Result<Integer, MathError>
          check n != 0 rejects MathError.DivideByZero

        /// Doubles a number in the host.
        public extern Plain(n: Integer): Integer
        """;

    /// <summary>The host implementation: 7 throws, so the wrapper answers
    /// <c>Unexpected</c>; a negative input rejects with <c>Bad</c>.</summary>
    private const string ExternImplementation = """
        using System;
        using Trulic.Runtime;
        namespace Hf.Ext;
        public static partial class ExtFunctions
        {
            private static partial Result<long, MathError> Risky__Impl(long n) =>
                n == 7 ? throw new InvalidOperationException("seven")
                : n < 0 ? Result.Error<long, MathError>(MathError.Bad("negative"))
                : Result.Ok<long, MathError>(n * 2);

            private static partial long Plain__Impl(long n) =>
                n == 7 ? throw new InvalidOperationException("seven") : n * 2;
        }
        """;

    /// <summary>An arm shape over an extern call, and what the inputs 2, 0,
    /// -3 and 7 answer under it.</summary>
    public sealed record ExternShape(string Id, string Call, string Arms, long[] Answers);

    private static readonly ExternShape[] ExternShapes =
    [
        new("kinds-and-binding", "Risky",
            "DivideByZero => -1\nBad(why) => -2\nUnexpected { Extern: ext, ExceptionType: kind, Detail: detail } => -9\nv => v", [4, -1, -2, -9]),
        new("kinds-and-wildcard", "Risky", "DivideByZero => -1\nBad(why) => -2\n_ => 0", [0, -1, -2, 0]),
        new("qualified-injected-kind", "Risky",
            "MathError.DivideByZero => -1\nMathError.Bad(why) => -2\nMathError.Unexpected { Extern: ext, ExceptionType: kind, Detail: detail } => -9\nv => v",
            [4, -1, -2, -9]),
        new("extern-fault", "Plain", "Unexpected { Extern: ext, ExceptionType: kind, Detail: detail } => -9\nv => v", [4, 0, -6, -9]),
    ];

    private static readonly long[] ExternInputs = [2, 0, -3, 7];

    public static TheoryData<string, string> ExternCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var shape in ExternShapes)
            foreach (var host in Hosts)
                data.Add(shape.Id, host);
        return data;
    }

    /// <param name="answers">What the inputs 2, 0, -3 and 7 answer, for the
    /// host's verify rows; null for a refusal.</param>
    private static string ExternApp(string call, string arms, string host, long[]? answers = null)
    {
        var rows = answers is null ? [] : ExternInputs.Zip(answers).ToList();
        var verify = rows.Count == 0
            ? ""
            : "\n  verify \"answers for each input\" {\n"
              + string.Concat(rows.Select(r => $"    ({r.First}) == {r.Second}\n")) + "  }";
        var projectionVerify = rows.Count == 0
            ? ""
            : "\n\n  verify \"answers for each input\" {\n"
              + string.Concat(rows.Select(r => $"    [Ev.Tick {{ G: {r.First} }}] is {{ Last: {r.Second} }}\n")) + "  }";
        string Blocks(string text, string indent) => string.Join("\n" + indent, text.Split('\n').Select(arm =>
        {
            var split = arm.IndexOf(" => ", StringComparison.Ordinal);
            return $"{arm[..split]} => {{\n{indent}  return {arm[(split + 4)..]};\n{indent}}}";
        }));
        var body = host switch
        {
            "expression" => $$"""
                /// The host.
                pure Host(n: Integer): Integer{{verify}}
                {
                  return match {{call}}(n) {
                    {{Indent(arms, "    ")}}
                  };
                }
                """,
            "statement" => $$"""
                /// The host.
                pure Host(n: Integer): Integer{{verify}}
                {
                  match {{call}}(n) {
                    {{Blocks(arms, "    ")}}
                  };
                }
                """,
            "projection-handler" => $$"""
                /// The last answer.
                shape Seen {
                  Last: Integer
                }

                /// An input event.
                union Ev {
                  Tick(G: Integer)
                }

                projection Seen handles Ev {
                  init {
                    Last: 0,
                  }

                  when Tick(evt) {
                    return Seen {
                      Last: match {{call}}(evt.G) {
                        {{Indent(arms, "        ")}}
                      },
                    };
                  }{{projectionVerify}}
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(host), host, "unknown host"),
        };
        return $$"""
            module Hf.App

            import Hf.Ext

            {{body}}
            """;
    }

    /// <summary>
    /// Each kind of an extern's error union, the injected <c>Unexpected</c>
    /// among them, reaches its own arm, and a binding takes the success value,
    /// in every host.
    /// </summary>
    [Theory]
    [MemberData(nameof(ExternCells))]
    public void AnExternCall_IsTheHandlingForm_InEveryHost(string shapeId, string host)
    {
        var shape = ExternShapes.Single(s => s.Id == shapeId);
        var app = ExternApp(shape.Call, shape.Arms, host, shape.Answers);
        var assembly = Load(
            [TrulicParser.Parse(ExternSource), TrulicParser.Parse(app)], ["Ext.trulic", "App.trulic"],
            $"extern/{shapeId}/{host}", ExternImplementation);
        var answers = ExternInputs.Zip(shape.Answers).ToList();

        if (host == "projection-handler")
        {
            var projection = assembly.GetType("Hf.App.SeenProjection")
                ?? throw new InvalidOperationException("SeenProjection not emitted");
            var apply = projection.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!;
            var initial = projection.GetProperty("Initial", BindingFlags.Public | BindingFlags.Static)!
                .GetValue(null);
            var tick = assembly.GetType("Hf.App.Ev")!.GetMethod("Tick", BindingFlags.Public | BindingFlags.Static)!;
            foreach (var (input, expected) in answers)
            {
                var state = apply.Invoke(null, [initial, tick.Invoke(null, [input])])!;
                Assert.Equal(expected, Member(state, "Last"));
            }
            return;
        }

        var function = Function(assembly, "Hf.App", "AppFunctions", "Host");
        foreach (var (input, expected) in answers)
            Assert.Equal(expected, function.Invoke(null, [input]));
    }

    private static readonly Refusal[] ExternRefusals =
    [
        new("injected-kind-left-out", "DivideByZero => -1\nBad(why) => -2\nv => v",
            "TRULIC2077", "'Unexpected'", 0, IsError: false, ["TRULIC2077"]),
        new("misspelled-injected-kind", "DivideByZero => -1\nBad(why) => -2\nUnexpectd => 0\n_ => 1",
            "TRULIC2100", "'Unexpectd'", 3, IsError: true, ["TRULIC2100"]),
        new("some-arm", "DivideByZero => -1\nBad(why) => -2\nSome(x) => 0\n_ => 1",
            "TRULIC2100", "'Some(x)'", 3, IsError: true, ["TRULIC2100"]),
    ];

    public static TheoryData<string, string> ExternRefusalCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var refusal in ExternRefusals)
            foreach (var host in Hosts)
                data.Add(refusal.Id, host);
        return data;
    }

    [Theory]
    [MemberData(nameof(ExternRefusalCells))]
    public void EveryExternRefusal_HasItsCodeNameAndLocation(string refusalId, string host)
    {
        var refusal = ExternRefusals.Single(r => r.Id == refusalId);
        var app = ExternApp("Risky", refusal.Arms, host);
        var reported = SemanticAnalyzer.Analyze([TrulicParser.Parse(ExternSource), TrulicParser.Parse(app)])
            .Diagnostics
            .Where(d => d.Code.StartsWith("TRULIC20", StringComparison.Ordinal)
                        || d.Code.StartsWith("TRULIC21", StringComparison.Ordinal))
            .ToList();
        var listing = string.Join("\n", reported.Select(d => $"  {d.Code} {d.Location}: {d.Message}"));
        Assert.True(
            refusal.All.Order(StringComparer.Ordinal).SequenceEqual(
                reported.Select(d => d.Code).Order(StringComparer.Ordinal)),
            $"extern/{refusalId}/{host}: expected [{string.Join(", ", refusal.All)}], got:\n{listing}");
        var diagnostic = Assert.Single(reported, d =>
            d.Code == refusal.Code && d.Message.Contains(refusal.Names, StringComparison.Ordinal));
        Assert.Equal(LocationOf(app, refusal.Arms, host, refusal.AtArm), diagnostic.Location);
    }

    // -----------------------------------------------------------------
    // Refusals
    // -----------------------------------------------------------------

    /// <summary>
    /// A refusal: the arms, the diagnostic under test (its code, the text its
    /// message must carry with <c>K1</c>/<c>K2</c> substituted, and the arm it
    /// sits on, one-based, or 0 for the <c>match</c> keyword), and every match
    /// diagnostic the program draws, so a second rule describing the same
    /// defect fails the cell.
    /// </summary>
    /// <param name="Declarations">Declarations the app module adds for the
    /// refusal, such as a union whose variant an arm names.</param>
    public sealed record Refusal(
        string Id, string Arms, string Code, string Names, int AtArm, bool IsError, string[] All,
        string Declarations = "");

    private const string ColorUnion = """

        /// A colour, unrelated to any call.
        union Color {
          Red
          Green
        }

        """;

    private static readonly Refusal[] Refusals =
    [
        new("unknown-qualified-kind", "OWNER.Nope => fallback\n_ => OTHER",
            "TRULIC2100", "'Nope'", 1, IsError: true, ["TRULIC2100"]),
        new("unknown-payload-kind", "Nope(x) => fallback\n_ => OTHER",
            "TRULIC2100", "'Nope'", 1, IsError: true, ["TRULIC2100"]),
        new("no-kind-and-no-value", "K1 => fallback",
            "TRULIC2077", "'K2'", 0, IsError: false, ["TRULIC2077", "TRULIC2077"]),
        new("kinds-and-no-value", "K1 => fallback\nK2 => fallback",
            "TRULIC2077", "success value", 0, IsError: false, ["TRULIC2077"]),
        new("value-and-no-kind", "K1 => fallback\nv => v",
            "TRULIC2077", "'K2'", 0, IsError: false, ["TRULIC2077"]),
        new("second-binding-arm", "K1 => fallback\nK2 => fallback\nv => v\nw => w",
            "TRULIC2049", "arm 3 binds the success value", 4, IsError: false, ["TRULIC2049"]),
        new("arm-after-wildcard", "_ => fallback\nv => v",
            "TRULIC2049", "wildcard", 2, IsError: false, ["TRULIC2049"]),
        new("duplicate-kind", "K1 => fallback\nK1 => fallback\n_ => OTHER",
            "TRULIC2086", "'K1'", 2, IsError: false, ["TRULIC2086"]),
        new("guarded-binding-closes-nothing", "K1 => fallback\nK2 => fallback\nv when v > LIMIT => v",
            "TRULIC2097", "arm 3", 3, IsError: true, ["TRULIC2077", "TRULIC2097"]),
        new("misspelled-kind-before-wildcard", "TYPO => fallback\n_ => OTHER",
            "TRULIC2100", "'TYPO'", 1, IsError: true, ["TRULIC2100"]),
        // A PascalCase name is a case, never a binding (D16), so the
        // misspelled kind leaves the success value uncovered as well as K2.
        new("misspelled-kind-before-the-kind", "TYPO => fallback\nK1 => fallback",
            "TRULIC2100", "'TYPO'", 1, IsError: true, ["TRULIC2077", "TRULIC2077", "TRULIC2100"]),
        new("variant-of-an-unrelated-union", "K1 => fallback\nK2 => fallback\nRed => OTHER",
            "TRULIC2098", "'Color'", 3, IsError: true, ["TRULIC2077", "TRULIC2098"], ColorUnion),
        new("some-arm-over-a-plain-value", "K1 => fallback\nK2 => fallback\nSome(x) => fallback\n_ => OTHER",
            "TRULIC2100", "'Some(x)'", 3, IsError: true, ["TRULIC2100"]),
        new("none-arm-over-a-plain-value", "K1 => fallback\nK2 => fallback\nNone => fallback\n_ => OTHER",
            "TRULIC2100", "'None'", 3, IsError: true, ["TRULIC2100"]),
    ];

    public static TheoryData<string, string, string> RefusalCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var subject in Subjects)
            foreach (var refusal in Refusals)
                foreach (var host in Hosts)
                    data.Add(subject.Id, refusal.Id, host);
        return data;
    }

    [Theory]
    [MemberData(nameof(RefusalCells))]
    public void EveryRefusal_HasItsCodeNameAndLocation(string subjectId, string refusalId, string host)
    {
        var subject = Subjects.Single(s => s.Id == subjectId);
        var refusal = Refusals.Single(r => r.Id == refusalId);
        var kinds = KindsOf(subject);
        var arms = ArmsFor(subject, new Shape(refusal.Id, refusal.Arms, AcceptedIsValue: false));
        var (modules, _, app) = Program(subject, arms, host, declarations: refusal.Declarations);

        var reported = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Code.StartsWith("TRULIC20", StringComparison.Ordinal)
                        || d.Code.StartsWith("TRULIC21", StringComparison.Ordinal))
            .ToList();
        var listing = string.Join("\n", reported.Select(d => $"  {d.Code} {d.Location}: {d.Message}"));
        Assert.True(
            refusal.All.Order(StringComparer.Ordinal).SequenceEqual(
                reported.Select(d => d.Code).Order(StringComparer.Ordinal)),
            $"{subjectId}/{refusalId}/{host}: expected [{string.Join(", ", refusal.All)}], got:\n{listing}");

        var names = refusal.Names
            .Replace("TYPO", Misspelled(kinds[0]), StringComparison.Ordinal)
            .Replace("K1", kinds[0], StringComparison.Ordinal)
            .Replace("K2", kinds[1], StringComparison.Ordinal);
        var diagnostic = Assert.Single(reported, d =>
            d.Code == refusal.Code && d.Message.Contains(names, StringComparison.Ordinal));
        Assert.Equal(
            refusal.IsError ? Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                : Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning,
            diagnostic.Severity);
        Assert.Equal(LocationOf(app, arms, host, refusal.AtArm), diagnostic.Location);
    }

    /// <summary>
    /// Where the <paramref name="arm"/>-th arm starts in <paramref name="app"/>
    /// (one-based), or the <c>match</c> keyword for 0, in any host. Each host
    /// writes an arm's pattern and its <c>=&gt;</c> as the arms spell them and
    /// rewrites only the body, so the pattern with its arrow finds the arm.
    /// </summary>
    private static SourceLocation LocationOf(string app, string arms, string host, int arm)
    {
        var anchor = host == "projection-handler" ? "when Tick(evt)" : "pure Host";
        var index = app.IndexOf("match ", app.IndexOf(anchor, StringComparison.Ordinal), StringComparison.Ordinal);
        var armTexts = arms.Split('\n');
        for (var i = 0; i < arm; i++)
        {
            var pattern = armTexts[i][..(armTexts[i].IndexOf(" => ", StringComparison.Ordinal) + 4)];
            index = app.IndexOf(pattern, index + 1, StringComparison.Ordinal);
        }
        var line = 1 + app.Take(index).Count(c => c == '\n');
        var column = index - app.LastIndexOf('\n', index);
        return new SourceLocation(line, column);
    }

    /// <summary>
    /// Over a callee whose success type is an <c>Option</c>, <c>Some</c> and
    /// <c>None</c> are cases of the success value, as over any subject of that
    /// type (#1241, D16): the arms test the value the call returned, and the
    /// kinds answer the error union. The program runs and picks each arm.
    /// </summary>
    [Fact]
    public void SomeAndNoneArms_OverAnOptionSuccess_TestTheSuccessValue_AndRun()
    {
        var app = """
            module Hf.Opt

            /// A failure.
            error MathError {
              DivideByZero
            }

            /// Wraps a small nonzero number.
            pure RiskyOpt(n: Integer): Option<Integer>
              rejects MathError
              check n != 0 rejects MathError.DivideByZero
              verify "wraps a small nonzero number" {
                (4) == Some(4)
                (9) == None
                (0) rejects MathError.DivideByZero
              }
            {
              if (n > 5) {
                return None;
              }
              return Some(n);
            }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (4) == 4
                (9) == 0
                (0) == -1
              }
            {
              return match RiskyOpt(n) {
                DivideByZero => -1
                Some(x) => x
                None => 0
              };
            }
            """;
        var reported = SemanticAnalyzer.Analyze([TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Code.StartsWith("TRULIC20", StringComparison.Ordinal)
                        || d.Code.StartsWith("TRULIC21", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(reported);

        var assembly = Load([TrulicParser.Parse(app)], ["Opt.trulic"], "Some and None over an Option success");
        var host = Function(assembly, "Hf.Opt", "OptFunctions", "Host");
        Assert.Equal(4L, host.Invoke(null, [4L]));
        Assert.Equal(0L, host.Invoke(null, [9L]));
        Assert.Equal(-1L, host.Invoke(null, [0L]));
    }

    // -----------------------------------------------------------------
    // A kind's payload is typed by the union its callee declares
    // -----------------------------------------------------------------

    /// <summary>
    /// A kind arm's payload binding takes its field's type in the error union
    /// the callee declares, read in the module that declares it. The consumer
    /// imports only the callee, and declares a kind of the same name whose
    /// payload is an Integer; read by name here, <c>why</c> would be that
    /// Integer and <c>why.length</c> refused.
    /// </summary>
    [Fact]
    public void AKindPayload_IsTypedByTheUnionTheCalleeDeclares()
    {
        var app = """
            module Hf.App

            import Hf.Lib as L { Risky }

            /// A local failure whose kind shares the library's name.
            error OtherError {
              Bad(Why: Integer)
            }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (2) == 4
                (0) == 0
                (-3) == 8
              }
            {
              return match L.Risky(n) {
                DivideByZero => 0
                Bad(why) => why.length
                v => v
              };
            }
            """;
        var assembly = Load(
            [TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"],
            "kind payload under a selective import");

        var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(4L, host.Invoke(null, [2L]));
        Assert.Equal(0L, host.Invoke(null, [0L]));
        Assert.Equal(8L, host.Invoke(null, [-3L]));
    }

    /// <summary>
    /// The same, where the consumer declares a union of the same name: the
    /// arm reaches the library's union through the import qualifier, and its
    /// payload is the library's String. The import does not name the union, and
    /// the handling form lowers the arm through the union the callee declares,
    /// so it compiles and runs.
    /// </summary>
    [Fact]
    public void AKindPayload_IsTypedByTheUnionTheCalleeDeclares_OverASameNamedLocalUnion()
    {
        var app = """
            module Hf.App

            import Hf.Lib as L { Risky }

            /// A local failure of the library's name.
            error MathError {
              Bad(Why: Integer)
            }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (2) == 4
                (0) == 0
                (-3) == 8
              }
            {
              return match L.Risky(n) {
                L.MathError.DivideByZero => 0
                L.MathError.Bad(why) => why.length
                v => v
              };
            }
            """;
        var assembly = Load(
            [TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"],
            "qualified kind over a same-named local union");

        var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(4L, host.Invoke(null, [2L]));
        Assert.Equal(0L, host.Invoke(null, [0L]));
        Assert.Equal(8L, host.Invoke(null, [-3L]));
    }

    /// <summary>
    /// A kind spelled through an import alias that does not name the error
    /// union, with no local union of its name, in each kind spelling: the
    /// handling form lowers it through the union the callee declares.
    /// </summary>
    [Theory]
    [InlineData("L.MathError.Bad(why) => why.length")]
    [InlineData("L.MathError.Bad { Why: why } => why.length")]
    [InlineData("Hf.Lib.MathError.Bad(why) => why.length")]
    public void AKindSpelledThroughAnImportThatDoesNotNameTheUnion_Runs(string arm)
    {
        var app = $$"""
            module Hf.App

            import Hf.Lib as L { Risky }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (2) == 4
                (0) == 0
                (-3) == 8
              }
            {
              return match L.Risky(n) {
                L.MathError.DivideByZero => 0
                {{arm}}
                v => v
              };
            }
            """;
        var assembly = Load(
            [TrulicParser.Parse(LibrarySource), TrulicParser.Parse(app)], ["Lib.trulic", "App.trulic"],
            "qualified kind through an import that does not name the union");

        var host = Function(assembly, "Hf.App", "AppFunctions", "Host");
        Assert.Equal(4L, host.Invoke(null, [2L]));
        Assert.Equal(0L, host.Invoke(null, [0L]));
        Assert.Equal(8L, host.Invoke(null, [-3L]));
    }

    /// <summary>
    /// A PascalCase name over the handling form is a case, never a binding
    /// (#1241, D16), in a block arm as in an expression arm. A union's own
    /// name — another union, the success type, the error union — is no case
    /// of the success type, so it is refused at the pattern (TRULIC2100), and
    /// the arm's body reads the name as what it declares: <c>Other.Active</c>
    /// is a variant of <c>Other</c>, which a <c>Pick</c> result refuses
    /// (TRULIC2099).
    /// </summary>
    [Theory]
    [InlineData("return match Find(n) {\n    DivideByZero => Pick.Dot\n    Other => Other.Active\n  };", true)]
    [InlineData("match Find(n) {\n    DivideByZero => {\n      Pick.Dot;\n    }\n    Other => {\n      Other.Active;\n    }\n  };", true)]
    [InlineData("return match Find(n) {\n    DivideByZero => Pick.Dot\n    Pick => Pick.Wide\n  };", false)]
    [InlineData("return match Find(n) {\n    DivideByZero => Pick.Dot\n    MathError => Pick.Wide\n  };", false)]
    public void AUnionsName_IsACase_AndIsRefusedAtThePattern_InEveryArmForm(string body, bool readsAnotherUnion)
    {
        var app = $$"""
            module Hf.Named

            /// A failure.
            error MathError {
              DivideByZero
            }

            /// Another union.
            union Other {
              Active
              Idle
            }

            /// The success type.
            union Pick {
              Dot
              Wide
            }

            /// Finds one.
            pure Find(n: Integer): Pick
              rejects MathError
              check n != 0 rejects MathError.DivideByZero
              verify "finds" {
                (2) == Pick.Wide
                (0) rejects MathError.DivideByZero
              }
            {
              return Pick.Wide;
            }

            /// The host.
            pure Host(n: Integer): Pick
              verify "answers" {
                (2) == Pick.Wide
              }
            {
              {{body}}
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        var name = body.Split('\n')
            .Select(l => l.Trim())
            .First(l => l.Contains("=>") && !l.StartsWith("DivideByZero", StringComparison.Ordinal))
            .Split(' ')[0];
        var error = Assert.Single(errors, d => d.Code == "TRULIC2100");
        Assert.StartsWith($"Pattern '{name}' is not a variant of 'Pick'", error.Message, StringComparison.Ordinal);
        var hostLine = app.Split('\n').ToList().FindIndex(l => l.Contains("pure Host"));
        var armLine = app.Split('\n').Select((l, i) => (l, i))
            .First(x => x.i > hostLine && x.l.TrimStart().StartsWith(name + " =>", StringComparison.Ordinal)).i;
        Assert.Equal(armLine + 1, error.Location.Line);
        Assert.Equal(readsAnotherUnion ? ["TRULIC2099", "TRULIC2100"] : ["TRULIC2100"],
            errors.Select(d => d.Code).Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The success type's own name is a case when that type is no union, too
    /// (D16): <c>Integer =&gt; Integer + 1</c> is refused at the pattern as
    /// naming the type, and the body's <c>Integer</c> is a type, which is no
    /// value (TRULIC2157).
    /// </summary>
    [Fact]
    public void TheSuccessTypesName_IsACase_AndIsRefusedAtThePattern()
    {
        var app = """
            module Hf.Named

            /// A failure.
            error MathError {
              DivideByZero
            }

            /// Doubles one.
            pure Half(n: Integer): Integer
              rejects MathError
              check n != 0 rejects MathError.DivideByZero
              verify "doubles" {
                (2) == 4
                (0) rejects MathError.DivideByZero
              }
            {
              return n * 2;
            }

            /// The host.
            pure Host(n: Integer): Integer
              verify "answers" {
                (2) == 2
              }
            {
              return match Half(n) {
                DivideByZero => 0
                Integer => Integer + 1
              };
            }
            """;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        var error = Assert.Single(errors, d => d.Code == "TRULIC2100");
        Assert.StartsWith(
            "Pattern 'Integer' names the type of the match subject, not a case", error.Message, StringComparison.Ordinal);
        Assert.Equal((28, 5), (error.Location.Line, error.Location.Column));
        var read = Assert.Single(errors, d => d.Code != "TRULIC2100");
        Assert.Equal(("TRULIC2157", 28, 16), (read.Code, read.Location.Line, read.Location.Column));
    }

    /// <summary>
    /// The subject keyword applied in a verify row (<c>it(args)</c>, or a bare
    /// <c>it</c> for a subject that takes no arguments) calls the function under
    /// test, so a <c>match</c> over it is the handling form when that function
    /// rejects. Analysis judges it as the emitter lowers it, in an input and in
    /// an expectation: a binding arm binds, the uncovered kinds are TRULIC2077,
    /// and a misspelled kind is TRULIC2100.
    /// </summary>
    [Theory]
    [InlineData("(match it(false) { true => false\n      false => true }) == true", "", "TRULIC2077")]
    [InlineData("(false) == match it(false) { Bad => false\n      v => v }", "", "")]
    [InlineData("(false) == match it(false) { Bad => false\n      Bda => false\n      v => v }", "TRULIC2100", "")]
    [InlineData("(false) == match Pick() { Bad => false\n      v => v > 0 }", "", "")]
    [InlineData("() == match it { Bad => 1\n      v => v }", "", "", "Pick")]
    [InlineData("() == match it { v => v }", "", "TRULIC2077", "Pick")]
    public void ASubjectApplicationInARow_IsTheHandlingForm(
        string row, string error, string warning, string host = "Flip")
    {
        var app = $$"""
            module App

            error Err {
              Bad
            }

            /// Flips one.
            pure Flip(b: Boolean): Boolean
              rejects Err
              check !b rejects Err.Bad
              verify "flips false" {
                (false) == true
              }
              verify "refuses true" {
                (true) rejects Err.Bad
              }
            {{(host == "Flip" ? "  verify \"applies it\" {\n    " + row + "\n  }" : "")}}
            {
              return !b;
            }

            /// Picks one.
            contextual Pick(): Integer
              rejects Err
              verify "refuses" {
                () rejects Err.Bad
              }
            {{(host == "Pick" ? "  verify \"applies it\" {\n    " + row + "\n  }" : "")}}
            {
              reject Err.Bad;
            }
            """;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(app)]).Diagnostics;
        // `Pick` only rejects, so it has no happy-path row (TRULIC3001).
        var errors = diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Where(d => d.Code != "TRULIC3001")
            .Select(d => d.Code)
            .ToList();
        Assert.Equal(error.Length == 0 ? [] : [error], errors);
        var coverage = diagnostics.Where(d => d.Code == "TRULIC2077").ToList();
        if (warning.Length == 0)
            Assert.Empty(coverage);
        else
            Assert.Contains(coverage, d => d.Message.Contains("does not cover variant 'Bad'"));
    }

    /// <summary>
    /// The subject axis names every kind its error union declares, and no
    /// other: the arms above are written from <see cref="KindsOf"/>, so a kind
    /// added to either union reaches every cell or fails here.
    /// </summary>
    [Fact]
    public void EverySubject_NamesTheKindsItsErrorUnionDeclares()
    {
        Assert.Equal(["DivideByZero", "Bad"], KindsOf(Subjects[0]));
        Assert.Equal(["SkippedByDaylightSaving", "AmbiguousByDaylightSaving"], KindsOf(Subjects[2]));
    }

    // -----------------------------------------------------------------
    // Harness
    // -----------------------------------------------------------------

    /// <param name="hostSources">C# the emitted project needs beside it, such
    /// as an extern module's implementation.</param>
    private static Assembly Load(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths, string what, params string[] hostSources)
    {
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            $"{what}: semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(modules, paths, config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "RejectingCallHandlingForm_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
                .Concat(hostSources.Select((source, i) => CSharpSyntaxTree.ParseText(source, path: $"Host{i}.cs"))),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslyn.Count == 0,
            $"{what}: the emitted project does not compile:\n" + string.Join(
                Environment.NewLine, roslyn.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, $"{what}: emit failed");
        return Assembly.Load(pe.ToArray());
    }

    private static MethodInfo Function(Assembly assembly, string ns, string className, string name) =>
        (assembly.GetType($"{ns}.{className}")
         ?? throw new InvalidOperationException($"Type '{ns}.{className}' not found in the emitted assembly"))
            .GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException($"Method '{name}' not found on '{ns}.{className}'");

    private static object Member(object instance, string name)
    {
        var type = instance.GetType();
        return (type.GetProperty(name)?.GetValue(instance)
                ?? type.GetField(name)?.GetValue(instance))
               ?? throw new InvalidOperationException(
                   $"'{name}' is not a readable member of '{type.FullName}'");
    }
}
