using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The rejection call graph (<see cref="TypeChecker"/>) and the coverage
/// obligations (<see cref="ContractValidator"/>) both ask which rejecting
/// sites in a body no <c>match</c> handles, and they must give one answer: a
/// match-handled civil conversion is silent in both, and an unhandled one is
/// refused by the call graph and counted by the obligations
/// (<c>probes/860-a-match-handled-conversion-under-another-channel</c>).
/// <para>
/// This file feeds each cell to both and compares: under a channel that does not
/// match the site's union, the call graph refuses a site exactly when the
/// obligations count its kinds. An ordinary call is crossed too. The
/// obligations count a call only through the callee's own contract, so it owes
/// no TRULIC3004 in either position.
/// </para>
/// </summary>
public class RejectionSiteAgreementTests
{
    public static readonly TheoryData<string, string, bool> Cells = Cross();

    private static TheoryData<string, string, bool> Cross()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var spelling in new[] { "conversion", "call" })
            foreach (var host in new[] { "function", "projection-handler" })
                foreach (var handled in new[] { true, false })
                    data.Add(spelling, host, handled);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void TheCallGraphRefusesASite_ExactlyWhenTheObligationsCountIt(
        string spelling, string host, bool handled)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source(spelling, host, handled))])
            .Diagnostics;

        var refused = diagnostics.Count(d => d.Code == DiagnosticCodes.IncompatibleRejection);
        var counted = diagnostics.Count(d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);

        Assert.Equal(handled ? 0 : 1, refused);
        Assert.Equal(spelling == "conversion" && !handled ? 2 : 0, counted);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnhandledRejection);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ProjectionRejectionWithoutContract);
    }

    /// <summary>
    /// A match over a callee that both rejects and emits is not the handling
    /// form (language reference §4.2), so its arms handle no rejection: the
    /// call is an unhandled rejecting site, and a caller with no
    /// <c>rejects</c> contract is TRULIC2027.
    /// </summary>
    [Fact]
    public void AMatchOverARejectingAndEmittingCall_HandlesNoRejection()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Agree

            error MathError {
              Bad(Why: String)
            }

            union Ping {
              Pinged(N: Integer)
            }

            pure Both(n: Integer): Integer
              rejects MathError
            {
              emit Ping.Pinged { N: n };
              if (n < 0) {
                reject MathError.Bad("negative");
              }
              return n * 2;
            }

            pure Host(n: Integer): Integer {
              return match Both(n) {
                4 => 1
                _ => 0
              };
            }
            """)]).Diagnostics;

        var unhandled = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnhandledRejection);
        Assert.Equal(21, unhandled.Location.Line);
    }

    private static string Source(string spelling, string host, bool handled)
    {
        var call = spelling == "conversion" ? "local.at(zone)" : "Moment(local, zone)";
        var kinds = spelling == "conversion"
            ? "SkippedByDaylightSaving => fallback\n    AmbiguousByDaylightSaving => fallback"
            : "Unreadable => fallback";
        var value = handled ? $"match {call} {{\n    {kinds}\n    moment => moment\n  }}" : call;
        var body = host == "function"
            ? $$"""
                pure F(local: LocalDateTime, zone: Zone, fallback: Instant): Instant
                  rejects BookingFault
                {
                  return {{value}};
                }
                """
            : $$"""
                shape Seen {
                  Last: Instant
                }

                union Ev {
                  Tick(At: LocalDateTime)
                }

                projection Seen handles Ev rejects BookingFault {
                  init {
                    Last: Instant("1999-01-01T00:00:00Z"),
                  }

                  when Tick(evt) {
                    let local = evt.At;
                    let zone = Zone.Of("Europe/Stockholm");
                    let fallback = state.Last;
                    return Seen {
                      Last: {{value.Replace("\n", "\n      ", StringComparison.Ordinal)}},
                    };
                  }
                }
                """;
        return $$"""
            module Agree

            error BookingFault {
              NoSuchWindow
            }

            error ClockFault {
              Unreadable
            }

            pure Moment(local: LocalDateTime, zone: Zone): Instant
              rejects ClockFault
            {
              if (zone == Zone.Of("UTC")) {
                reject ClockFault.Unreadable;
              }
              return local.atEarlier(zone);
            }

            {{body}}
            """;
    }
}
