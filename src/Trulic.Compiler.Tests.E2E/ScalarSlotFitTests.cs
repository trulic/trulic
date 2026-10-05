using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A value of one built-in scalar written where a slot of a different one is
/// declared is refused (#835, TRULIC2115).
/// <para>
/// The worst pair is <c>DateTime</c> in an <c>Instant</c> slot, and it is worst
/// because it COMPILED. The host defines an implicit
/// <c>DateTime</c>-to-<c>DateTimeOffset</c> conversion that reads
/// <c>TimeZoneInfo.Local</c>, so the value gained the machine's offset and its
/// ticks moved, with no diagnostic on either side.
/// <see cref="TheZoneInventingConversion_MovesTheTicks"/> measures that against
/// the host rather than asserting it, so the reason this pair is refused is a
/// fact the suite re-takes.
/// </para>
/// <para>
/// Every other refused pair was already broken — CS0029, CS1503 or CS0266 from
/// generated code — so this rule replaces a C# error naming a C# type with a
/// Trulic one naming the types the author wrote. Only the zone-inventing pair
/// changes what a program DOES.
/// </para>
/// </summary>
public class ScalarSlotFitTests
{
    /// <summary>
    /// The positions that carry a DECLARED scalar slot. <c>branch-merge</c> is
    /// not one — an unannotated <c>let</c> over an if-expression is typed by
    /// the host's common-type rule, not by a declaration — and
    /// <c>row-operator</c> answers through one generic equality for Bytes
    /// results and bare-literal casts (residual of #789). Body-level
    /// mismatched scalars are TRULIC2116.
    /// <c>where-clause</c> reaches nothing this classifier compiles.
    /// </summary>
    private static readonly string[] SlotPositions =
    [
        "callee-return", "body-let", "callee-argument", "verify-row-slot",
        "construction-field", "example-value", "transition-update",
    ];

    // -------------------------------------------------------------------------
    // The acceptance that was the defect
    // -------------------------------------------------------------------------

