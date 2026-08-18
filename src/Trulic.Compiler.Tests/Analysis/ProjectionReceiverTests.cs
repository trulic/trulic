using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// `.in(zone)` crossed against every receiver the built-in vocabulary offers
/// (#795, ADR-0029).
/// <para>
/// The receiver is the discriminator the projection keys on, so it is an axis
/// rather than a sample. The axis is DERIVED from
/// <c>SymbolTable.AllBuiltInTypeNames</c>, so a scalar added later crosses this
/// rule with no edit here. Exactly one receiver is clean, and the count is
/// asserted — an existence check would pass with a second receiver wrongly let
/// through.
/// </para>
/// </summary>
public class ProjectionReceiverTests
{
    /// <summary>
    /// Every built-in name, with a value spelling for the ones a
    /// <c>verify</c> row could build. The projection is refused on its
    /// RECEIVER's declared type, so a spelling is not needed — a parameter of
    /// that type is enough, and a generic name takes an argument.
    /// </summary>
    private static string ParameterType(string name) => name switch
    {
        "List" or "Option" => name + "<Integer>",
        "Map" or "Result" => name + "<String, Integer>",
        _ => name,
    };

    public static TheoryData<string> Receivers()
    {
        var data = new TheoryData<string>();
        foreach (var name in Axis()) data.Add(name);
        return data;
    }

    private static string[] Axis() =>
        SymbolTable.AllBuiltInTypeNames(includeErrorTypes: false)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    [Theory]
    [MemberData(nameof(Receivers))]
    public void OnlyAnInstantAcceptsTheProjection(string receiver)
    {
        var reported = Refusals(receiver);

        if (receiver == "Instant")
        {
            Assert.Empty(reported);
            return;
        }

        var refusal = Assert.Single(reported);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        // The message names the offending receiver AND the type it turned out
        // to be, so an author can see which half is wrong.
        Assert.Contains("subject", refusal.Message, StringComparison.Ordinal);
        Assert.Contains($"`{receiver}`", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(4, refusal.Location.Line);
        Assert.True(refusal.Location.Column > 0, "the column is not populated");
    }

    /// <summary>
    /// The full mapping, with counts. One receiver is clean and every other one
    /// is refused, so a rule that let a second receiver through fails here even
    /// though each single cell above would still pass.
    /// </summary>
    [Fact]
    public void TheWholeVocabularyMapsToTwoOutcomes()
    {
        var axis = Axis();
        Assert.NotEmpty(axis);

        var clean = axis.Where(n => Refusals(n).Count == 0).ToArray();
        var refused = axis.Where(n => Refusals(n).Count == 1).ToArray();

        Assert.Equal(["Instant"], clean);
        Assert.Equal(axis.Length - 1, refused.Length);
    }

    /// <summary>
    /// An UNRESOLVABLE receiver is not refused. Declining only un-types, while
    /// refusing states a fault that may not be there.
    /// </summary>
    [Fact]
    public void AnUntypeableReceiver_IsNotRefused()
    {
        var module = TrulicParser.Parse(
            "module Test.Projection\n"
            + "pure Unknown(zone: Zone): Boolean {\n"
            + "  return Missing.Value.in(zone).Date.Day > 0;\n"
            + "}");

        Assert.Empty(TemporalMemberAnalyzer.Analyze(module, [module]));
    }

    private static List<Diagnostic> Refusals(string receiver)
    {
        var module = TrulicParser.Parse(
            "module Test.Projection\n"
            + $"pure Project(subject: {ParameterType(receiver)}, zone: Zone): Boolean\n"
            + "{\n"
            + "  return subject.in(zone).Date.Day > 0;\n"
            + "}");

        return TemporalMemberAnalyzer.Analyze(module, [module])
            .Where(d => d.Code == DiagnosticCodes.ProjectionReceiverIsNotAnInstant)
            .ToList();
    }
}
