using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What may follow <c>self.</c> inside a transition arrow is a question about
/// the HOST TYPE, and the emitter owns it: a name resolves on a receiver when it
/// is one of the receiver's fields, or a function the emitted form accepts —
/// lowered to <c>F(receiver, …)</c>, or bound through a trait the receiver
/// implements (#658). <c>UfcsRewriter.MembersResolvingOn</c> is that answer, and
/// <c>UndefinedReferenceAnalyzer</c> asks it rather than deciding for itself.
/// <para>
/// <b>Both sides of every cell come from somewhere else.</b> The builder answers
/// one. The other is the SAME member spelled on an ordinary parameter of the
/// host type, in a plain function body, where the arrow's rule does not run at
/// all — so the toolchain's verdict on it is independent of the rule under test.
/// An admitted member must be clean in both; a declined one must be refused in
/// the arrow AND non-clean on the oracle. A builder mutated to admit nothing
/// still fails here, because the oracle does not move with it.
/// </para>
/// <para>
/// KIND is a dimension rather than a footnote: a field is a read and a function
/// is a call, a name can be both, and the two positions are crossed separately.
/// Per ADR-0030 the declined rows are the record of a decline site;
/// <c>probes/994-transition-self-path-names-a-parameter</c> and its siblings
/// carry them into the corpus.
/// </para>
/// <para>
/// <b>What this class does NOT reach.</b> The SPELLINGS are hand-kept. Nothing
/// enumerates the forms a receiver dot can carry, so a form missing from
/// <c>Spellings</c> is one this gate never judges — it would be admitted or
/// refused by whatever the walk happens to do, and no row would move. The
/// derived half is the pair of verdicts, not the set of subjects.
/// </para>
/// <para>
/// One cell's oracle answers for a REASON of its own. A <c>contextual</c>
/// callee cannot be spelled inside the <c>pure</c> oracle at all — the purity
/// rule refuses it before the receiver question is asked — so that row's
/// "non-clean on the oracle" is weaker evidence than the others', and
/// <c>probes/994-transition-self-calls-a-contextual-function</c> carries the
/// decline with its actual reason instead.
/// </para>
/// </summary>
public class SelfReceiverMemberAgreementTests
{
    private const string Declarations = """
        union St {
          Draft
          Cancelled(Reason: String)
        }

        error Bad {
          Nope
        }

        trait Named {
          Note: String
        }

        type OrderAlias: Order

        pure Summarize(o: Order): String
          verify "the host is the first parameter" {
            (Order.Ready) == "n"
          }
        {
          return o.Note;
        }

        pure Annotate(o: Order, suffix: String): String
          verify "the host is the first parameter, and more follow" {
            (Order.Ready, "t") == "nt"
          }
        {
          return o.Note + suffix;
        }

        pure Shout(n: Named): String
          verify "a trait the host implements is the first parameter" {
            (Order.Ready) == "n"
          }
        {
          return n.Note;
        }

        pure Note(o: Order): String
          verify "a function sharing a field's name" {
            (Order.Ready) == "n"
          }
        {
          return o.Note;
        }

        pure ViaAlias(o: OrderAlias): String
          verify "the first parameter is an alias of the host" {
            (Order.Ready) == "a"
          }
        {
          return "a";
        }

        pure Describe(text: String): String
          verify "the first parameter is not the host" {
            ("a") == "a"
          }
        {
          return text;
        }

        contextual Stamped(o: Order): String
          using [Moment]
          verify "a contextual callee takes the host" {
            (Order.Ready) == "n"
          }
        {
          return o.Note;
        }
        """;

    private static string ArrowModule(string arrow, string checks, string updates, string rows) =>
        $$"""
        module Probe.App

        {{Declarations}}

        shape Order : Named {
          Status: St
          Note: String

          example Ready {
            Status: St.Draft
            Note: "n"
          }

          transitions on Status {
            using [Moment]
            Cancel(reason: String) {
              Draft => {{arrow}}
        {{checks}}
        {{updates}}
            }

            verify "the arrow runs" {
        {{rows}}
            }
          }
        }
        """;

    /// <summary>
    /// The independent oracle: the same member spelled on an ordinary parameter
    /// of the host type. No transition, so the arrow's receiver rule never runs,
    /// and the verdict is the toolchain's own.
    /// </summary>
    private static string OracleModule(string spelling) => $$"""
        module Probe.App

        {{Declarations}}

        shape Order : Named {
          Status: St
          Note: String

          example Ready {
            Status: St.Draft
            Note: "n"
          }
        }

        pure Oracle(o: Order, reason: String): String
          verify "the oracle reads the member" {
            (Order.Ready, "r") == "n"
          }
        {
          return {{spelling}};
        }
        """;

    /// <summary>One spelling after the receiver's dot: the member it names, the
    /// KIND the position requires, and the same spelling on a plain parameter.
    /// No verdict is written down — both sides are read.</summary>
    private sealed record Cell(string Member, UfcsRewriter.ReceiverMember Kind, string OnSelf, string OnParameter);

