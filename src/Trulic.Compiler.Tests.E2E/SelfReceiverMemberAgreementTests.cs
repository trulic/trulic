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
/// is one of the receiver's fields, or a function the UFCS spelling accepts
/// (#658). <c>UfcsRewriter.MembersResolvingOn</c> is that answer, and
/// <c>UndefinedReferenceAnalyzer</c> asks it rather than deciding for itself.
/// <para>
/// This class crosses the two SIDES that must agree, and neither side is this
/// file's opinion: the builder's set on one, and what the toolchain does to the
/// same program on the other. A spelling the builder admits must pass
/// <c>compile check</c> AND compile; a spelling it declines must draw
/// TRULIC2002. A rule that drifts from the emitter fails here whichever way it
/// moves, which is what three rounds of hand-written predicates could not do —
/// each replaced one substitute for the emitter's question with another, and
/// each looked right against the cases its author thought of.
/// </para>
/// <para>
/// The spellings are hand-kept and the VERDICTS are not. Per ADR-0030 a decline
/// site records which side of "if <c>compile check</c> passes, the emitted C#
/// compiles" it lands on, and the declined rows below are that record;
/// <c>probes/994-transition-self-path-names-a-parameter</c> carries one into the
/// corpus.
/// </para>
/// </summary>
public class SelfReceiverMemberAgreementTests
{
    /// <summary>
    /// The host, its members, and every function shape the grid crosses. The
    /// transition arrow is filled per position, so one module serves all three.
    /// </summary>
    private static string Module(string arrow, string checks, string updates, string rows) => $$"""
        module Probe.App

        union St {
          Draft
          Cancelled(Reason: String)
        }

        error Bad {
          Nope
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

        shape Order {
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
    /// One spelling after <c>self.</c>, and the name the builder is asked about.
    /// The grid never states a verdict: <see cref="Admits"/> reads it from the
    /// builder, and the assertions read the other side from the toolchain.
    /// </summary>
    private static readonly Dictionary<string, (string Spelling, string Member)> Spellings =
        new(StringComparer.Ordinal)
        {
            ["a field of the host"] = ("self.Note", "Note"),
            ["a host-first function"] = ("self.Summarize()", "Summarize"),
            ["a host-first function with an argument"] = ("self.Annotate(reason)", "Annotate"),
            ["a contextual host-first function"] = ("self.Stamped()", "Stamped"),
            ["a first parameter aliased to the host"] = ("self.ViaAlias()", "ViaAlias"),
            ["a function the host does not head"] = ("self.Describe(reason)", "Describe"),
            ["a parameter of the transition"] = ("self.reason", "reason"),
            ["a capability of the block"] = ("self.Moment", "Moment"),
            ["a name that resolves to nothing"] = ("self.Extra", "Extra"),
        };

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in Spellings.Keys)
            foreach (var position in new[] { "payload", "check", "with" })
                data.Add(name, position);
        return data;
    }

    /// <summary>
    /// The builder's answer for one spelling, read off the parsed module rather
    /// than restated: the host's own fields plus every visible function
    /// <c>LowersUfcsCall</c> admits for a receiver of the host type.
    /// </summary>
    private static bool Admits(string member)
    {
        var module = TrulicParser.Parse(Module("Cancelled(\"x\")", "", "", RowsFor("payload")));
        var host = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Order");
        var members = UfcsRewriter.MembersResolvingOn(
            TypeRef.Simple(host.Name, host.Location),
            host.Fields,
            module.Declarations.OfType<FunctionDecl>());
        return members.ContainsKey(member);
    }

    private static string RowsFor(string position) => position switch
    {
        // A guard needs both a happy path and a reachable rejection, and the
        // rejection keys on the transition's parameter so one pair of rows
        // serves every spelling in the guard column.
        "check" => """
                  Cancel(Order.Ready, "r") is { Status: St.Cancelled }
                  Cancel(Order.Ready, "zz") rejects Bad.Nope
            """,
        _ => """
                  Cancel(Order.Ready, "r") is { Status: St.Cancelled }
            """,
    };

    private static string Cell(string spelling, string position) => position switch
    {
        "payload" => Module($"Cancelled({spelling})", "", "", RowsFor("payload")),
        "check" => Module(
            "Cancelled(\"x\")",
            $"""        check reason != "zz" && {spelling} != "zz" rejects Bad.Nope""",
            "",
            RowsFor("check")),
        "with" => Module(
            "Cancelled(\"x\")", "", $$"""        with { Note: {{spelling}} }""", RowsFor("with")),
        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void TheBuilderAndTheToolchainAgree(string spelling, string position)
    {
        var (text, member) = Spellings[spelling];
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", Cell(text, position))]);
        var refused = outcome.DiagnosticCodes.Contains(DiagnosticCodes.UndefinedSymbol);

        if (Admits(member))
        {
            Assert.False(refused,
                $"The builder admits '{member}', so `self.{member}` must pass the check:\n"
                + outcome.Detail);
            Assert.Equal("clean", outcome.Status);
        }
        else
        {
            Assert.True(refused,
                $"The builder declines '{member}', so `self.{member}` must draw TRULIC2002 "
                + $"rather than reach the host compiler:\n{outcome.Status}\n{outcome.Detail}");
        }
    }

    /// <summary>
    /// The bare receiver is not a member of anything, and the builder is not
    /// asked about it: the host is a value no payload, guard or update slot has
    /// a type for, so it stays refused in all three positions. A decline this
    /// PR introduced and the owner kept — <c>probes/994-bare-self-as-an-argument</c>
    /// records the argument position it also reaches.
    /// </summary>
    [Theory]
    [InlineData("payload")]
    [InlineData("check")]
    [InlineData("with")]
    public void TheBareReceiver_IsRefused(string position)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", Cell("self", position))]);
        Assert.Contains(DiagnosticCodes.UndefinedSymbol, outcome.DiagnosticCodes);
    }
}
