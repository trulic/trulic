using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A capability is one vocabulary read by three tiers — the checker decides
/// which names a <c>using [...]</c> clause may declare, the row-slot owner says
/// what type a verify row's capability input binds into, and codegen declares
/// the C# parameter the host supplies. This holds the three together the way
/// <c>ImportBindingsAgreementTests</c> holds the import spellings.
/// <para>
/// The axis is DERIVED from the declared set, so a new capability crosses every
/// assertion here the day it is added, and the sides are independent: the Trulic
/// slot type comes from the language vocabulary and the C# parameter type from
/// the ABI table codegen writes signatures with.
/// </para>
/// </summary>
public class CapabilityVocabularyAgreementTests
{
    /// <summary>Every casing a verify row can label a capability input with. The
    /// row's label is free text — a module writing any of these passes
    /// <c>compile check</c>, measured — so every tier must answer for all of
    /// them or the ones it misses are silence on a position codegen handles.
    /// </summary>
    private static IEnumerable<string> Spellings(string capability) =>
        [capability, capability.ToLowerInvariant(), capability.ToUpperInvariant(),
         char.ToLowerInvariant(capability[0]) + capability.Substring(1)];

    public static TheoryData<string> DeclaredCapabilities()
    {
        var data = new TheoryData<string>();
        foreach (var capability in Capabilities.Declared)
            data.Add(capability);
        return data;
    }

    /// <summary>The declared set is not empty, so nothing below is vacuous.</summary>
    [Fact]
    public void TheDeclaredSet_IsWhatTheCheckerAccepts()
    {
        Assert.NotEmpty(Capabilities.Declared);
        foreach (var capability in Capabilities.Declared)
        {
            Assert.Empty(Diagnose($"using [{capability}]"));
        }

        Assert.NotEmpty(Diagnose("using [NotACapability]"));
    }

    /// <summary>
    /// The Trulic type a capability's slot declares must be the type whose C#
    /// mapping is the parameter codegen actually writes. Both sides are read
    /// from their own owner: the slot type from the language vocabulary, the
    /// parameter type from the scalar ABI table (<c>MapCapabilityType</c>,
    /// which <c>CapabilityParameter</c> builds every emitted signature from).
    /// A slot typed <c>DateTime</c> against a <c>DateTimeOffset</c> parameter is
    /// two different types, not two spellings of one.
    /// </summary>
    [Theory]
    [MemberData(nameof(DeclaredCapabilities))]
    public void TheSlotType_MapsToTheEmittedParametersType(string capability)
    {
        var declared = Capabilities.DeclaredType(capability);
        Assert.NotNull(declared);
        Assert.Equal(
            CommonEmitter.MapCapabilityType(capability),
            CommonEmitter.MapType(declared!.Name));
    }

    [Fact]
    public void OnlyTheCapabilityOnlySlotType_IsOutsideTheScalarAbi()
    {
        Assert.True(Capabilities.IsCapabilityOnlyType("Collation"));
        Assert.False(Capabilities.IsCapabilityOnlyType("Instant"));
        Assert.False(Capabilities.IsCapabilityOnlyType("Uuid"));
        Assert.DoesNotContain("Collation", CommonEmitter.HostMappedScalarNames);
        Assert.False(CommonEmitter.IsHostScalarType(CommonEmitter.MapType("Collation")));
        Assert.Contains("Instant", CommonEmitter.HostMappedScalarNames);
        Assert.Contains("Uuid", CommonEmitter.HostMappedScalarNames);
        Assert.True(CommonEmitter.IsHostScalarType(CommonEmitter.MapType("Instant")));
        Assert.True(CommonEmitter.IsHostScalarType(CommonEmitter.MapType("Uuid")));
    }

