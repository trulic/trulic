using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Every call-spelled time member crossed against every receiver the built-in
/// vocabulary offers (#795, ADR-0029).
/// <para>
/// The receiver is the discriminator the projection keys on, so it is an axis
/// rather than a sample. BOTH axes are DERIVED: the receivers from
/// <c>SymbolTable.AllBuiltInTypeNames</c>, the members from
/// <c>TemporalMembers.All</c>. A scalar or a member added later crosses this
/// rule with no edit here. The clean receivers for a member NAME are the ones
/// the table gives it — one for <c>.in</c>, two for <c>.plus</c> since #798 —
/// and the count is asserted, because an existence check would pass with a
/// third receiver wrongly let through.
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

    public static TheoryData<string, string> Receivers()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in CallSpelled().Select(m => m.Name).Distinct(StringComparer.Ordinal))
            foreach (var receiver in Axis())
                data.Add(name, receiver);
        return data;
    }

    private static string[] Axis() =>
        SymbolTable.AllBuiltInTypeNames(includeErrorTypes: false)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    // A zero-argument component is an ordinary member access, so only the
    // call-spelled rows carry a receiver refusal to cross.
    private static TemporalMembers.Member[] CallSpelled() =>
        TemporalMembers.All
            .Where(m => m.Arity > 0)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// A row to build the fixture from. A name the table gives two receivers —
    /// <c>.plus</c> on a <c>Date</c> and on a <c>LocalDateTime</c> — supplies one
    /// argument type and one result, and the receiver is what this class
    /// varies. Which of the two rows it is does not change the refusal, and
    /// <see cref="TheWholeVocabularyMapsToTwoOutcomes"/> asserts BOTH are
    /// clean.
    /// </summary>
    private static TemporalMembers.Member MemberNamed(string name) =>
        CallSpelled().First(m => m.Name == name);

    /// <summary>
    /// The receivers the table gives this member name, which is the clean set
    /// the refusal must leave alone.
    /// <para>
    /// BOTH SIDES OF THE CELLS BELOW NOW READ THE TABLE, so a receiver dropped
    /// from it would shrink the expected set and the actual set together. The
    /// compensating control is
    /// <c>TemporalMemberTableTests.TheExpectations_CoverTheTableExactly</c>,
    /// which holds the table's population from outside; without it this file
    /// asserts a tautology. Plain text rather than a <c>cref</c>, because that
    /// gate lives in the E2E assembly and this project cannot reference it —
    /// <c>CitationIntegrityTests</c> is what keeps the name resolvable.
    /// </para>
    /// </summary>
    private static string[] Carriers(string name) =>
        TemporalMembers.ReceiversCarrying(name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    [Theory]
    [MemberData(nameof(Receivers))]
    public void OnlyTheMembersOwnReceiverAcceptsTheCall(string memberName, string receiver)
    {
        var member = MemberNamed(memberName);
        var reported = Refusals(receiver, member);

        if (Carriers(memberName).Contains(receiver, StringComparer.Ordinal))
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
    /// The full mapping, with counts. The receivers the table gives a member
    /// are clean and every other one is refused, so a rule that let one more
    /// receiver through fails here even though each single cell above would
    /// still pass.
    /// </summary>
    [Theory]
    [MemberData(nameof(Members))]
    public void TheWholeVocabularyMapsToTwoOutcomes(string memberName)
    {
        var member = MemberNamed(memberName);
        var axis = Axis();
        Assert.NotEmpty(axis);

        var clean = axis.Where(n => Refusals(n, member).Count == 0).ToArray();
        var refused = axis.Where(n => Refusals(n, member).Count == 1).ToArray();

        var carriers = Carriers(memberName);
        Assert.Equal(carriers, clean);
        Assert.Equal(axis.Length - carriers.Length, refused.Length);
    }

    public static TheoryData<string> Members()
    {
        var data = new TheoryData<string>();
        foreach (var name in CallSpelled().Select(m => m.Name).Distinct(StringComparer.Ordinal))
            data.Add(name);
        return data;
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

    private static List<Diagnostic> Refusals(string receiver, TemporalMembers.Member member)
    {
        var module = TrulicParser.Parse(
            "module Test.Projection\n"
            + $"pure Project(subject: {ParameterType(receiver)}, arg: {member.Argument}): {member.Result}\n"
            + "{\n"
            + $"  return subject.{member.Name}(arg);\n"
            + "}");

        return TemporalMemberAnalyzer.Analyze(module, [module])
            .Where(d => d.Code == DiagnosticCodes.TemporalMemberReceiver)
            .ToList();
    }
}
