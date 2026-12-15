using Microsoft.CodeAnalysis;

namespace Trulic.Analyzers.Tests;

/// <summary>
/// The silence corpus. TRULICA001 is an error, and an error a host cannot even
/// suppress at the seam that produced it makes over-fire the expensive failure,
/// so every legal shape the rule must stay quiet on is committed here.
/// <para>
/// Two of these record a decline, not a legal program: the rule cannot see
/// generated code that arrived as metadata, and it does not read a cast the host
/// wrote down. Both are stated in the pull request, and both are pinned here so
/// a later widening has to change a test rather than a behaviour nobody watches.
/// </para>
/// </summary>
public class HostInstantConversionSilenceTests
{
    [Fact]
    public void ExplicitDateTimeOffsetArgument_IsSilent() => AssertSilent("""
        using System;
        using Host.Domain;

        public static class HostCode
        {
            public static bool Run(DateTimeOffset at, DateTimeOffset now)
                => DomainFunctions.Elapsed(at, now);
        }
        """);

    [Fact]
    public void UtcDateTimeWrappedByTheHost_IsSilent() => AssertSilent("""
        using System;
        using Host.Domain;

        public static class HostCode
        {
            public static bool Run(System.DateTime stored)
            {
                var utc = new DateTimeOffset(System.DateTime.SpecifyKind(stored, DateTimeKind.Utc));
                return DomainFunctions.Elapsed(utc, utc);
            }
        }
        """);

    /// <summary>
    /// A zoneless <c>LocalDateTime</c> parameter takes a host <c>System.DateTime</c>
    /// of ANY <c>Kind</c> (ADR-0029). <c>MissingTimeZone</c> narrows to
    /// <c>Instant</c>, and this rule narrows with it.
    /// <para>
    /// The DIRECT call path is the half a boundary parser never sees. So the
    /// analyzer's silence here is the only thing that states it. No
    /// <c>SpecifyKind</c> is written, and none is needed.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("DateTimeKind.Unspecified")]
    [InlineData("DateTimeKind.Local")]
    [InlineData("DateTimeKind.Utc")]
    public void ZonelessDateTimeArgument_IsSilent(string kind) => AssertSilent($$"""
        using System;
        using Host.Domain;

        public static class HostCode
        {
            public static bool Run(System.DateTime stored)
            {
                var label = System.DateTime.SpecifyKind(stored, {{kind}});
                return DomainFunctions.OpensBefore(label, label);
            }
        }
        """);

    /// <summary>
    /// A zoneless <c>LocalDateTime</c> field on a generated constructor takes the
    /// same value. The constructor is public, so a host reaches it without
    /// passing a boundary parser.
    /// </summary>
    [Fact]
    public void ZonelessDateTimeConstructorArgument_IsSilent() => AssertSilent("""
        using System;
        using Host.Domain;

        public static class HostCode
        {
            public static Opening Run(System.DateTime stored)
                => new Opening("o-1", stored);
        }
        """);

    /// <summary>
    /// The host's own unrelated code. The same implicit conversion is legal
    /// there — the rule is about a Trulic instant, not about
    /// <c>System.DateTime</c>.
    /// </summary>
    [Fact]
    public void ImplicitConversionAtANonGeneratedCallSite_IsSilent() => AssertSilent("""
        using System;

        public static class HostCode
        {
            public static void Audit(DateTimeOffset when) => GC.KeepAlive(when);

            public static void Run(System.DateTime at) => Audit(at);
        }
        """);

    [Fact]
    public void MomentSuppliedCorrectly_IsSilent() => AssertSilent("""
        using System;
        using Host.Domain;

        public static class HostCode
        {
            public static string Run(DateTimeOffset at, DateTimeOffset clock)
                => DomainFunctions.Stamp("ready", at, moment: clock);
        }
        """);

    /// <summary>
    /// The correct call at every construct the emitters generate a constructor
    /// or a factory for. A host that already carries offsets sees nothing.
    /// </summary>
    [Fact]
    public void ExplicitDateTimeOffsetIntoEveryGeneratedConstruct_IsSilent() => AssertSilent("""
        using System;
        using Host.Domain;

        public static class HostCode
        {
            public static void Run(DateTimeOffset at)
            {
                var booking = new Booking("b-1", at) { PlacedAt = at };
                var updated = booking with { PlacedAt = at };
                var reservation = new Reservation("r-1", at, Slot.Held);
                var created = Event.Created(at);
                var variant = new Event.Variants.Created(at);
                var deadline = Deadline.Create(at);
                var wrapped = new Deadline(at);
                Deadline.Validate(at);
                GC.KeepAlive((booking, updated, reservation, created, variant, deadline, wrapped));
            }
        }
        """);