    [Fact]
    public void EveryCapabilityOnlySlotType_IsRejectedAsDomainData()
    {
        var capabilityOnlyTypes = Capabilities.Declared
            .Select(Capabilities.DeclaredType)
            .Where(type => type is not null && Capabilities.IsCapabilityOnlyType(type.Name))
            .Select(type => type!.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(capabilityOnlyTypes);
        foreach (var type in capabilityOnlyTypes)
        {
            var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
                module Test.CapabilityOnlyDomainData
                pure Wrong(value: {{type}}): String { return "x"; }
                """)]).Diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
            Assert.Equal(
                $"Type '{type}' is a contextual capability and cannot be declared as domain data",
                diagnostic.Message);
        }
    }

    /// <summary>
    /// Every casing a row may write resolves to the capability's DECLARED type.
    /// <para>
    /// This asserts the SPELLING axis only. <c>RowInputSlots.CapabilityType</c>
    /// and <c>ManifestEmitter.CapabilityTypeRef</c> both forward to
    /// <c>Capabilities.DeclaredType</c>, so agreement across that seam is
    /// structural and asserting it would state a tautology. The seam the policy
    /// does NOT own is the scalar ABI table — see
    /// <see cref="TheSlotType_MapsToTheEmittedParametersType"/>, which crosses
    /// the declared type against it.
    /// </para>
    /// <para>
    /// The casings are the live axis, because <c>compile check</c> accepts every
    /// one of them and each must reach the host under the DECLARED name;
    /// <c>probes/839-a-capability-label-in-any-casing</c> classifies a module
    /// that writes them.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(DeclaredCapabilities))]
    public void EverySpelling_ResolvesToTheDeclaredType(string capability)
    {
        var declared = Capabilities.DeclaredType(capability);
        Assert.NotNull(declared);
        foreach (var spelling in Spellings(capability))
        {
            var slot = RowInputSlots.CapabilityType(spelling);
            Assert.True(slot is not null, $"analysis declines the spelling `{spelling}`");
            Assert.Equal(declared!.Name, slot!.Name);
        }
    }

    /// <summary>
    /// A capability parameter is required (ADR-0011), so a verify row that
    /// supplies nothing must still be handed a value: the manifest forwards the
    /// run context's frozen one. That forwarding reads a table keyed by
    /// capability name, and a capability the table misses is silently omitted
    /// from a call whose parameter has no default. The axis is the DECLARED set,
    /// so a capability added to the policy fails here until the seam carries it.
    /// </summary>
    [Theory]
    [MemberData(nameof(DeclaredCapabilities))]
    public void EveryDeclaredCapability_IsForwardedFromTheRunContext(string capability)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Cap
            contextual Stamp(userId: String): String
              using [{{capability}}]
              verify "stamp" {
                ("u") == "u"
              }
            {
              return userId;
            }
            """);

        var manifest = ManifestEmitter.Emit(module).Single().SourceText;
        var argument = $"{char.ToLowerInvariant(capability[0]) + capability.Substring(1)}: ctx.";
        Assert.Contains(argument, manifest, StringComparison.Ordinal);
    }

    /// <summary>
    /// A name no capability answers to is refused before codegen, so neither
    /// tier may invent a type for it. Naming the slot after the spelling is the
    /// shape the closed set exists to prevent.
    /// </summary>
    [Fact]
    public void AnUndeclaredName_ResolvesToNoType_OnBothSides()
    {
        Assert.Null(Capabilities.DeclaredType("NotACapability"));
        Assert.Null(RowInputSlots.CapabilityType("NotACapability"));
        Assert.Null(ManifestEmitter.CapabilityTypeRef("NotACapability"));
    }

    /// <summary>Where a row supplies a capability: the two spellings one slot
    /// accepts. Both reach the same emitted argument, so a rule that reads one
    /// and not the other is silence on a position codegen handles.</summary>
    public enum CapabilitySupply
    {
        /// <summary><c>moment: "…"</c> — a labelled input, paired by name.</summary>
        Named,

        /// <summary>A positional input past the declared parameters, paired
        /// against the declaration's capability list in order.</summary>
        Positional,
    }

    /// <summary>The declaration surfaces that declare capabilities and carry
    /// verify rows. A projection declares none (<c>ProjectionDecl</c> has no
    /// capability list), so it has no cell here.</summary>
    public enum CapabilityRowSurface
    {
        /// <summary>A <c>contextual</c> function's verify row.</summary>
        Function,

        /// <summary>A <c>transitions</c> block's verify row, whose head is
        /// call-shaped and whose positional 0 is the receiver.</summary>
        Transition,
    }

    /// <summary>The literal TEXT axis: what a `Moment` slot is handed.</summary>
    public enum InstantLiteralZone
    {
        /// <summary>A date and a time with no zone. The only text whose meaning
        /// depends on the machine that parses it.</summary>
        Zoneless,

        /// <summary><c>Z</c> — an explicit UTC designator.</summary>
        Utc,

        /// <summary>An explicit numeric offset.</summary>
        Offset,
    }

    /// <summary>The full cross, derived from the three axes rather than listed,
    /// so a new surface or a new supply form crosses every literal the day it
    /// is added.</summary>
    public static TheoryData<CapabilityRowSurface, CapabilitySupply, InstantLiteralZone> ZonelessCells()
    {
        var data = new TheoryData<CapabilityRowSurface, CapabilitySupply, InstantLiteralZone>();
        foreach (CapabilityRowSurface surface in Enum.GetValues<CapabilityRowSurface>())
            foreach (CapabilitySupply supply in Enum.GetValues<CapabilitySupply>())
                foreach (InstantLiteralZone zone in Enum.GetValues<InstantLiteralZone>())
                    data.Add(surface, supply, zone);
        return data;
    }

    private static string LiteralOf(InstantLiteralZone zone) => zone switch
    {
        InstantLiteralZone.Zoneless => "\"2026-01-20T12:00:00\"",
        InstantLiteralZone.Utc => "\"2026-01-20T12:00:00Z\"",
        _ => "\"2026-01-20T12:00:00+02:00\"",
    };

    private static string CellModule(
        CapabilityRowSurface surface, CapabilitySupply supply, InstantLiteralZone zone)
    {
        var literal = LiteralOf(zone);
        var input = supply == CapabilitySupply.Named ? $"moment: {literal}" : literal;

        return surface == CapabilityRowSurface.Function
            ? $$"""
                module Test.Cap
                contextual Stamp(userId: String): String
                  using [Moment]
                  verify "stamp" {
                    ("u", {{input}}) == "u"
                  }
                {
                  return userId;
                }
                """
            : $$"""
                module Test.Cap

                union St {
                  Draft
                  Done
                }

                entity Doc {
                  Id: Uuid
                  Status: St
                  At: Instant

                  example D {
                    Id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
                    Status: St.Draft
                    At: "2026-01-01T00:00:00Z"
                  }

                  transitions on Status {
                    using [Moment]

                    Finish() {
                      Draft => Done
                        with { At: Moment }
                    }

                    verify "finish" {
                      Finish(Doc.D, {{input}}) is { Status: St.Done }
                    }
                  }
                }
                """;
    }

    /// <summary>
    /// The `Moment` slot admits no zoneless literal, whichever surface declares
    /// the capability and whichever form the row supplies it in. This rule is
    /// what keeps the emitted coercion honest rather than merely well-typed:
    /// the row's literal is lowered through the capability's declared type, so
    /// an `Instant` parse carries `AssumeUniversal` — which would read a
    /// zoneless literal as UTC instead of refusing it. `TRULIC2105` at analysis
    /// is the only thing standing between an author and that silent reading, so
    /// it is pinned against the capability slot and not only against a field.
    /// <para>
    /// The supply form is an axis because correctness once depended on it: a
    /// row's positional inputs run past the declared parameters into the
    /// capability list, and codegen target-types them from there, so a rule
    /// that reads only the parameters is silent on a position codegen handles.
    /// </para>
    /// <para>
    /// Measured across `UTC`, `Pacific/Midway`, `Pacific/Kiritimati` and
    /// `Europe/Stockholm`: for a ZONED literal every parse form of this slot
    /// denotes the same instant, and only a zoneless one is machine-dependent.
    /// That is why this refusal, and not the parse form, is the correctness
    /// boundary — and why the three timezone CI jobs cannot stand in for it.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(ZonelessCells))]
    public void AZonelessLiteral_CannotReachAnInstantCapabilitySlot(
        CapabilityRowSurface surface, CapabilitySupply supply, InstantLiteralZone zone)
    {
        var diagnostics = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse(CellModule(surface, supply, zone))]).Diagnostics;

        var refused = zone == InstantLiteralZone.Zoneless;
        Assert.Equal(
            refused,
            diagnostics.Any(d => d.Code == DiagnosticCodes.InstantLiteralWithoutOffset));

        // A zoned cell is not merely un-refused: the fixture analyses clean, so
        // the un-refused half cannot pass because the module was rejected for
        // some other reason.
        if (!refused)
            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    private static List<Diagnostic> Diagnose(string usingClause) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Cap
            contextual Stamp(userId: String): String
              {{usingClause}}
              verify "stamp" {
                ("u") == "u"
              }
            {
              return userId;
            }
            """)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
}