    private static readonly Dictionary<string, Cell> Spellings = new(StringComparer.Ordinal)
    {
        ["a field of the host"] =
            new("Note", UfcsRewriter.ReceiverMember.Field, "self.Note", "o.Note"),
        ["a host-first function"] =
            new("Summarize", UfcsRewriter.ReceiverMember.Function, "self.Summarize()", "o.Summarize()"),
        ["a host-first function with an argument"] =
            new("Annotate", UfcsRewriter.ReceiverMember.Function, "self.Annotate(reason)", "o.Annotate(reason)"),
        ["a function over a trait the host implements"] =
            new("Shout", UfcsRewriter.ReceiverMember.Function, "self.Shout()", "o.Shout()"),
        ["a function sharing a field's name"] =
            new("Note", UfcsRewriter.ReceiverMember.Function, "self.Note()", "o.Note()"),
        ["a contextual host-first function"] =
            new("Stamped", UfcsRewriter.ReceiverMember.Function, "self.Stamped()", "o.Stamped()"),
        ["a first parameter aliased to the host"] =
            new("ViaAlias", UfcsRewriter.ReceiverMember.Function, "self.ViaAlias()", "o.ViaAlias()"),
        ["a function the host does not head"] =
            new("Describe", UfcsRewriter.ReceiverMember.Function, "self.Describe(reason)", "o.Describe(reason)"),
        ["a parameter of the transition"] =
            new("reason", UfcsRewriter.ReceiverMember.Field, "self.reason", "o.reason"),
        ["a capability of the block"] =
            new("Moment", UfcsRewriter.ReceiverMember.Field, "self.Moment", "o.Moment"),
        ["a name that resolves to nothing"] =
            new("Extra", UfcsRewriter.ReceiverMember.Field, "self.Extra", "o.Extra"),
    };

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in Spellings.Keys)
            foreach (var position in new[] { "payload", "check", "with" })
                data.Add(name, position);
        return data;
    }

    /// <summary>The builder's answer, read off the parsed module.</summary>
    private static UfcsRewriter.ReceiverMember Resolved(string member)
    {
        var module = TrulicParser.Parse(ArrowModule("Cancelled(\"x\")", "", "", RowsFor("payload")));
        var host = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Order");
        var members = UfcsRewriter.MembersResolvingOn(
            TypeRef.Simple(host.Name, host.Location),
            host.TraitImpls,
            host.Fields,
            module.Declarations.OfType<FunctionDecl>());
        members.TryGetValue(member, out var kind);
        return kind;
    }

    private static string RowsFor(string position) => position switch
    {
        // A guard needs a happy path and a reachable rejection, and the rejection
        // keys on the transition's parameter so one pair serves every spelling.
        "check" => """
                  Cancel(Order.Ready, "r") is { Status: St.Cancelled }
                  Cancel(Order.Ready, "zz") rejects Bad.Nope
            """,
        _ => """
                  Cancel(Order.Ready, "r") is { Status: St.Cancelled }
            """,
    };

    private static string ArrowCell(string spelling, string position) => position switch
    {
        "payload" => ArrowModule($"Cancelled({spelling})", "", "", RowsFor("payload")),
        "check" => ArrowModule(
            "Cancelled(\"x\")",
            $"""        check reason != "zz" && {spelling} != "zz" rejects Bad.Nope""",
            "",
            RowsFor("check")),
        "with" => ArrowModule(
            "Cancelled(\"x\")", "", $$"""        with { Note: {{spelling}} }""", RowsFor("with")),
        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void TheBuilderAndTheToolchainAgree(string spelling, string position)
    {
        var cell = Spellings[spelling];
        var arrow = InvariantClassifier.ClassifySources(
            [("Cell.trulic", ArrowCell(cell.OnSelf, position))]);
        var refused = arrow.DiagnosticCodes.Contains(DiagnosticCodes.UndefinedSymbol);
        var oracle = InvariantClassifier.ClassifySources(
            [("Oracle.trulic", OracleModule(cell.OnParameter))]);

        if (Resolved(cell.Member).HasFlag(cell.Kind))
        {
            Assert.False(refused,
                $"The builder admits '{cell.Member}' as {cell.Kind}, so `{cell.OnSelf}` must pass "
                + $"the check:\n{arrow.Detail}");
            Assert.Equal("clean", arrow.Status);
            Assert.Equal("clean", oracle.Status);
        }
        else
        {
            Assert.True(refused,
                $"The builder declines '{cell.Member}' as {cell.Kind}, so `{cell.OnSelf}` must "
                + $"draw TRULIC2002:\n{arrow.Status}\n{arrow.Detail}");
            Assert.NotEqual("clean", oracle.Status);
        }
    }

    /// <summary>
    /// The bare receiver is not a member of anything, and the builder is not
    /// asked about it: the host is a value no payload, guard or update slot has
    /// a type for. <c>probes/994-bare-self-as-an-argument</c> records the
    /// argument position it also reaches.
    /// </summary>
    [Theory]
    [InlineData("payload")]
    [InlineData("check")]
    [InlineData("with")]
    public void TheBareReceiver_IsRefused(string position)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", ArrowCell("self", position))]);
        Assert.Contains(DiagnosticCodes.UndefinedSymbol, outcome.DiagnosticCodes);
    }

    /// <summary>
    /// An inner binder that rebinds <c>self</c> takes the receiver back: the
    /// host's table says nothing about a match arm's payload binding, so the
    /// ordinary rules answer for it.
    /// </summary>
    [Fact]
    public void AnInnerBindingOfSelf_TakesTheReceiverBack()
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", ArrowCell(
                """
                match Status {
                          Draft => "d"
                          Cancelled(self) => self.Extra()
                        }
                """,
                "payload"))]);

        Assert.NotEqual("clean", outcome.Status);
        Assert.Contains(DiagnosticCodes.UndefinedSymbol, outcome.DiagnosticCodes);
    }
}