    /// <summary>
    /// The generated boundary parser takes <c>object?</c>, so a host
    /// <c>System.DateTime</c> boxes and no conversion to
    /// <c>System.DateTimeOffset</c> happens at the call. The derivation reaches
    /// the entry point; the conversion cannot occur there. The runtime
    /// acceptance rule in the emitted parser owns that input (ADR-0022).
    /// </summary>
    [Fact]
    public void BoundaryParserEntryPoint_IsSilent() => AssertSilent("""
        using System;
        using System.Collections.Generic;
        using Host.Domain;

        public static class HostCode
        {
            public static object Run(System.DateTime at)
                => Booking.Parse(new Dictionary<string, object?>
                {
                    ["Id"] = "b-1",
                    ["PlacedAt"] = at,
                });
        }
        """);

    /// <summary>
    /// A cast the host wrote is visible in the host's own source and in review.
    /// The rule refuses the conversion the compiler inserts, which is the one
    /// nobody can see.
    /// </summary>
    [Fact]
    public void CastWrittenByTheHost_IsSilent() => AssertSilent("""
        using System;
        using Host.Domain;

        public static class HostCode
        {
            public static bool Run(System.DateTime at)
                => DomainFunctions.Elapsed((DateTimeOffset)at, (DateTimeOffset)at);
        }
        """);

    /// <summary>
    /// Not a call site at all: the value lands in a host local. The host owns
    /// its own variables.
    /// </summary>
    [Fact]
    public void ConversionIntoAHostLocal_IsSilent() => AssertSilent("""
        using System;

        public static class HostCode
        {
            public static DateTimeOffset Run(System.DateTime at)
            {
                DateTimeOffset when = at;
                return when;
            }
        }
        """);

    /// <summary>
    /// The walk out of a conditional or a switch expression must stop where the
    /// value stops being a generated call site. Both land in a host local here.
    /// </summary>
    [Fact]
    public void ConditionalAndSwitchIntoAHostLocal_IsSilent() => AssertSilent("""
        using System;

        public static class HostCode
        {
            public static DateTimeOffset Run(bool flag, int k, System.DateTime at, DateTimeOffset known)
            {
                DateTimeOffset chosen = flag ? at : known;
                DateTimeOffset matched = k switch { 0 => at, _ => known };
                return flag ? chosen : matched;
            }
        }
        """);

    /// <summary>
    /// A conditional carrying the instant into the host's own method stays legal
    /// — the walk widens which expressions the rule looks through, never which
    /// destinations it accepts.
    /// </summary>
    [Fact]
    public void ConditionalAtANonGeneratedCallSite_IsSilent() => AssertSilent("""
        using System;

        public static class HostCode
        {
            public static void Audit(DateTimeOffset when) => GC.KeepAlive(when);

            public static void Run(bool flag, System.DateTime at, DateTimeOffset known)
                => Audit(flag ? at : known);
        }
        """);

    /// <summary>
    /// Cross-assembly recognition (#1775): generated declarations carry
    /// <c>TrulicGeneratedAttribute</c>, so a host referencing a compiled domain
    /// assembly receives the same TRULICA001 diagnostics as an in-host build,
    /// while ordinary C# types in a referenced assembly stay silent.
    /// </summary>
    [Fact]
    public void GeneratedDomainInAReferencedAssembly_ReportsIdenticalDiagnostics()
    {
        const string host = """
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static bool Run(System.DateTime at, System.DateTime now)
                    => DomainFunctions.Elapsed(at, now);
            }
            """;

        var inHost = HostCompilation.Analyze(host);
        var referenced = HostCompilation.AnalyzeAgainstReferencedDomain(host);

        Assert.Equal(2, inHost.Length);
        Assert.Equal(2, referenced.Length);
        Assert.Equal(
            inHost.Select(d => (d.Id, d.Severity, d.Location.GetLineSpan().StartLinePosition, d.GetMessage())),
            referenced.Select(d => (d.Id, d.Severity, d.Location.GetLineSpan().StartLinePosition, d.GetMessage())));
    }

    private static void AssertSilent(string hostSource)
    {
        var diagnostics = HostCompilation.Analyze(hostSource);
        Assert.True(
            diagnostics.IsEmpty,
            "the rule fired on legal host code:\n  " + string.Join("\n  ", diagnostics));
    }
}
