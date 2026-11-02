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

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Inside a transition, a reference to a subject field reaches the generated
/// method's <c>self</c> whatever the reference is spelled like, and a path that
/// only LOOKS rooted on a field keeps its static reading (#633, #652, #614).
/// <para>
/// The grid crosses two axes. <see cref="Spellings"/> is how the body names the
/// field: bare, a dotted path, the receiver of an intrinsic, of a UFCS call or
/// of a lambda-taking call, a field read inside a lambda, the three Color
/// Color forms of a field declared with its own type's name, and a field named
/// after a union but declared with another type. The rewrite decides each one
/// on the path's head, and a head that is a field is not always a field path:
/// <c>Phase.Open</c> over <c>Phase: Phase</c> names a variant, and
/// <c>Gate.Open</c> over <c>Gate: Lever</c> names a member
/// (docs/language-reference.md, "Qualified names").
/// <see cref="Positions"/> is where the reference appears: each expression slot
/// of a transition arrow, and three containers inside a <c>with</c> value.
/// The containers are crossed at the <c>with</c> slot only, because every slot
/// reaches them through the same recursive walk.
/// </para>
/// <para>
/// Each cell is compiled and its verify rows RUN. A spelling holds on
/// <c>Gauge.Hi</c> and fails on <c>Gauge.Lo</c>, and every position has a row
/// for each example that expects the opposite result, so a reference that
/// compiles but reads the wrong value also fails.
/// </para>
/// <para>
/// The spelling axis is hand-kept. No owner enumerates the ways an expression
/// can name a field, so a spelling missing here is one this grid does not
/// judge. The position axis is crossed against the AST by
/// <see cref="ThePositionAxis_CoversEveryExpressionSlotOfAnArrow"/>.
/// </para>
/// </summary>
public class TransitionFieldPathTests
{
    /// <summary>Each spelling is a Boolean that holds on <c>Gauge.Hi</c> and
    /// fails on <c>Gauge.Lo</c>. <c>amount</c> is 4 in every row, and every
    /// <c>tags</c> element is 2.</summary>
    private static readonly Dictionary<string, string> Spellings = new(StringComparer.Ordinal)
    {
        ["bare field"] = "Level > 2",
        // #633: a capitalized head parses as a qualified identifier, not a
        // member access.
        ["dotted field path"] = "Meas.X > 100",
        ["intrinsic on a field"] = "Lines.contains(9)",
        // #652: an intrinsic is refused by the UFCS lowering, so the receiver
        // rewrite cannot depend on that lowering.
        ["intrinsic on a nested field path"] = "Meas.Flags.contains(1)",
        ["UFCS call on a field"] = "Meas.Twice() > 100",
        // #614 repros 1 and 3.
        ["lambda call on a field"] = "Lines.filter(q => q > amount).Length > 0",
        // #614 repro 2: the receiver is a parameter, the field is in the lambda.
        ["field inside a lambda on a parameter"] = "tags.filter(q => q > Cutoff).Length > 0",
        // Color Color: `Core: Core`. `X` is not a variant, so the path is a
        // member path and roots on the field.
        ["Color Color member path"] = "Core.X > 5",
        // Color Color: `Phase: Phase`. `Open` is a variant of the field's own
        // type, so `Phase.Open` keeps the static reading.
        ["Color Color variant"] = "Phase == Phase.Open",
        ["Color Color variant construction"] = "Mark == Mark.Tagged(Level)",
        // Color Color: `Bytes: Bytes`. `Empty` is a built-in value of the
        // field's own type, so `Bytes.Empty` keeps the static reading on a
        // longer path too (#1094), beside the field read itself.
        ["Color Color built-in value"] = "Bytes.Empty.Length < Bytes.Length",
        ["Color Color built-in value, rendered"] = "Uuid.Empty.Text != Uuid.Text",
        // The other half of the Color Color rule: `Gate` names a visible union
        // that declares `Open`, but the field `Gate: Lever` has another type,
        // so the path is a member path and roots on the field.
        ["field named after a union, of another type"] = "Gate.Open",
        // #614 repro 2: a lambda on a parameter list that reads only a
        // parameter, joined to a field, beside a `String` field.
        ["field and a lambda on a parameter that reads a parameter"] =
            "Level > 2 && tags.filter(q => q < amount).Length > 0",
    };

    private sealed record Position(string Slot, string Arrow, string Rows);

