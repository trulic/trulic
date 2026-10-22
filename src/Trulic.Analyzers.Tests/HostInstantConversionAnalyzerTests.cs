using Microsoft.CodeAnalysis;

namespace Trulic.Analyzers.Tests;

/// <summary>
/// The rule fires: an implicit <c>System.DateTime</c> → <c>System.DateTimeOffset</c>
/// conversion at a generated call site is an error (ADR-0022, #724).
/// <para>
/// One test for each emitter family the derivation reaches, and one for each
/// expression shape a host value can travel through to get there.
/// <see cref="GeneratedIngressTests"/> is the derived gate over the shipped
/// corpus; these tests are what pins an individual family, so a family losing
/// its ingress fails here rather than passing an "every" assertion quietly. The
/// silence corpus that bounds the rule is in
/// <see cref="HostInstantConversionSilenceTests"/>.
/// </para>
/// </summary>
public class HostInstantConversionAnalyzerTests
{
    [Fact]
    public void PureFunctionParameters_EachFire()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static bool Run(System.DateTime at, System.DateTime now)
                    => DomainFunctions.Elapsed(at, now);
            }
            """);

        Assert.Equal(2, diagnostics.Length);

        DiagnosticAssert.Fired(diagnostics[0], text: "at", line: 7, column: 36);
        DiagnosticAssert.Names(diagnostics[0], "at", "Host.Domain.DomainFunctions.Elapsed");

        DiagnosticAssert.Fired(diagnostics[1], text: "now", line: 7, column: 40);
        DiagnosticAssert.Names(diagnostics[1], "now", "Host.Domain.DomainFunctions.Elapsed");
    }

    /// <summary>
    /// The <c>Moment</c> capability lowers to a host-supplied
    /// <c>DateTimeOffset</c> parameter (<c>CommonEmitter.CapabilityParameter</c>),
    /// so it is a generated call site and the rule reaches it without a
    /// capability-specific case (ADR-0022, "Moment needs no special case").
    /// </summary>
    [Fact]
    public void CapabilityArgument_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static string Run(System.DateTime clock)
                    => DomainFunctions.Stamp("ready", DateTimeOffset.UtcNow, moment: clock);
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "clock", line: 7, column: 74);
        DiagnosticAssert.Names(diagnostic, "moment", "Host.Domain.DomainFunctions.Stamp");
    }

    [Fact]
    public void ShapeConstructorParameter_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Booking Run(System.DateTime placedAt)
                    => new Booking("b-1", placedAt);
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "placedAt", line: 7, column: 31);
        DiagnosticAssert.Names(diagnostic, "PlacedAt", "Host.Domain.Booking");
    }

    [Fact]
    public void ShapeProperty_InWithExpression_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Booking Run(Booking booking, System.DateTime placedAt)
                    => booking with { PlacedAt = placedAt };
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "placedAt", line: 7, column: 38);
        DiagnosticAssert.Names(diagnostic, "PlacedAt", "Host.Domain.Booking");
    }

    [Fact]
    public void EntityConstructorParameter_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Reservation Run(System.DateTime heldUntil)
                    => new Reservation("r-1", heldUntil, Slot.Held);
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "heldUntil", line: 7, column: 35);
        DiagnosticAssert.Names(diagnostic, "HeldUntil", "Host.Domain.Reservation");
    }

    [Fact]
    public void UnionVariantFactory_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Event Run(System.DateTime at) => Event.Created(at);
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "at", line: 6, column: 66);
        DiagnosticAssert.Names(diagnostic, "at", "Host.Domain.Event.Created");
    }

    [Fact]
    public void UnionVariantRecordConstructor_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Event Run(System.DateTime at) => new Event.Variants.Created(at);
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "at", line: 6, column: 79);
        DiagnosticAssert.Names(diagnostic, "At", "Host.Domain.Event.Variants.Created");
    }

    /// <summary>
    /// A constrained alias lowers to a wrapper over the aliased type, and its
    /// factory, its constructor and its validator all take the host value.
    /// </summary>
    [Fact]
    public void AliasFactoryAndConstructor_Fire()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Deadline Run(System.DateTime at)
                {
                    Deadline.Validate(at);
                    Deadline.Create(at);
                    return new Deadline(at);
                }
            }
            """);

        Assert.Equal(3, diagnostics.Length);
        DiagnosticAssert.Names(diagnostics[0], "value", "Host.Domain.Deadline.Validate");
        DiagnosticAssert.Names(diagnostics[1], "value", "Host.Domain.Deadline.Create");
        DiagnosticAssert.Names(diagnostics[2], "Value", "Host.Domain.Deadline");
        Assert.Equal(
            [8, 9, 10],
            diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line + 1).ToArray());
    }

    /// <summary>
    /// A generated record property is <c>init</c>-only, so an object initializer
    /// is the other way a host value reaches it. The rule reads the assignment
    /// target, not the call.
    /// </summary>
    [Fact]
    public void ObjectInitializerOnAGeneratedRecord_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Booking Run(DateTimeOffset known, System.DateTime placedAt)
                    => new Booking("b-1", known) { PlacedAt = placedAt };
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "placedAt", line: 7, column: 51);
        DiagnosticAssert.Names(diagnostic, "PlacedAt", "Host.Domain.Booking");
    }

    /// <summary>
    /// A transition entry is emitted onto its declaring type with the entry's own
    /// parameters and then the capability parameters
    /// (<c>TransitionEmitter.cs:170</c>), so one call carries both an ordinary
    /// instant parameter and a <c>Moment</c>.
    /// </summary>
    [Fact]
    public void TransitionParameterAndItsCapability_Fire()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static void Run(Reservation self, System.DateTime until, System.DateTime clock)
                    => ReservationTransitions.Extend(self, until, clock);
            }
            """);

        Assert.Equal(2, diagnostics.Length);

        DiagnosticAssert.Fired(diagnostics[0], text: "until", line: 7, column: 48);
        DiagnosticAssert.Names(diagnostics[0], "until", "Host.Domain.ReservationTransitions.Extend");

        DiagnosticAssert.Fired(diagnostics[1], text: "clock", line: 7, column: 55);
        DiagnosticAssert.Names(diagnostics[1], "moment", "Host.Domain.ReservationTransitions.Extend");
    }

    /// <summary>
    /// A conditional expression only chooses between values, so the conversion
    /// sits below it and the generated parameter is still the destination. An
    /// under-fire here is the exact mistake the rule exists to catch, arriving
    /// quietly.
    /// </summary>
    [Fact]
    public void ConditionalExpressionInAnArgument_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static bool Run(bool flag, System.DateTime at, DateTimeOffset known)
                    => DomainFunctions.Elapsed(flag ? at : known, known);
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "at", line: 7, column: 43);
        DiagnosticAssert.Names(diagnostic, "at", "Host.Domain.DomainFunctions.Elapsed");
    }

    [Fact]
    public void SwitchExpressionInAnArgument_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static bool Run(int k, System.DateTime at, DateTimeOffset known)
                    => DomainFunctions.Elapsed(k switch { 0 => at, _ => known }, known);
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "at", line: 7, column: 52);
        DiagnosticAssert.Names(diagnostic, "at", "Host.Domain.DomainFunctions.Elapsed");
    }

    /// <summary>
    /// The two carriers nest, so the walk out of them has to be a loop, not one
    /// step.
    /// </summary>
    [Fact]
    public void NestedConditionalAndSwitchInAnArgument_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static bool Run(bool flag, int k, System.DateTime at, DateTimeOffset known)
                    => DomainFunctions.Elapsed(flag ? (k switch { 0 => at, _ => known }) : known, known);
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "at", line: 7, column: 60);
        DiagnosticAssert.Names(diagnostic, "at", "Host.Domain.DomainFunctions.Elapsed");
    }

    /// <summary>
    /// The same carriers reach a generated record property through a
    /// <c>with</c> expression.
    /// </summary>
    [Fact]
    public void ConditionalIntoAGeneratedProperty_Fires()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Booking Run(Booking booking, bool flag, System.DateTime at, DateTimeOffset known)
                    => booking with { PlacedAt = flag ? at : known };
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        DiagnosticAssert.Fired(diagnostic, text: "at", line: 7, column: 45);
        DiagnosticAssert.Names(diagnostic, "PlacedAt", "Host.Domain.Booking");
    }

    /// <summary>
    /// Every site is reported, not only the first — a host that fixes one
    /// conversion must not have the next one appear only on the next build.
    /// </summary>
    [Fact]
    public void EveryGeneratedSiteInOneMethod_IsReported()
    {
        var diagnostics = HostCompilation.Analyze("""
            using System;
            using Host.Domain;

            public static class HostCode
            {
                public static Booking Run(System.DateTime at)
                {
                    DomainFunctions.Elapsed(at, at);
                    DomainFunctions.Stamp("ready", at, at);
                    var booking = new Booking("b-1", at);
                    return booking with { PlacedAt = at };
                }
            }
            """);

        Assert.All(diagnostics, d => Assert.Equal(HostInstantConversionAnalyzer.DiagnosticId, d.Id));
        Assert.Equal(
            [8, 8, 9, 9, 10, 11],
            diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line + 1).ToArray());
    }

    [Fact]
    public void Rule_IsAnErrorEnabledByDefault()
    {
        var rule = Assert.Single(new HostInstantConversionAnalyzer().SupportedDiagnostics);

        Assert.Equal("TRULICA001", rule.Id);
        Assert.Equal("TRULICA001", HostInstantConversionAnalyzer.DiagnosticId);
        Assert.Equal(DiagnosticSeverity.Error, rule.DefaultSeverity);
        Assert.True(rule.IsEnabledByDefault);
    }
}