    /// <summary>
    /// The host conversion this rule exists to refuse, measured. A
    /// <c>System.DateTime</c> widens to a <c>DateTimeOffset</c> by reading
    /// <c>TimeZoneInfo.Local</c>, so the ticks move by the machine's offset
    /// wherever that offset is not zero. Asserted as the host's own behaviour so
    /// the rule's reason cannot go stale.
    /// </summary>
    [Fact]
    public void TheZoneInventingConversion_MovesTheTicks()
    {
        var naive = new DateTime(2026, 6, 11, 9, 30, 0, DateTimeKind.Unspecified);
        DateTimeOffset widened = naive;

        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(naive), widened.Offset);
        Assert.Equal(naive, widened.DateTime);
    }

    [Theory]
    [MemberData(nameof(ZoneInventingCells))]
    public void ADateTimeInAnInstantSlot_WasAcceptedAndIsNowRefused(string position, string feed)
    {
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, "DateTime", "Instant", feed));

        Assert.True(
            outcome.Render() == $"rejected [{DiagnosticCodes.ScalarSlotTypeMismatch}]",
            $"A `DateTime` in an `Instant` slot at {position}|{feed} is '{outcome.Render()}'. "
            + "This pair compiled through a conversion that reads TimeZoneInfo.Local, so it is "
            + "the one cell of this rule where the refusal changes what a program DOES rather "
            + "than which diagnostic reports it.\n" + outcome.Detail);
    }

    public static TheoryData<string, string> ZoneInventingCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var position in SlotPositions)
        foreach (var feed in OperandTypeGrid.FeedsFor(position))
            data.Add(position, feed);
        return data;
    }

    /// <summary>
    /// Every intrinsic whose result is an <c>Integer</c>, at an <c>Int32</c>
    /// and an <c>Integer</c> slot, in each form a value takes there: bare, with
    /// <c>+ 1</c>, as a call argument, as a variant payload, and in a
    /// comparison (#1083). The population is
    /// <see cref="IntrinsicReceiverGridTests.IntegerResults"/>, and each
    /// <c>List&lt;Integer&gt;</c> row also runs over a <c>List&lt;Int32&gt;</c>,
    /// where a <c>fold</c> or <c>sum</c> can accumulate at another width.
    /// <para>
    /// The oracle is the host, read independently of the rule: the program is
    /// emitted and compiled whatever analysis says. Analysis refuses with
    /// TRULIC2115 exactly where the host refuses, and is silent where it
    /// compiles. So a narrowing reaches no host error, and a program that
    /// compiles is not refused. The fixtures carry no <c>verify</c> row: the
    /// question is which slot a value fits, and that is decided before a row
    /// runs. <see cref="FoldAccumulatorTests"/> runs the values.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(IntegerResultSlotCells))]
    public void AnIntegerResult_FitsASlotExactlyWhereTheHostAccepts(string cell, string form, string slot)
    {
        var (_, receiver, apply, other) = IntegerResultsWithInt32Lists().Single(entry => entry.Cell == cell);
        var (returns, expression) = form switch
        {
            "bare" => (slot, apply),
            "plus-one" => (slot, $"{apply} + 1"),
            "argument" => (slot, $"Echo({apply})"),
            "payload" => ("Box", $"Box.Size({apply})"),
            "comparison" => ("Boolean", $"{apply} > 0"),
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var module = TrulicParser.Parse($$"""
            module Test.CountSlot

            union Box {
              Size(N: {{slot}})
            }

            pure Echo(n: {{slot}}): {{slot}} {
              return n;
            }

            pure F(r: {{receiver}}, other: {{other}}, dur: Duration): {{returns}} {
              return {{expression}};
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code)
            .ToList();
        var hostRefuses = HostRefuses(module);

        if (slot == "Int32" && form != "comparison" && IntegerResultSlotKnownRed.TryGetValue(cell, out var probe))
        {
            Assert.True(errors.Count == 0 && hostRefuses,
                $"`{expression}` over a `{receiver}` is known red (probes/{probe}): analysis silent and "
                + $"the host refusing. Analysis now gives [{string.Join(", ", errors)}] and the host "
                + $"{(hostRefuses ? "refuses" : "compiles")} it. Move the entry.");
            return;
        }

        Assert.True(
            errors.SequenceEqual(hostRefuses ? [DiagnosticCodes.ScalarSlotTypeMismatch] : []),
            $"`{expression}` with `{apply}` over a `{receiver}` at a `{slot}` slot: analysis gives "
            + $"[{string.Join(", ", errors)}], and the host {(hostRefuses ? "refuses" : "compiles")} it.");
    }

    /// <summary>
    /// The cells whose result the binder does not type, so no rule judges them
    /// at an <c>Int32</c> slot and the host refuses them: <c>count</c> and
    /// <c>sum</c> over a <c>String</c> or a <c>Map</c>. The binder reads those
    /// receivers through a <c>List</c> contract, and their element has no Trulic
    /// type (#1103). Each entry names its probe.
    /// </summary>
    private static readonly Dictionary<string, string> IntegerResultSlotKnownRed = new(StringComparer.Ordinal)
    {
        ["String.count"] = "1036-a-count-over-a-string-at-an-int32-slot",
        ["String.sum"] = "1036-a-count-over-a-string-at-an-int32-slot",
        ["Map.count"] = "1036-a-count-over-a-string-at-an-int32-slot",
        ["Map.sum"] = "1036-a-count-over-a-string-at-an-int32-slot",
    };

    [Fact]
    public void EveryIntegerResultSlotKnownRedEntry_IsACellWithAProbe()
    {
        var cells = IntegerResultsWithInt32Lists().Select(entry => entry.Cell).ToHashSet(StringComparer.Ordinal);
        var probes = System.IO.Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E", "probes");
        Assert.All(IntegerResultSlotKnownRed, entry =>
        {
            Assert.Contains(entry.Key, cells);
            Assert.True(System.IO.Directory.Exists(System.IO.Path.Combine(probes, entry.Value)),
                $"{entry.Key} cites probes/{entry.Value}, which does not exist.");
        });
    }

    public static TheoryData<string, string, string> IntegerResultSlotCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (cell, _, _, _) in IntegerResultsWithInt32Lists())
        {
            foreach (var slot in new[] { "Int32", "Integer" })
                foreach (var form in new[] { "bare", "plus-one", "argument", "payload" })
                    data.Add(cell, form, slot);
            data.Add(cell, "comparison", "Integer");
        }
        return data;
    }

    private static IEnumerable<(string Cell, string Receiver, string Apply, string Other)> IntegerResultsWithInt32Lists() =>
        IntrinsicReceiverGridTests.IntegerResults()
            .Concat(IntrinsicReceiverGridTests.IntegerResults()
                .Where(entry => entry.Receiver == "List<Integer>")
                .Select(entry => (entry.Cell.Replace("List.", "List<Int32>.", StringComparison.Ordinal),
                    "List<Int32>", entry.Apply, entry.Other)));

    [Fact]
    public void TheIntegerResultSlotAxis_HasEveryRowAndItsInt32Twin() =>
        Assert.Equal(
            IntrinsicReceiverGridTests.IntegerResults().Count
            + IntrinsicReceiverGridTests.IntegerResults().Count(entry => entry.Receiver == "List<Integer>"),
            IntegerResultsWithInt32Lists().Select(entry => entry.Cell).Distinct(StringComparer.Ordinal).Count());

    private static bool HostRefuses(Ast.ModuleDecl module)
    {
        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "CountSlot_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var stream = new System.IO.MemoryStream();
        return !compilation.Emit(stream).Success;
    }

    /// <summary>
    /// The refusal names the two types the author WROTE and the conversion the
    /// language does define, so following it lands on a program that compiles.
    /// </summary>
    [Fact]
    public void TheRefusal_NamesBothTypesAndTheConversionThatWorks()
    {
        var hit = Assert.Single(
            Diagnostics("""
                module Test.SlotMessage
                pure Op(d: DateTime): Instant { return d; }
                """),
            x => x.Code == DiagnosticCodes.ScalarSlotTypeMismatch);

        Assert.Contains("`DateTime`", hit.Message, StringComparison.Ordinal);
        Assert.Contains("`Instant`", hit.Message, StringComparison.Ordinal);
        Assert.Contains(".at(zone)", hit.Message, StringComparison.Ordinal);
        Assert.Equal(2, hit.Location.Line);
    }

    /// <summary>
    /// Every conversion a remedy NAMES is compiled here, and the spellings come
    /// out of the remedy string rather than being listed beside it.
    /// <para>
    /// The remedy once named a spelling that did not exist, and an author
    /// following it reached TRULIC2002 — "Member call 'at' is not a Trulic
    /// intrinsic or a known function". Prose cannot fail, so the check has to
    /// read the prose: each cell extracts a <c>.name(arg)</c> spelling from
    /// <see cref="ScalarSlotFit.Remedy"/>, builds the smallest rule that uses
    /// it, and classifies that rule. A remedy that starts naming a road nobody
    /// built fails here without anyone rewriting a fixture.
    /// </para>
    /// <para>
    /// The rule's CONTRACT is derived too: a member the table says rejects gets
    /// the channel it rejects with, and a total one gets none — so a remedy that
    /// keeps its spelling while the member's contract moves also fails.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(SpellingsTheRemediesName))]
    public void TheZoneRemedies_NameConversionsThatRun(
        string valueBase, string slotBase, string member)
    {
        var rule = RuleUsing(valueBase, member);
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", "module Test.ZoneRemedy\n\n" + rule + "\n")]);

        Assert.True(outcome.Render() == "clean",
            $"the remedy for a `{valueBase}` in a `{slotBase}` slot names `.{member}(…)`, and a "
            + $"rule written that way is '{outcome.Render()}'. An author following the remedy "
            + $"does not land on a program that compiles.\n\n{rule}\n{outcome.Detail}");
    }

    /// <summary>
    /// Every <c>.name(arg)</c> spelling any remedy names, as
    /// (value, slot, member). Derived from the remedy TEXT over every governed
    /// pair, so a spelling added to a remedy is compiled without being listed.
    /// </summary>
    public static TheoryData<string, string, string> SpellingsTheRemediesName()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (value, slot, member) in RemedySpellings())
            data.Add(value, slot, member);
        return data;
    }

    private static readonly Regex SpelledMember =
        new(@"`\.(?<name>[A-Za-z][A-Za-z0-9]*)\(", RegexOptions.Compiled);

    private static IEnumerable<(string Value, string Slot, string Member)> RemedySpellings()
    {
        foreach (var value in ScalarSlotFit.GovernedNames)
            foreach (var slot in ScalarSlotFit.GovernedNames)
            {
                if (ScalarSlotFit.Accepts(value, slot)) continue;
                foreach (Match m in SpelledMember.Matches(ScalarSlotFit.Remedy(value, slot)))
                    yield return (value, slot, m.Groups["name"].Value);
            }
    }

    /// <summary>
    /// The smallest rule that uses <paramref name="member"/> on a
    /// <paramref name="valueBase"/> receiver, with the contract the member's own
    /// row asks for and one happy-path row. <c>Zone.Utc</c> keeps every one of
    /// these on a label no transition touches, so the answer does not move with
    /// the bundled release.
    /// </summary>
    private static string RuleUsing(string valueBase, string member)
    {
        var row = TemporalMembers.Of(valueBase, member);
        Assert.True(row is not null,
            $"a remedy names `.{member}(…)` on a `{valueBase}`, and the member table has no such "
            + "row — so the spelling an author would copy resolves to nothing.");

        var m = row!.Value;
        var contract = m.Rejects is null ? "" : $"  rejects {m.Rejects}\n";
        return $"pure Op(subject: {m.Receiver}, zone: {m.Argument}): {m.Result}\n"
            + contract
            + "  verify \"the remedy's own spelling\" {\n"
            + $"    ({LiteralOf(m.Receiver)}, Zone.Utc) == {LiteralOf(m.Result)}\n"
            + RejectionRowsFor(m.Rejects, m.Receiver)
            + "  }\n"
            + $"{{\n  return subject.{member}(zone);\n}}";
    }

    /// <summary>
    /// The rows a rejecting remedy owes (#859). The happy row stays on
    /// <c>Zone.Utc</c>, which no transition touches; a row that DEMONSTRATES a
    /// daylight-saving kind cannot, so these two name a zone that has both and
    /// the labels either side of its 2026 transitions.
    /// <para>
    /// Only <c>DaylightSavingFault</c> reaches here today. A member that starts
    /// declaring some other union fails on the assertion rather than silently
    /// emitting no row, which would put the cell back where #859 found it.
    /// </para>
    /// </summary>
    private static string RejectionRowsFor(string? rejects, string receiver)
    {
        if (rejects is null)
            return "";

        Assert.True(rejects == "DaylightSavingFault",
            $"a temporal member declares `rejects {rejects}`, and this fixture only knows how to "
            + "demonstrate DaylightSavingFault. Give the new union its rows here.");
        Assert.True(receiver == "DateTime",
            $"a `{receiver}` receiver reaches a rejecting conversion, and only a civil label has "
            + "a gap and an overlap to write rows over.");

        const string zone = "Zone.Of(\"Europe/Stockholm\")";
        return $"    (DateTime(\"2026-03-29T02:30\"), {zone})\n"
            + "      rejects DaylightSavingFault.SkippedByDaylightSaving\n"
            + $"    (DateTime(\"2026-10-25T02:30\"), {zone})\n"
            + "      rejects DaylightSavingFault.AmbiguousByDaylightSaving\n";
    }

    /// <summary>One label and the instant it names in UTC, so every cell above
    /// reads the same moment from whichever side its receiver sits on.</summary>
    private static string LiteralOf(string typeName) => typeName switch
    {
        "DateTime" => "DateTime(\"2026-01-20T12:00\")",
        "Instant" => "Instant(\"2026-01-20T12:00:00Z\")",
        _ => throw new Xunit.Sdk.XunitException(
            $"a remedy names a conversion over `{typeName}`, which has no literal here."),
    };

    /// <summary>
    /// The remedies name spellings at all, and exactly this many. A remedy
    /// rewritten into prose that names none would leave the theory above with
    /// no cells and pass silently.
    /// </summary>
    [Fact]
    public void TheRemedies_NameTheConversionsTheLanguageHas()
    {
        var spellings = RemedySpellings().ToList();

        Assert.Equal(
            ["at", "atEarlier", "atLater", "in"],
            spellings.Select(s => s.Member).Distinct().OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(4, spellings.Count);
        Assert.All(spellings, s => Assert.NotNull(TemporalMembers.Of(s.Value, s.Member)));
    }

    // -------------------------------------------------------------------------
    // The whole relation, crossed against the pipeline
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every governed name pair at every declared-slot position, fed by a
    /// non-literal route. The expected side comes from
    /// <see cref="OperandTypeGrid.SlotAcceptsByTheLanguage"/> — the table
    /// WRITTEN DOWN in the test layer — and the actual side from the pipeline,
    /// so a mutation of <see cref="ScalarSlotFit.Accepts"/> moves one side
    /// only. Reading the production predicate here instead would move both and
    /// the theory could not fail.
    /// <para>
    /// The written table is crossed against the production owner exactly once,
    /// by <see cref="TheWrittenSlotTable_IsExactlyWhatTheFitOwnerAccepts"/>.
    /// </para>
    /// <para>
    /// The <c>literal</c> feed is excluded here and crossed on its own below: a
    /// bare literal TARGET-TYPES to the slot, so its own type is not the
    /// question this rule asks.
    /// </para>
    /// </summary>
    public static TheoryData<string, string, string> SlotCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var position in SlotPositions)
        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
            data.Add(position, left, right);
        return data;
    }

    [Theory]
    [MemberData(nameof(SlotCells))]
    public void EveryPairAtADeclaredSlot_LandsWhereTheFitOwnerSays(
        string position, string left, string right)
    {
        // `call` is a route every position admits, and it never target-types.
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, left, right, "call"));

        var expected = OperandTypeGrid.SlotAccepts(left, right)
            ? "clean"
            : $"rejected [{DiagnosticCodes.ScalarSlotTypeMismatch}]";

        Assert.True(string.Equals(expected, outcome.Render(), StringComparison.Ordinal),
            $"`{left}` at a `{right}` slot ({position}) is '{outcome.Render()}' but the written "
            + $"slot table says '{expected}'.\n" + outcome.Detail);
    }

    /// <summary>
    /// A bare literal is NOT this rule's question, at any slot. It target-types,
    /// so `42` at a `Decimal` slot reads as a number and `"2026-01-20"` at a
    /// `Date` slot reads as a day. A rule that read the literal's own type would
    /// refuse every one of them.
    /// </summary>
    [Theory]
    [InlineData("Integer", "Decimal", "clean")]
    [InlineData("Integer", "Int64", "clean")]
    [InlineData("String", "Date", "clean")]
    [InlineData("String", "Time", "clean")]
    [InlineData("String", "Uuid", "clean")]
    [InlineData("String", "Instant", "clean")]
    [InlineData("String", "Duration", "clean")]
    public void ABareLiteral_TargetTypesAndIsNotJudgedHere(
        string left, string right, string _)
    {
        var sample = left == "String" ? SampleTextFor(right) : "42";
        var files = OperandTypeGrid.Build("example-value", left, right, "literal")
            .Select(f => (f.Name,
                f.Source.Replace(OperandTypeGrid.Sample(left), sample, StringComparison.Ordinal)))
            .ToList();

        var outcome = InvariantClassifier.ClassifySources(files);

        Assert.True(outcome.Render() == "clean",
            $"A bare `{left}` literal at a `{right}` slot is '{outcome.Render()}'. A literal "
            + "target-types, so TRULIC2115 must not read its own declared type.\n"
            + outcome.Detail);
    }

    /// <summary>
    /// A NEGATED constant, and constant arithmetic over one. Both target-type
    /// the same way a bare literal does, and neither is a <c>LiteralExpr</c>
    /// node: <c>-42</c> parses as a unary minus over one.
    /// <para>
    /// This is a measured over-fire, not a hypothetical. The first cut of this
    /// rule asked "is this node a literal" and refused <c>W: -42</c> at an
    /// <c>Int32</c> field — the shape <c>ExplicitTextProjectionTests</c>' own
    /// fixture carries, which is how it was caught. A non-overridable error on
    /// that program cannot be suppressed.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Int32", "-42")]
    [InlineData("Int32", "42")]
    [InlineData("Int64", "-42")]
    [InlineData("Decimal", "-1234.5")]
    [InlineData("Decimal", "-42")]
    [InlineData("Int32", "-40 - 2")]
    [InlineData("Int32", "2 * -21")]
    public void ANegatedOrComputedConstant_TargetTypesLikeABareLiteral(
        string slotType, string constant)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.ConstantSlot

            shape Row {
              F: {{slotType}}

              example Only {
                F: {{constant}}
              }
            }

            pure Op(): Boolean
              verify "the slot, not the value" {
                () == true
              }
            {
              let slot: {{slotType}} = {{constant}};
              return slot == slot;
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"`{constant}` at a `{slotType}` slot is '{outcome.Render()}'. A constant "
            + "target-types, so TRULIC2115 must not read the type the binder gives it.\n"
            + outcome.Detail);
    }

    /// <summary>
    /// A <c>+</c> of string literals is a <c>String</c>, also when the parts
    /// join to a legal text. Only a bare literal spells a scalar that a string
    /// literal spells (§3.1), so the <c>let</c> is refused here and not by the
    /// host (CS0029). At a <c>String</c> slot the same constant is clean.
    /// </summary>
    [Theory]
    [InlineData("Duration", "\"PT\" + \"1H\"",
        "a `String` cannot fill the `Duration` slot required here: a `String` and a `Duration` denote different things, and this language defines no conversion between them.")]
    [InlineData("Date", "\"2026-\" + \"01-20\"",
        "a `String` cannot fill the `Date` slot required here: a `String` and a `Date` denote different things, and this language defines no conversion between them.")]
    [InlineData("Time", "\"09:\" + \"30:00\"",
        "a `String` cannot fill the `Time` slot required here: a `String` and a `Time` denote different things, and this language defines no conversion between them.")]
    [InlineData("DateTime", "\"2026-01-01\" + \"T09:30:00\"",
        "a `String` cannot fill the `DateTime` slot required here: a `String` and a `DateTime` denote different things, and this language defines no conversion between them.")]
    [InlineData("Instant", "\"2026-01-01T00:00:00\" + \"Z\"",
        "a `String` cannot fill the `Instant` slot required here: a `String` and an `Instant` denote different things, and this language defines no conversion between them.")]
    [InlineData("Uuid", "\"11111111-1111-1111-\" + \"1111-111111111111\"",
        "a `String` cannot fill the `Uuid` slot required here: a `String` is not a `Uuid`, and this language defines no conversion between them.")]
    [InlineData("String", "\"PT\" + \"1H\"", null)]
    public void AConcatenationOfStrings_SpellsOnlyAString(string slotType, string constant, string? message)
    {
        var errors = Diagnostics($$"""
            module Test.ConcatenationSlot

            pure Op(): Boolean
              verify "the slot" {
                () == true
              }
            {
              let slot: {{slotType}} = {{constant}};
              return slot == slot;
            }
            """).Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();

        Assert.Equal(
            message is null ? [] : [$"{DiagnosticCodes.ScalarSlotTypeMismatch} 8: {message}"],
            errors.Select(d => $"{d.Code} {d.Location.Line}: {d.Message}"));
    }

    /// <summary>
    /// The value's type is the one the EMITTER gives it. An unannotated
    /// <c>let</c> lowers to <c>var</c>, so <c>let n = 1</c> is a C# <c>int</c>
    /// — but the binder's let-inference answers <c>Integer</c>, and reading
    /// that refused this program at three positions while <c>return 1;</c> at
    /// the same slot stayed clean. Same constant, opposite answer, one
    /// <c>let</c> apart.
    /// <para>
    /// A rule keyed on a source that answers a different question than the code
    /// it governs is the defect class the whole time-model plan exists to
    /// prevent, so each position is a row rather than one case standing for
    /// all three.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("return", "let n = 1;\n  return n;")]
    [InlineData("argument", "let n = 1;\n  return Id(n);")]
    [InlineData("shape-field", "let n = 1;\n  let b = Box { N: n };\n  return b.N;")]
    [InlineData("let-chain", "let a = 1;\n  let b = a;\n  return b;")]
    [InlineData("annotated", "let n: Int32 = 4;\n  return n - 3;")]
    [InlineData("negated", "let n = -2147483647;\n  return n - n + 1;")]
    [InlineData("computed", "let n = 2 * 3 - 5;\n  return n;")]
    public void ALetBoundWholeNumber_TakesTheTypeTheEmitterGivesIt(string id, string body)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.LetBoundConstant

            shape Box {
              N: Int32
            }

            pure Id(x: Int32): Int32
              verify "identity" {
                (1) == 1
              }
            {
              return x;
            }

            pure Op(): Int32
              verify "one" {
                () == 1
              }
            {
              {{body}}
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"The `{id}` row is '{outcome.Render()}'. An unannotated `let` lowers to `var`, so a "
            + "whole-number constant binding is a C# `int` — TRULIC2115 must ask what the emitter "
            + "answers, not what let-inference does.\n" + outcome.Detail);
    }

    /// <summary>
    /// What following a <c>let</c> must NOT cost. Each row is a refusal that
    /// survives the indirection: an annotated <c>let</c> IS a declaration and
    /// the emitter honours it, a non-constant initializer keeps the type the
    /// binder reads, and a constant the host's own <c>int</c> cannot hold is
    /// not one.
    /// </summary>
    [Theory]
    [InlineData("annotated-integer", "Int32", "let n: Integer = 1; return n;")]
    [InlineData("zone-inventing", "Instant", "let x = d; return x;")]
    [InlineData("wider-than-int32", "Int32", "let n = 3000000000; return n;")]
    [InlineData("int-min-is-64-bit", "Int32", "let n = -2147483648; return n;")]
    [InlineData("text", "Int32", "let s = \"abc\"; return s;")]
    public void ALetDoesNotWalkAroundTheRule(string id, string returnType, string body)
    {
        var codes = Codes($$"""
            module Test.LetBoundResidual
            pure Op(d: DateTime): {{returnType}} { {{body}} }
            """);

        Assert.True(
            codes.Contains(DiagnosticCodes.ScalarSlotTypeMismatch, StringComparer.Ordinal),
            $"Row '{id}' drew [{string.Join(", ", codes)}] and not TRULIC2115. Following a `let` "
            + "may only reach the one form whose emitted type differs from the binder's.");
    }

    /// <summary>
    /// A comparison, a logical connective and <c>!</c> are <c>Boolean</c> for
    /// every operand type, so their type is a DETERMINATION and this rule
    /// judges them. The decline beside them covers only the operators whose
    /// type is a widening guess — see
    /// <see cref="AnArithmeticValue_IsNotJudgedHere"/>, whose reason is stated
    /// for <c>+ - *</c> and never held for these.
    /// </summary>
    [Theory]
    [InlineData("less-than", "a: Integer, b: Integer", "a < b")]
    [InlineData("negation", "f: Boolean", "!f")]
    [InlineData("conjunction", "f: Boolean, g: Boolean", "f && g")]
    public void AComparisonOrLogicalValue_IsJudgedHere(string id, string parameters, string body)
    {
        var codes = Codes($$"""
            module Test.BooleanSlot
            pure Op({{parameters}}): Date { return {{body}}; }
            """);

        Assert.True(
            codes.Contains(DiagnosticCodes.ScalarSlotTypeMismatch, StringComparer.Ordinal),
            $"Row '{id}' drew [{string.Join(", ", codes)}] and not TRULIC2115 at a `Date` slot. "
            + "The arithmetic decline must not reach an operator whose result type is known for "
            + "every operand.");
    }

    private static string SampleTextFor(string type) => type switch
    {
        "Date" => "\"2026-01-20\"",
        "Time" => "\"12:00:00\"",
        "Uuid" => "\"11111111-1111-1111-1111-111111111111\"",
        "Instant" => "\"2026-01-20T12:00:00Z\"",
        "Duration" => "\"P180D\"",
        _ => "\"abc\"",
    };

    // -------------------------------------------------------------------------
    // Silence.
    // -------------------------------------------------------------------------

    /// <summary>
    /// The shapes this rule must never reach: a name with no ABI row, a refined
    /// alias over a governed name, a generic slot, a collection element and a
    /// union payload. Each declines because one side is not a governed scalar,
    /// and each is a program that must stay legal.
    /// </summary>
    [Theory]
    [InlineData("alias-to-base", """
        module Test.Silence
        type Quantity: Integer
        pure Op(q: Quantity): Integer
          verify "identity" {
            (1) == 1
          }
        { return q; }
        """)]
    [InlineData("base-to-alias", """
        module Test.Silence
        type Quantity: Integer
        pure Op(n: Integer): Quantity
          verify "identity" {
            (1) == 1
          }
        { return n; }
        """)]
    [InlineData("generic-slot", """
        module Test.Silence
        shape Box<T> {
          Item: T
        }
        pure Op(n: Integer): Box<Integer>
          verify "boxed" {
            (1) == Box<Integer> { Item: 1 }
          }
        { return Box<Integer> { Item: n }; }
        """)]
    [InlineData("collection-element", """
        module Test.Silence
        pure Op(xs: List<Integer>): List<Integer>
          verify "identity" {
            ([1]) == [1]
          }
        { return xs; }
        """)]
    [InlineData("union-payload", """
        module Test.Silence
        union Status {
          Ready(Count: Integer)
          Idle
        }
        pure Op(n: Integer): Status
          verify "ready" {
            (1) == Status.Ready(1)
          }
        { return Status.Ready(n); }
        """)]
    [InlineData("option-slot", """
        module Test.Silence
        pure Op(n: Integer): Option<Integer>
          verify "some" {
            (1) == Some(1)
          }
        { return Some(n); }
        """)]
    public void TheRuleDeclinesWhereItCannotDetermine(string id, string source)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", source)]);

        Assert.True(outcome.Render() == "clean",
            $"Silence row '{id}' is '{outcome.Render()}'. This rule answers only where BOTH "
            + "sides ARE a governed built-in scalar; anything else must decline, and the program "
            + "must still emit-compile.\n" + outcome.Detail);
    }

    /// <summary>
    /// The second measured over-fire: an ARITHMETIC value. The binder's answer
    /// for one is a widening GUESS, not a declared type — with one operand
    /// untypeable, <c>ResolveDeclaredType</c> falls back to
    /// <c>leftBase ?? rightBase</c>. So an instant shifted by a window, where
    /// the instant arrives through an if-expression the binder does not type,
    /// answers <c>Duration</c>; an <c>Instant</c> return would be refused on a
    /// program that is correct and discharges.
    /// <para>
    /// Caught by <c>TemporalDomainTests</c>' if-fed shift row, which is a
    /// PROOF that discharges. Pinned here so the decline is a rule with a test
    /// rather than a line in a commit message.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Instant", "at: Instant, other: Instant, a: Instant, b: Instant",
        "(if (a <= b) { at } else { other }) + (b - a)")]
    [InlineData("Instant", "at: Instant, b: Instant, a: Instant", "at + (b - a)")]
    [InlineData("Integer", "n: Integer, m: Integer", "n + m")]
    public void AnArithmeticValue_IsNotJudgedHere(
        string returnType, string parameters, string body)
    {
        var codes = Codes($$"""
            module Test.ArithmeticSlot
            pure Op({{parameters}}): {{returnType}} { return {{body}}; }
            """);

        Assert.True(
            !codes.Contains(DiagnosticCodes.ScalarSlotTypeMismatch, StringComparer.Ordinal),
            $"`{body}` at a `{returnType}` slot drew TRULIC2115. The binder's type for an "
            + "arithmetic expression is a widening guess, so this rule must decline on one.");
    }

    /// <summary>
    /// The over-fire the corpus caught, and the residual that avoiding it
    /// leaves. An ALIAS-typed slot is not checked, so a `Sku` (a `String`) in a
    /// `Quantity` (an `Integer`) slot still reaches the host.
    /// <para>
    /// The rule cannot unfold an alias to decide. <c>ResolveBaseTypeName</c>
    /// answers in the CONSUMING module's scope, and a chain whose intermediate
    /// link is shadowed by an unrelated same-named alias there resolves to the
    /// wrong primitive — <c>probes/602-alias-chain-intermediate-collision</c>
    /// is a legal program where it answers `Integer` for a `Boolean` field, and
    /// the first cut of this rule refused it. A wrong answer is worse than no
    /// answer for a refusal nothing can suppress, so the rule declines and this
    /// row records what that costs.
    /// </para>
    /// <para>
    /// Asserted as the HOST error, so the day the alias question is settled
    /// this fails and asks to be moved into the refusing theory rather than
    /// sitting here as a stale carve-out.
    /// </para>
    /// </summary>
    [Fact]
    public void AnAliasTypedSlot_IsNotCheckedAndSaysSo()
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", """
            module Test.AliasSlot

            type Sku: String
            type Quantity: Integer

            pure Op(s: Sku): Quantity
              verify "the slot, not the value" {
                ("abc") == 1
              }
            {
              return s;
            }
            """)]);

        Assert.True(outcome.Render() == "invariant-violation [CS0029]",
            $"An alias-typed slot is '{outcome.Render()}'. If TRULIC2115 now reaches it, the "
            + "alias question was settled and this row belongs with the refusals.\n"
            + outcome.Detail);
    }

    /// <summary>
    /// The whole accepted relation, run end to end at one position. Every pair
    /// the owner accepts must analyse clean AND emit-compile — an accepted pair
    /// that does not compile would mean the rule permits what the host refuses,
    /// which is the failure a message-only change would hide.
    /// </summary>
    [Fact]
    public void EveryAcceptedPair_EmitCompiles()
    {
        var broken = new List<string>();
        foreach (var (value, slot) in ScalarSlotFit.AcceptedPairs())
        {
            var outcome = InvariantClassifier.ClassifySources(
                OperandTypeGrid.Build("callee-return", value, slot, "call"));
            if (outcome.Render() != "clean")
                broken.Add($"{value} -> {slot} = {outcome.Render()}");
        }

        Assert.True(broken.Count == 0,
            "Pair(s) the fit owner accepts that do not compile:\n  "
            + string.Join("\n  ", broken));
    }

    /// <summary>
    /// THE crossing between the written slot table and the production owner —
    /// one test, so a divergence fails loudly here rather than silently
    /// everywhere. Every other slot assertion in the suite reads the written
    /// table for its expected side, which is what lets a mutation of
    /// <see cref="ScalarSlotFit.Accepts"/> move one side of a comparison and
    /// not both.
    /// <para>
    /// Sixteen governed names give 16 identity pairs; the numeric widenings add
    /// <c>Int32</c> to three wider slots, <c>Int64</c> and <c>Integer</c> to
    /// each other and to <c>Decimal</c>. That is 16 + 3 + 2 + 2 = 23.
    /// </para>
    /// </summary>
    [Fact]
    public void TheWrittenSlotTable_IsExactlyWhatTheFitOwnerAccepts()
    {
        var owner = ScalarSlotFit.AcceptedPairs()
            .Select(p => $"{p.Value}|{p.Slot}")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        var written = OperandTypeGrid.SlotAcceptsByTheLanguage
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(23, written.Count);
        Assert.Equal(written, owner);
        Assert.DoesNotContain("DateTime|Instant", written);
        Assert.DoesNotContain("Instant|DateTime", written);
        Assert.DoesNotContain("Integer|Int32", written);
        Assert.DoesNotContain("Decimal|Integer", written);
    }

    /// <summary>
    /// The written equality table and the production owner agree. Crossed in
    /// one test, so a divergence fails loudly here rather than silently across
    /// the row-operator cells — every one of which reads
    /// <see cref="OperandTypeGrid.EqualityAcceptsByTheLanguage"/> for its
    /// expected side.
    /// <para>
    /// Sixteen governed names give sixteen identity pairs and nothing else:
    /// §3.1's numeric widenings are a SLOT rule, so the seven rows that
    /// separate this table from <see cref="OperandTypeGrid.SlotAcceptsByTheLanguage"/>
    /// are exactly the pairs equality refuses.
    /// </para>
    /// </summary>
    [Fact]
    public void TheWrittenEqualityTable_IsExactlyWhatTheFitOwnerAccepts()
    {
        var owner = ScalarSlotFit.EqualityAcceptedPairs()
            .Select(p => $"{p.Left}|{p.Right}")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        var written = OperandTypeGrid.EqualityAcceptsByTheLanguage
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(16, written.Count);
        Assert.Equal(written, owner);
        Assert.DoesNotContain("Integer|Int64", written);
        Assert.DoesNotContain("Integer|Decimal", written);
        Assert.DoesNotContain("Int32|Integer", written);
        Assert.Equal(
            7,
            OperandTypeGrid.SlotAcceptsByTheLanguage.Count
                - OperandTypeGrid.EqualityAcceptsByTheLanguage.Count);
    }

    /// <summary>
    /// Every name the grid crosses at an equality site is one the rule GOVERNS,
    /// which is what lets <c>OperandTypeGridTests.RowOperator</c> read a pair
    /// the written table omits as a refusal rather than a decline. A name that
    /// reached the axis without an ABI row would make that reading wrong.
    /// <para>
    /// The expected side is WRITTEN DOWN. <c>ScalarSlotFit.GovernedNames</c>
    /// and <c>OperandTypeGrid.Names</c> are both
    /// <c>CommonEmitter.HostMappedScalarNames</c>, so asserting one against the
    /// other compares a set with itself and cannot fail on the drift this test
    /// names.
    /// </para>
    /// </summary>
    [Fact]
    public void TheEqualityAxis_IsExactlyTheGovernedVocabulary()
    {
        string[] governed =
        [
            "Boolean", "Bytes", "CalendarDuration", "Date", "DateTime", "DayOfWeek",
            "Decimal", "Duration", "Instant", "Int32", "Int64", "Integer",
            "String", "Time", "Uuid", "Zone",
        ];

        Assert.Equal(
            governed,
            ScalarSlotFit.GovernedNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(
            governed,
            OperandTypeGrid.Names.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The article a governed name takes, written down. The rule under test is
    /// what computes these, so a test that recomputed it would agree with any
    /// rule at all — including the constant "a" that leaves the rest of this
    /// suite green. <c>Uuid</c> is the row that earns the table: vowel-initial
    /// in spelling, read letter by letter, so "a Uuid".
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> ArticleByName =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Boolean"] = "a",
            ["Bytes"] = "a",
            ["CalendarDuration"] = "a",
            ["Date"] = "a",
            ["DateTime"] = "a",
            ["DayOfWeek"] = "a",
            ["Decimal"] = "a",
            ["Duration"] = "a",
            ["Instant"] = "an",
            ["Int32"] = "an",
            ["Int64"] = "an",
            ["Integer"] = "an",
            ["String"] = "a",
            ["Time"] = "a",
            ["Uuid"] = "a",
            ["Zone"] = "a",
        };

    /// <summary>
    /// The written table covers exactly the governed names, so a name added to
    /// the vocabulary has to be given an article rather than defaulting to one.
    /// </summary>
    [Fact]
    public void TheWrittenArticles_CoverExactlyTheGovernedNames()
    {
        Assert.Equal(
            OperandTypeGrid.Names.OrderBy(n => n, StringComparer.Ordinal).ToList(),
            ArticleByName.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// EVERY article the remedy prints before a type name, over every pair it
    /// answers for, agrees with the table — and every name in the table is
    /// reached, so a branch that stops printing one fails here rather than
    /// going quiet.
    /// </summary>
    [Fact]
    public void EveryArticleTheRemedyPrints_MatchesTheOneItsNameTakes()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var value in OperandTypeGrid.Names)
        foreach (var slot in OperandTypeGrid.Names)
        {
            AssertArticles(ScalarSlotFit.Remedy(value, slot), $"`{value}`/`{slot}`", seen);
        }

        Assert.Equal(
            ArticleByName.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
            seen.OrderBy(n => n, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// <see cref="RegexOptions.IgnoreCase"/> because a remedy spliced at the
    /// START of a sentence is capitalised, and a case-sensitive pattern reads
    /// "An `Int32`" as no article at all. Every
    /// <see cref="ScalarSlotFit.DescribeCapitalised"/> call site was invisible
    /// to this gate until it was.
    /// </summary>
    private static readonly Regex ArticleIntroducingAName =
        new Regex(@"\b(an?) `([A-Za-z0-9]+)`", RegexOptions.IgnoreCase);

    /// <summary>
    /// Every article <paramref name="text"/> puts before a governed type name
    /// agrees with <see cref="ArticleByName"/>. A backticked word that is not
    /// a governed name passes through — the prose also spells language
    /// keywords that way ("a `let` takes an annotation").
    /// </summary>
    private static void AssertArticles(string text, string where, HashSet<string> seen)
    {
        foreach (Match match in ArticleIntroducingAName.Matches(text))
        {
            var (article, name) = (match.Groups[1].Value, match.Groups[2].Value);
            if (!ArticleByName.TryGetValue(name, out var want)) continue;

            // The NAME is matched exactly — type names are case-sensitive — but
            // the article is compared loosely, because the same article is
            // correct capitalised or not depending on where the prose splices it.
            Assert.True(
                string.Equals(article, want, StringComparison.OrdinalIgnoreCase),
                $"{where}: `{name}` takes \"{want}\", printed \"{article}\".\n{text}");
            seen.Add(name);
        }
    }

    /// <summary>
    /// The same rule over WHOLE RENDERED DIAGNOSTICS rather than the remedy
    /// fragment, across every rule that names a governed type in prose.
    /// <c>TRULIC2115</c> builds one sentence from a lead-in and
    /// <see cref="ScalarSlotFit.Remedy"/>, and a gate reading only the second
    /// cannot see the first disagree with it inside the same sentence.
    /// <para>
    /// The temporal rules are swept too: they render the same names through
    /// their own prose, so a gate over one rule leaves the rest free to print
    /// a different article for the same name.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryArticleADiagnosticRenders_MatchesTheOneItsNameTakes()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
        {
            foreach (var body in new[]
                     {
                         $"pure Slot(v: {left}): {right} {{ return v; }}",
                         $"pure Add(l: {left}, r: {right}): {left} {{ return l + r; }}",
                         $"pure Eq(l: {left}, r: {right}): Boolean {{ return l == r; }}",
                         $"pure Shift(l: {left}, r: {right}): {left} {{ return l.plus(r); }}",
                     })
            {
                foreach (var d in Diagnostics($"module Test.Art\n{body}\n"))
                    AssertArticles(d.Message, $"`{left}`/`{right}`: {d.Code}", seen);
            }
        }

        // Not vacuous: a change that stops these rules rendering would
        // otherwise leave an empty loop passing.
        Assert.Equal(
            ArticleByName.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
            seen.OrderBy(n => n, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// The rule DECLINES for a name outside the built-in vocabulary, and the
    /// prose then takes its article from "value" rather than guessing one.
    /// The article follows the first SOUND, and spelling does not determine
    /// sound: <c>Uuid</c> begins "you" and <c>Umbrella</c> does not, while
    /// <c>User</c> and <c>Euro</c> disagree with their own first letters. The
    /// user-defined name set is open, so no rule over letters is right for all
    /// of it and the answer is declined rather than guessed.
    /// </summary>
    [Theory]
    [InlineData("User")]
    [InlineData("Umbrella")]
    [InlineData("URL")]
    [InlineData("Euro")]
    [InlineData("Order")]
    [InlineData("T")]
    public void AnUngovernedName_TakesNoGuessedArticle(string name)
    {
        Assert.Null(ScalarSlotFit.ArticleFor(name));
        Assert.Equal($"a value of type `{name}`", ScalarSlotFit.Describe(name));
    }

    /// <summary>
    /// Every governed name IS described with its article, so the decline above
    /// cannot be reached by the vocabulary going quiet.
    /// </summary>
    [Fact]
    public void EveryGovernedName_IsDescribedWithItsArticle()
    {
        foreach (var name in OperandTypeGrid.Names)
        {
            var article = ScalarSlotFit.ArticleFor(name);
            Assert.True(article is not null, $"`{name}` is governed and has no article.");
            Assert.Equal($"{article} `{name}`", ScalarSlotFit.Describe(name));
            Assert.Equal(ArticleByName[name], article);
        }
    }

    /// <summary>
    /// <see cref="ScalarSlotFit.ArticleFor"/> says it is the single owner of
    /// the article a governed name takes. This is what makes that structural
    /// rather than asserted: no other method in the compiler may PRODUCE both
    /// articles.
    /// <para>
    /// It keys on PRODUCING both words, because that is what an article rule
    /// is, whatever it is called and however it decides — a vowel string, a
    /// <c>char[]</c>, a <c>switch</c>, a lookup. Anything narrower (the
    /// method's name, a set of vowel-string spellings) is a denylist, and one
    /// is walked past by the next spelling someone reaches for.
    /// </para>
    /// <para>
    /// BEST EFFORT, and the limits are real: a copy that BUILDS <c>"an"</c>
    /// rather than loading it (<c>"a" + "n"</c> compiles to a concat over
    /// three literals and is invisible here), and any assembly but the
    /// compiler's. It also fires on a method that merely mentions both words —
    /// loud and easy to read, which is the safe direction for a best-effort
    /// check. What actually holds the line is
    /// <see cref="EveryArticleADiagnosticRenders_MatchesTheOneItsNameTakes"/>,
    /// which reads the rendered diagnostics and does not care how a wrong
    /// article was arrived at.
    /// </para>
    /// </summary>
    [Fact]
    public void TheArticleRule_HasNoPrivateCopies()
    {
        var copies = new List<string>();

        foreach (var type in typeof(ScalarSlotFit).Assembly.GetTypes())
        {
            foreach (var method in type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
                | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var body = method.GetMethodBody();
                if (body is null) continue;
                var il = body.GetILAsByteArray();
                if (il is null) continue;

                // The owner itself is the one exemption, and it is exempted by
                // NAME rather than by containing type: a second copy added
                // beside it, on the very type that claims to own the answer,
                // is the copy this is most likely to be walked past by.
                if (type == typeof(ScalarSlotFit) && method.Name == nameof(ScalarSlotFit.ArticleFor))
                    continue;

                var literals = new HashSet<string>(
                    StringLiteralsIn(il, method.Module), StringComparer.Ordinal);
                if (literals.Contains("a") && literals.Contains("an"))
                    copies.Add($"{type.Name}.{method.Name}");
            }
        }

        Assert.True(copies.Count == 0,
            "The article a governed name takes has one owner, `ScalarSlotFit.ArticleFor`. "
            + "These choose between `a` and `an` themselves: " + string.Join(", ", copies)
            + ".");
    }

    /// <summary>
    /// The string literals a method loads, read out of its IL. `ldstr` is a
    /// one-byte opcode followed by a metadata token; anything that does not
    /// resolve is skipped rather than guessed at.
    /// </summary>
    private static IEnumerable<string> StringLiteralsIn(byte[] il, Module module)
    {
        const byte Ldstr = 0x72;
        for (var i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] != Ldstr) continue;
            var token = BitConverter.ToInt32(il, i + 1);
            string? value = null;
            try { value = module.ResolveString(token); }
            catch (ArgumentException) { }
            if (value is not null) yield return value;
        }
    }

    /// <summary>
    /// No refusal at an EQUALITY names a slot, and none claims a containment
    /// the rule's own widths contradict. Both were true of the slot remedy
    /// spliced here: `Int32 == Int64` read "an `Int32` holds values an
    /// `Int64` cannot", which is backwards, and offered "or widen the slot"
    /// at a site that has no slot. The code is not overridable, so a remedy
    /// false of the program it refuses is worse than none.
    /// <para>
    /// Read off the RENDERED diagnostic over every refused pair, not off the
    /// helper: the defect was the analyzer splicing the wrong helper, which a
    /// gate that calls the right one directly cannot see. Every pair rather
    /// than a sample, because the false sentences were exactly the pairs a
    /// slot ACCEPTS — the ones nothing in the slot suite ever asks about.
    /// </para>
    /// </summary>
    [Fact]
    public void NoEqualityRefusal_NamesASlot_OrReversesAWidening()
    {
        var seen = 0;

        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
        {
            if (ScalarSlotFit.EqualityAccepts(left, right)) continue;

            foreach (var d in Diagnostics($$"""
                module Test.Eq
                pure F(a: {{left}}, b: {{right}}): Boolean { return a == b; }
                """))
            {
                if (d.Code != DiagnosticCodes.MismatchedScalarEquality) continue;
                seen++;

                Assert.True(
                    d.Message.IndexOf("slot", StringComparison.OrdinalIgnoreCase) < 0
                    || d.Message.Contains("not at an equality", StringComparison.Ordinal),
                    $"`{left} == {right}`: an equality site has no slot to name.\n{d.Message}");

                // "X holds values Y cannot" is a claim about width. It is false
                // whenever X in fact fits a Y slot, which every widening does.
                Assert.True(
                    !d.Message.Contains("holds values", StringComparison.Ordinal)
                    || !ScalarSlotFit.Accepts(left, right),
                    $"`{left} == {right}`: `{left}` fits a `{right}` slot, so it does not "
                    + $"hold values a `{right}` cannot.\n{d.Message}");
            }
        }

        // Not vacuous: a rule change that stops the refusal rendering would
        // otherwise leave an empty loop passing.
        Assert.True(seen > 100, $"Only {seen} refusals rendered; the sweep found nothing to read.");
    }

    /// <summary>
    /// The refusal is one sentence after another, so the remedy starts with a
    /// capital. Nothing else pins any part of a rendered `TRULIC2116`.
    /// </summary>
    [Fact]
    public void TheEqualityRefusal_StartsItsRemedyWithACapital()
    {
        var message = Assert.Single(
            Diagnostics("""
                module Test.Eq
                pure F(a: Date, b: Instant): Boolean { return a == b; }
                """),
            d => d.Code == DiagnosticCodes.MismatchedScalarEquality)
            .Message;

        var remedy = message[(message.IndexOf("defines. ", StringComparison.Ordinal) + 9)..];
        Assert.True(char.IsUpper(remedy[0]),
            $"The remedy follows a full stop, so it begins a sentence.\n{message}");
    }

    /// <summary>
    /// The written guardable-divisor set and the numeric owner agree. Both grids
    /// read the written set — <c>OperandTypeGridTests.GuardableDivisors</c> for
    /// which cells carry a guard, the temporal grid for which ones still draw
    /// TRULIC2053 — so this is the one place the two can be seen to diverge.
    /// </summary>
    [Fact]
    public void TheWrittenGuardableDivisors_AreExactlyTheNumericScalars()
    {
        Assert.Equal(
            OperandTypeGrid.GuardableDivisorsByTheLanguage
                .OrderBy(n => n, StringComparer.Ordinal).ToList(),
            OperandTypeGrid.Names.Where(ScalarSlotFit.IsNumeric)
                .OrderBy(n => n, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// The numeric-scalar set has ONE owner, <see cref="ScalarSlotFit"/>, and
    /// the two questions asked of it are different questions: which names have
    /// a WIDTH, and which slots a whole-number constant TARGET-TYPES to. They
    /// coincide, and a name added to one and not the other is the drift this
    /// crossing catches — in one place rather than pair by pair.
    /// </summary>
    [Fact]
    public void TheNumericScalars_AreExactlyTheSlotsAConstantTargetTypesTo()
    {
        var numeric = OperandTypeGrid.Names
            .Where(ScalarSlotFit.IsNumeric)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["Decimal", "Int32", "Int64", "Integer"], numeric);
        Assert.Equal(
            numeric,
            OperandTypeGrid.Names.Where(n => OperandTypeGrid.ConstantTargetTypes("Integer", n))
                .OrderBy(n => n, StringComparer.Ordinal).ToList());
    }

    private static IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Diagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string[] Codes(string source) =>
        Diagnostics(source)
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
}