    /// <summary>The arrow for each position, with <c>{E}</c> standing for the
    /// spelling, and the verify rows that decide it.</summary>
    private static readonly Dictionary<string, Position> Positions = new(StringComparer.Ordinal)
    {
        ["check condition"] = new("CheckClause.Condition", """
            Idle => Live(true)
              check {E}
                rejects Err.Bad { Flag: false }
            """, """
            Go(Gauge.Hi, 4, [2]) is { Stage: Stage.Live(true) }
            Go(Gauge.Lo, 4, [2]) rejects Err.Bad { Flag: false }
            """),
        ["rejects payload"] = new("CheckClause.RejectsExpr", """
            Idle => Live(true)
              check tags.Length < 2
                rejects Err.Bad { Flag: {E} }
            """, """
            Go(Gauge.Hi, 4, [2]) is { Stage: Stage.Live(true) }
            Go(Gauge.Hi, 4, [2, 2]) rejects Err.Bad { Flag: true }
            Go(Gauge.Lo, 4, [2, 2]) rejects Err.Bad { Flag: false }
            """),
        ["with value"] = new("TransitionArrow.WithUpdates", """
            Idle => Live(true)
              with { Ok: {E} }
            """, WithRows),
        // #744: a `when` guard chooses the arrow, so a wrong reading takes
        // the other one.
        ["guard"] = new("TransitionArrow.Guard", """
            Idle => Live(true) when {E}
            Idle => Live(false)
            """, """
            Go(Gauge.Hi, 4, [2]) is { Stage: Stage.Live(true) }
            Go(Gauge.Lo, 4, [2]) is { Stage: Stage.Live(false) }
            """),
        ["target payload"] = new("TransitionArrow.TargetVariant", """
            Idle => Live({E})
            """, """
            Go(Gauge.Hi, 4, [2]) is { Stage: Stage.Live(true) }
            Go(Gauge.Lo, 4, [2]) is { Stage: Stage.Live(false) }
            """),
        ["match subject in a with value"] = new("TransitionArrow.WithUpdates", """
            Idle => Live(true)
              with {
                Ok: match {E} {
                  true => true
                  false => false
                }
              }
            """, WithRows),
        ["lambda body in a with value"] = new("TransitionArrow.WithUpdates", """
            Idle => Live(true)
              with { Ok: [0].filter(z => {E}).Length > 0 }
            """, WithRows),
        ["call argument in a with value"] = new("TransitionArrow.WithUpdates", """
            Idle => Live(true)
              with { Ok: Same({E}) }
            """, WithRows),
    };

    private const string WithRows = """
        Go(Gauge.Hi, 4, [2]) is { Ok: true }
        Go(Gauge.Lo, 4, [2]) is { Ok: false }
        """;

    private static string Module(string spelling, string position)
    {
        var p = Positions[position];
        var arrow = p.Arrow.Replace("{E}", Spellings[spelling], StringComparison.Ordinal);
        return $$"""
            module App

            union Phase {
              Open
              Shut
            }

            union Mark {
              Plain
              Tagged(N: Integer)
            }

            union Stage {
              Idle
              Live(Ok: Boolean)
            }

            union Gate {
              Open
              Shut
            }

            shape Lever {
              Open: Boolean
            }

            shape Core {
              X: Integer
              Flags: List<Integer>
            }

            error Err {
              Bad(Flag: Boolean)
            }

            pure Twice(c: Core): Integer
              verify "doubles" {
                (Core { X: 2, Flags: [] }) is 4
              }
            {
              return c.X * 2;
            }

            pure Same(b: Boolean): Boolean
              verify "same" {
                (true) is true
              }
            {
              return b;
            }

            entity Gauge {
              Id: Integer
              Stage: Stage
              Phase: Phase
              Mark: Mark
              Gate: Lever
              Name: String
              Core: Core
              Meas: Core
              Lines: List<Integer>
              Level: Integer
              Cutoff: Integer
              Ok: Boolean
              Bytes: Bytes
              Uuid: Uuid

              example Hi {
                Id: 1
                Stage: Stage.Idle
                Phase: Phase.Open
                Mark: Mark.Tagged(3)
                Gate: Lever { Open: true }
                Name: "hi"
                Core: Core { X: 7, Flags: [] }
                Meas: Core { X: 500, Flags: [1] }
                Lines: [1, 5, 9]
                Level: 3
                Cutoff: 1
                Ok: false
                Bytes: Bytes.FromHex("0102")
                Uuid: Uuid("6f9619ff-8b86-d011-b42d-00cf4fc964ff")
              }

              example Lo {
                Id: 2
                Stage: Stage.Idle
                Phase: Phase.Shut
                Mark: Mark.Plain
                Gate: Lever { Open: false }
                Name: "lo"
                Core: Core { X: 2, Flags: [] }
                Meas: Core { X: 5, Flags: [] }
                Lines: [1]
                Level: 1
                Cutoff: 5
                Ok: true
                Bytes: Bytes.Empty
                Uuid: Uuid.Empty
              }

              transitions on Stage {
                Go(amount: Integer, tags: List<Integer>) {
            {{Indent(arrow, 6)}}
                  Live => Live(true)
                }

                verify "arrow" {
            {{Indent(p.Rows, 6)}}
                }
              }
            }
            """;
    }

