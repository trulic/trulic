using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A capability is one vocabulary read by three tiers — the checker decides
/// which names a <c>using [...]</c> clause may declare, the row-slot owner says
/// what type a verify row's capability input binds into, and codegen declares
/// the C# parameter the host supplies. Two of those stated the type separately
/// and disagreed, so this holds them together the way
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

    /// <summary>
    /// Analysis and codegen read one answer. They reached the slot through
    /// separate mappings that differed in the type, in which spellings they
    /// matched, and in what they did with a name neither declares.
    /// </summary>
    [Theory]
    [MemberData(nameof(DeclaredCapabilities))]
    public void AnalysisAndCodegen_AnswerTheSameType_ForEverySpelling(string capability)
    {
        foreach (var spelling in Spellings(capability))
        {
            var slot = RowInputSlots.CapabilityType(spelling);
            Assert.True(slot is not null, $"analysis declines the spelling `{spelling}`");
            Assert.Equal(slot!.Name, ManifestEmitter.CapabilityTypeRef(spelling)?.Name);
        }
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

    /// <summary>
    /// The `Moment` slot admits no zoneless literal, and this rule is what keeps
    /// the emitted coercion honest rather than merely well-typed. The row's
    /// literal is lowered through the capability's declared type, so an
    /// `Instant` parse carries `AssumeUniversal` — which would read a zoneless
    /// literal as UTC instead of refusing it. `TRULIC2105` at analysis is the
    /// only thing standing between an author and that silent reading, so it is
    /// pinned HERE, against the capability slot, and not only against a field.
    /// <para>
    /// Measured across `UTC`, `Pacific/Midway`, `Pacific/Kiritimati` and
    /// `Europe/Stockholm`: for a ZONED literal every parse form of this slot
    /// denotes the same instant, and only a zoneless one is machine-dependent.
    /// That is why this refusal, and not the parse form, is the correctness
    /// boundary — and why the three timezone CI jobs cannot stand in for it.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("\"2026-01-20T12:00:00\"", true)]
    [InlineData("\"2026-01-20T12:00:00Z\"", false)]
    [InlineData("\"2026-01-20T12:00:00+02:00\"", false)]
    public void AZonelessLiteral_CannotReachAnInstantCapabilitySlot(string literal, bool refused)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Cap
            contextual Stamp(userId: String): String
              using [Moment]
              verify "stamp" {
                ("u", moment: {{literal}}) == "u"
              }
            {
              return userId;
            }
            """)]).Diagnostics;

        Assert.Equal(
            refused,
            diagnostics.Any(d => d.Code == DiagnosticCodes.InstantLiteralWithoutOffset));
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
