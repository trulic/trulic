using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A component path whose head is CAPITALISED (#795, ADR-0029).
/// <para>
/// The parser branches on the head's casing, not on what it denotes:
/// <c>local.Date.Day</c> is a member-access chain, and <c>At.Date.Day</c> —
/// where <c>At</c> is a shape field — is ONE node holding three segments. A
/// reader that handled only the first spelling lowered the second verbatim,
/// and the emitted C# read a host member with a different type.
/// </para>
/// <para>
/// A field name is capitalised by convention, so this is the ordinary
/// spelling inside a <c>check</c> clause rather than an edge case.
/// </para>
/// </summary>
public class CapitalisedComponentPathTests
{
    private const BindingFlags Statics = BindingFlags.Public | BindingFlags.Static;

    private const string Fixture = """
        module Test.Capitalised

        /// A booking whose label must land on the first day of a month.
        shape Booking {
          Label: LocalDateTime

          check Label.Date.Day == 1
            rejects BookingError.NotAMonthStart

          example MonthStart {
            Label: "2026-02-01T09:30:00"
          }
        }

        error BookingError {
          NotAMonthStart
        }

        /// The same path in a function body, over a parameter.
        pure DayOf(Label: LocalDateTime): Integer
          verify "the first day of February" {
            (LocalDateTime("2026-02-01T09:30:00")) == 1
          }
        {
          return Label.Date.Day;
        }

        /// The component's TYPE, not only its value. A host `System.DateTime`
        /// carries a `.Date` of its own, and that one is another
        /// `System.DateTime` rather than a `Date`.
        pure LabelDate(Label: LocalDateTime): Date
          verify "the calendar day of a label" {
            (LocalDateTime("2026-02-01T09:30:00")) == Date("2026-02-01")
          }
        {
          return Label.Date;
        }

        /// The host spells this one `TimeOfDay`, so a verbatim lowering names
        /// a member that does not exist.
        pure LabelTime(Label: LocalDateTime): Time
          verify "the time of day of a label" {
            (LocalDateTime("2026-02-01T09:30:00")) == Time("09:30:00")
          }
        {
          return Label.Time;
        }

        /// The host reads a weekday as its own enumeration.
        pure LabelWeekday(Label: LocalDateTime): DayOfWeek
          verify "the first of February 2026 is a Sunday" {
            (LocalDateTime("2026-02-01T09:30:00")) == DayOfWeek.Sunday
          }
        {
          return Label.Date.DayOfWeek;
        }
        """;

    [Fact]
    public void ACapitalisedHead_LowersItsComponentsThroughTheSameTable()
    {
        var module = TrulicParser.Parse(Fixture);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"  {d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis reported errors:\n" + string.Join("\n", errors));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Capitalised_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(
            result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                "\n",
                result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        // Compiling is not enough. `.Date` on a host `System.DateTime` gives
        // another `System.DateTime`, so the verbatim lowering compiled AND read
        // the wrong projection — the #739 shape. Execute instead.
        var assembly = Assembly.Load(stream.ToArray());
        var functions = assembly.GetType("Test.Capitalised.CapitalisedFunctions")!;
        var dayOf = functions.GetMethod("DayOf", Statics)!;

        var label = new System.DateTime(2026, 2, 1, 9, 30, 0, DateTimeKind.Unspecified);

        Assert.Equal(1L, dayOf.Invoke(null, [label]));
        Assert.Equal(
            29L,
            dayOf.Invoke(null, [new System.DateTime(2028, 2, 29, 9, 30, 0, DateTimeKind.Unspecified)]));
        Assert.Equal(
            new DateOnly(2026, 2, 1),
            functions.GetMethod("LabelDate", Statics)!.Invoke(null, [label]));
        Assert.Equal(
            new TimeOnly(9, 30),
            functions.GetMethod("LabelTime", Statics)!.Invoke(null, [label]));
        Assert.Equal(
            Trulic.Runtime.DayOfWeek.Sunday,
            functions.GetMethod("LabelWeekday", Statics)!.Invoke(null, [label]));
    }
}