    private static string Indent(string text, int spaces) =>
        string.Join("\n", text.Split('\n').Select(line => new string(' ', spaces) + line));

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var spelling in Spellings.Keys)
            foreach (var position in Positions.Keys)
                data.Add(spelling, position);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryFieldReferenceReadsTheSubject(string spelling, string position)
    {
        var source = Module(spelling, position);
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"  {d.Code} {d.Location}: {d.Message}")
            .ToArray();
        Assert.True(analysisErrors.Length == 0,
            "The cell must be analysis-clean, or the emit claim is vacuous:\n"
            + string.Join(Environment.NewLine, analysisErrors) + "\n" + source);

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["App.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "TransitionFieldPath_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        var errors = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")
            .ToArray();
        Assert.True(result.Success,
            $"'{spelling}' at '{position}' passed analysis and the emitted C# does not compile:\n"
            + string.Join(Environment.NewLine, errors));

        var rows = EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()))
            .Where(entry => entry.Block == "arrow")
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                return (entry.Name, Context: context);
            })
            .ToList();
        var expectedRows = Positions[position].Rows.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.Equal(expectedRows, rows.Count);
        var wrong = rows.Where(r => r.Context.Outcome != VerifyOutcome.Pass).ToList();
        Assert.True(wrong.Count == 0,
            $"'{spelling}' at '{position}' compiled and read the wrong value:\n"
            + string.Join(Environment.NewLine, wrong.Select(r => $"  {r.Name}: {r.Context}")));
    }

    /// <summary>
    /// The position axis names every expression slot of a transition arrow.
    /// The slots are read from the AST records, so a slot added there is a
    /// position this grid must gain.
    /// </summary>
    [Fact]
    public void ThePositionAxis_CoversEveryExpressionSlotOfAnArrow()
    {
        static IEnumerable<string> ExpressionSlots(Type record) =>
            record.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p => typeof(AstNode).IsAssignableFrom(p.PropertyType)
                    || p.PropertyType.IsGenericType
                        && p.PropertyType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                        && typeof(AstNode).IsAssignableFrom(p.PropertyType.GetGenericArguments()[0]))
                .Select(p => $"{record.Name}.{p.Name}");

        // `Checks` holds the clauses whose own slots are listed; it is not a
        // slot an expression is written in. `SourcePatterns` holds the
        // arrow's source patterns (#744 with #1241, D16), which bind names
        // only (TRULIC1014 refuses a value there), so no field is read in them.
        var derived = ExpressionSlots(typeof(TransitionArrow))
            .Concat(ExpressionSlots(typeof(CheckClause)))
            .Where(slot => slot is not ("TransitionArrow.Checks" or "TransitionArrow.SourcePatterns"))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
        var covered = Positions.Values.Select(p => p.Slot).Distinct()
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(derived, covered);
    }

    /// <summary>
    /// A field <c>Bytes: Bytes</c> or <c>Uuid: Uuid</c> assigned the built-in
    /// value of its own type in a <c>with</c> keeps the static reading, as a
    /// longer path does (#1094). The value reading was CS0176.
    /// </summary>
    [Fact]
    public void AColorColorFieldAssignedItsBuiltInValue_ReadsTheType()
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.ColorColorValueField

                union Stage {
                  Idle
                  Live
                }

                shape Doc {
                  Stage: Stage
                  Bytes: Bytes
                  Uuid: Uuid
                  N: Integer

                  example Full {
                    Stage: Stage.Idle
                    Bytes: Bytes.FromHex("0102")
                    Uuid: Uuid("6f9619ff-8b86-d011-b42d-00cf4fc964ff")
                    N: 0
                  }

                  transitions on Stage {
                    Go {
                      Idle => Live
                        with { Bytes: Bytes.Empty, Uuid: Uuid.Empty, N: Bytes.Empty.Length + Bytes.Length }
                    }

                    verify "go" {
                      Go(Doc.Full) is { Bytes: Bytes.Empty, Uuid: Uuid.Empty, N: 2 }
                    }
                  }
                }
                """)]);

        Assert.Equal("clean", outcome.Status);
        Assert.Empty(outcome.DiagnosticCodes);
    }

    /// <summary>
    /// The refusal half of the rule. <c>Phase.Open</c> over a field
    /// <c>Phase: Stage</c> takes the value reading, and <c>Stage</c> has no
    /// member <c>Open</c>, so analysis refuses the path before emit, in the
    /// transition as elsewhere.
    /// </summary>
    [Fact]
    public void FieldNamedAfterAUnion_WithoutTheMember_IsRefusedAtCheck()
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", """
                module Test.OtherTypeNoMember

                union Phase {
                  Open
                  Shut
                }

                union Stage {
                  Idle
                  Live
                }

                shape Crate {
                  Phase: Stage
                  Stage: Stage
                  Ok: Boolean

                  example Opened {
                    Phase: Stage.Idle
                    Stage: Stage.Idle
                    Ok: false
                  }

                  transitions on Stage {
                    Go {
                      Idle => Live
                        with { Ok: Phase.Open == Phase.Open }
                    }

                    verify "go" {
                      Go(Crate.Opened) is { Ok: true }
                    }
                  }
                }
                """)]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal(
            [Trulic.Compiler.Diagnostics.DiagnosticCodes.UndeclaredMember],
            outcome.DiagnosticCodes);
    }

    [Fact]
    public void NestedWithUpdate_TargetTypesTextThroughAnAliasOverDate()
    {
        var module = TrulicParser.Parse("""
            module Test.NestedTransitionDate

            type ReleaseDate: Date

            union Stage {
              Draft
              Released
            }

            shape Audit {
              ReleasedOn: ReleaseDate
            }

            type WrappedAudit: Audit

            shape Record {
              Stage: Stage
              Audit: WrappedAudit

              example Drafted {
                Stage: Stage.Draft
                Audit: Audit { ReleasedOn: "2026-09-30" }
              }

              transitions on Stage {
                Release {
                  Draft => Released
                    with { Audit.ReleasedOn: "2026-10-01" }
                }

                verify "release" {
                  Release(Record.Drafted) is { Stage: Stage.Released }
                }
              }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"  {d.Code} {d.Location}: {d.Message}")
            .ToArray();
        Assert.True(analysisErrors.Length == 0,
            "The fixture must be analysis-clean before its emitted C# is compiled:\n"
            + string.Join(Environment.NewLine, analysisErrors));

        var emitted = CodeGenPipeline.EmitProject(
            analysis.Modules, ["Cell.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "NestedTransitionDate_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        var errors = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")
            .ToArray();

        Assert.True(result.Success,
            "A nested transition update must coerce its value to the terminal field type:\n"
            + string.Join(Environment.NewLine, errors));

        var assembly = Assembly.Load(pe.ToArray());
        var record = assembly.GetType("Test.NestedTransitionDate.Record")!;
        var original = record.GetProperty("Drafted")!.GetValue(null)!;
        var transition = assembly.GetType("Test.NestedTransitionDate.RecordTransitions")!
            .GetMethod("Release")!;
        var accepted = transition.Invoke(null, [original])!;
        Assert.True((bool)Property(accepted, "IsOk"));
        var updated = Property(accepted, "Value");

        Assert.Equal(new DateOnly(2026, 10, 1), ReleasedOn(updated));
        Assert.Equal(new DateOnly(2026, 9, 30), ReleasedOn(original));

        static DateOnly ReleasedOn(object value) =>
            (DateOnly)Property(
                Property(Property(Property(value, "Audit"), "Value"), "ReleasedOn"), "Value");
        static object Property(object value, string name) =>
            value.GetType().GetProperty(name)!.GetValue(value)!;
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
