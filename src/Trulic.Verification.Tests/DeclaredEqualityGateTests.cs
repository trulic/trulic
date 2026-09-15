using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// <c>==</c> in Trulic applies DECLARED equality wherever a type declares one
/// (§3.7.5). Nothing in the language spells reference identity, and nothing
/// should: it distinguishes values no domain rule can tell apart, it is not
/// encodable for the SMT layer, and <c>entity</c> identity already models
/// sameness explicitly.
///
/// <para>The danger is not that someone writes reference equality. It is that
/// <c>==</c> silently DEGRADES to it, because a Trulic type lowers to a host
/// type whose <c>==</c> is reference identity: `Bytes` lowers to `byte[]`, and
/// every comparison built on the host default comparer inherited the hole
/// without saying so.</para>
///
/// <para>So this gate asks the question of the EMITTED PROGRAM. It runs the
/// comparison, so its answer moves when the emitter changes. What `byte[]` is
/// never moves. A baselined cell therefore retires itself when its fix
/// lands.</para>
///
/// <para>The axis is DERIVED: every built-in type name is reflected out of
/// <see cref="SymbolTable"/>'s own sets, so a built-in added later is covered
/// here by construction. A name with no sample fails rather than being
/// skipped — see <see cref="EveryHostMappedBuiltIn_HasASample"/>.</para>
/// </summary>
public class DeclaredEqualityGateTests : IDisposable
{
    private readonly string _tempDir;

    public DeclaredEqualityGateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-eq-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Two expressions of the named type that carry EQUAL CONTENT. Where the
    /// host type is a reference type they must be separate allocations, or the
    /// cell cannot tell content equality from reference identity —
    /// <c>Bytes.FromHex</c> called twice is the case the whole gate exists for.
    /// </summary>
    private static readonly Dictionary<string, string> Samples = new(StringComparer.Ordinal)
    {
        ["Boolean"] = "true",
        ["Integer"] = "42",
        ["Int64"] = "42",
        ["Int32"] = "42",
        ["Decimal"] = "1.50",
        ["String"] = "\"abc\"",
        ["Uuid"] = "\"11111111-1111-1111-1111-111111111111\"",
        ["Date"] = "\"2026-01-20\"",
        ["Time"] = "\"12:00:00\"",
        ["Instant"] = "\"2026-01-20T12:00:00Z\"",
        ["DateTime"] = "\"2026-01-20T12:00\"",
        ["Duration"] = "\"180.00:00:00\"",
        ["Bytes"] = "Bytes.FromHex(\"00ff\")",
        // Two separate allocations of one zone, which is the case this gate
        // exists for: a `Zone` is a reference type, and reference identity
        // would answer false (#795, ADR-0029).
        ["Zone"] = "Zone.Of(\"Europe/Stockholm\")",
        // A struct with value equality over its two counts (#798, ADR-0029),
        // and a span with no literal spelling — so its sample is the
        // constructor, built twice like the zone above.
        ["CalendarDuration"] = "CalendarDuration.Of(1, 2, 3)",
    };

    /// <summary>
    /// Built-in names this gate does not compare, each with the reason it
    /// cannot be a cell. Asserted as an exact set, so a built-in added later
    /// lands in <see cref="EveryHostMappedBuiltIn_HasASample"/> as a failure
    /// rather than disappearing into a skip.
    /// </summary>
    private static readonly Dictionary<string, string> NotCompared = new(StringComparer.Ordinal)
    {
        // No host ABI mapping — the emitter passes the name through, so these
        // are stdlib or user-space declarations rather than lowered scalars.
        ["Byte"] = "no host mapping",
        ["Email"] = "no host mapping",
        ["Length"] = "no host mapping",
        ["DayOfWeek"] = "a closed union, compared by variant rather than as a scalar",
        ["Locale"] = "a closed union, compared by variant rather than as a scalar",
        ["Money"] = "no host mapping",
        ["Quantity"] = "no host mapping",
        ["Sku"] = "no host mapping",
        ["Volume"] = "no host mapping",
        ["Weight"] = "no host mapping",
        // A rejection channel, never a parameter type, so `==` over it is not
        // expressible in the shape this gate uses.
        ["ExternFault"] = "an error type, not a value type a parameter can take",
        ["DaylightSavingFault"] = "an error type, not a value type a parameter can take",
        ["CalendarShiftFault"] = "an error type, not a value type a parameter can take",
        ["Collation"] = "a capability-only host value, not a domain parameter type",
        // Covered as instantiations over Bytes below, which is the only
        // instantiation that can hide a reference comparison.
        ["List"] = "covered over Bytes by AGenericContainerOverBytes_ComparesByContent",
        // No literal spelling, so a verify row cannot build one and this gate
        // cannot reach it. `TrulicMap`'s own equality is pinned instead by
        // RuntimeAbiTests.TrulicMap_Equality_ComparesValues_ByDeclaredEquality.
        ["Map"] = "no literal spelling; TrulicMap equality pinned by RuntimeAbiTests",
        ["Option"] = "covered over Bytes by AGenericContainerOverBytes_ComparesByContent",
        ["Result"] = "the rejection channel's type, not a parameter type",
    };

    /// <summary>Every built-in type name the language recognises, read out of
    /// the sets themselves rather than through an accessor that could drop
    /// one — the derivation <c>BuiltInNameSetTests</c> established.</summary>
    private static IReadOnlyList<string> BuiltInNames()
    {
        var sets = typeof(SymbolTable)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public)
            .Where(f => f.FieldType == typeof(HashSet<string>))
            .Where(f => f.Name.StartsWith("BuiltIn", StringComparison.Ordinal))
            .ToDictionary(f => f.Name, f => (HashSet<string>)f.GetValue(null)!, StringComparer.Ordinal);

        // The reflection filter is pinned, or a filter that matched nothing
        // would make every sweep below vacuously green.
        Assert.Equal(
            ["BuiltInErrorNames", "BuiltInGenericNames", "BuiltInTypeNames"],
            sets.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.All(sets.Values, s => Assert.NotEmpty(s));

        return [.. sets.Values.SelectMany(s => s).Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)];
    }

    [Fact]
    public void EveryHostMappedBuiltIn_HasASample()
    {
        // Clean as the default: a built-in is either compared by this gate or
        // listed with a reason. A new one is neither, so it fails here.
        var unaccounted = BuiltInNames()
            .Where(n => !Samples.ContainsKey(n) && !NotCompared.ContainsKey(n))
            .ToList();

        Assert.True(
            unaccounted.Count == 0,
            "Built-in type names with no equality cell and no stated reason: "
            + string.Join(", ", unaccounted)
            + ". Add a sample to Samples, or an entry to NotCompared saying why "
            + "`==` over it cannot be a cell.");
    }

    [Fact]
    public void EveryNotComparedEntry_IsStillABuiltIn()
    {
        // The other direction: a name that stops being a built-in must not sit
        // in the exclusion list pretending to be covered ground.
        var known = BuiltInNames().ToHashSet(StringComparer.Ordinal);
        var stale = NotCompared.Keys.Where(n => !known.Contains(n)).ToList();

        Assert.True(stale.Count == 0, "No longer built-in: " + string.Join(", ", stale));
    }

    [Fact]
    public void EveryBaselinedName_IsStillAComparedCell()
    {
        // A baseline entry for a type this gate no longer compares would read
        // as covered ground while measuring nothing.
        var orphaned = KnownDegraded.Keys.Where(n => !Samples.ContainsKey(n)).ToList();

        Assert.True(orphaned.Count == 0, "Baselined but not compared: " + string.Join(", ", orphaned));
    }

    [Fact]
    public void NoComparedBuiltIn_LowersToAPassThroughName()
    {
        // Each compared name really is host-mapped. Without this a sample could
        // silently be testing a user-space type of the same name.
        foreach (var name in Samples.Keys)
        {
            Assert.True(
                !string.Equals(CommonEmitter.MapType(name), name, StringComparison.Ordinal),
                $"'{name}' has no host mapping, so its cell is not testing a lowered scalar.");
        }
    }

    public static TheoryData<string> ComparedTypes()
    {
        var data = new TheoryData<string>();
        foreach (var name in Samples.Keys.OrderBy(n => n, StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    /// <summary>
    /// The cells that do NOT compare by value today, each against the issue
    /// that explains it. Clean is the default. A type absent from this map must
    /// compare by value, and a type present must NOT. The cell asserts both
    /// directions, so a baselined entry fails when its fix lands.
    ///
    /// <para>The map is EMPTY, and that is the state to keep it in. An entry
    /// here says a defect is open, so it needs an issue and a fix.</para>
    /// </summary>
    private static readonly Dictionary<string, string> KnownDegraded = new(StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(ComparedTypes))]
    public void ABuiltInTypeComparesByValue(string typeName)
    {
        var sample = Samples[typeName];
        WriteSource("cell.trulic", $$"""
            module Test.EqualityGate

            pure Same(a: {{typeName}}, b: {{typeName}}): Boolean
              verify "two values of equal content are equal" {
                ({{sample}}, {{sample}}) == true
              }
            {
              return a == b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        var expected = KnownDegraded.TryGetValue(typeName, out var issue)
            ? VerificationState.Failed
            : VerificationState.Verified;
        var because = issue is null
            ? $"`==` over `{typeName}` must answer by value."
            : $"`{typeName}` is baselined as degrading to reference equality ({issue}). "
              + "If this cell now Verifies, the defect is fixed — retire the "
              + "KnownDegraded entry instead of loosening this assertion.";

        Assert.True(
            expected == Row(run, "two values of equal content are equal").State,
            because);
    }

    [Fact]
    public void AGenericContainerOverBytes_ComparesByContent()
    {
        // The containers hold the other half of the dispatch chain. An element
        // compared with the host default comparer is the same hole one level
        // down, and it is invisible from the container's own type.
        WriteSource("containers.trulic", """
            module Test.ContainerEqualityGate

            pure SameList(a: List<Bytes>, b: List<Bytes>): Boolean
              verify "lists of equal content are equal" {
                ([Bytes.FromHex("00ff")], [Bytes.FromHex("00ff")]) == true
              }
            {
              return a == b;
            }

            pure SameOption(a: Option<Bytes>, b: Option<Bytes>): Boolean
              verify "options of equal content are equal" {
                (Some(Bytes.FromHex("00ff")), Some(Bytes.FromHex("00ff"))) == true
              }
            {
              return a == b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "lists of equal content").State);
        Assert.Equal(VerificationState.Verified, Row(run, "options of equal content").State);
    }

    [Fact]
    public void OperandsOfDifferentNumericWidths_AreRefusedAtAnalysis()
    {
        // Owner A (#789): identical declared bases only at ==/!=. Cross-width
        // pairs refuse TRULIC2116 instead of verifying through host promotion.
        // A whole literal against a Decimal still target-types and stays legal
        // — that case is not this gate.
        WriteSource("widths.trulic", """
            module Test.MixedWidthGate

            pure IntegerVsInt32(a: Integer, b: Int32): Boolean
              verify "an Integer equals an Int32 of the same number" {
                (5, 5) == true
              }
            {
              return a == b;
            }

            pure IntegerVsDecimal(a: Integer, b: Decimal): Boolean
              verify "an Integer equals a Decimal of the same number" {
                (5, 5.0) == true
              }
            {
              return a == b;
            }

            pure Int64VsInt32(a: Int64, b: Int32): Boolean
              verify "an Int64 differs from an Int32 of another number" {
                (5, 6) == true
              }
            {
              return a != b;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var mismatches = run.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.MismatchedScalarEquality)
            .ToList();
        Assert.Equal(3, mismatches.Count);
        Assert.Contains(mismatches, d => d.Message.Contains("Integer", StringComparison.Ordinal)
            && d.Message.Contains("Int32", StringComparison.Ordinal));
        Assert.Contains(mismatches, d => d.Message.Contains("Integer", StringComparison.Ordinal)
            && d.Message.Contains("Decimal", StringComparison.Ordinal));
        Assert.Contains(mismatches, d => d.Message.Contains("Int64", StringComparison.Ordinal)
            && d.Message.Contains("Int32", StringComparison.Ordinal));
    }

    [Fact]
    public void ADecimalEqualsAWholeLiteral_StillVerifies()
    {
        WriteSource("decimal-literal.trulic", """
            module Test.DecimalLiteralGate

            pure DecimalVsWholeLiteral(a: Decimal): Boolean
              verify "a Decimal equals a whole literal" {
                (3.0) == true
              }
            {
              return a == 3;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        AssertAnalysisClean(run);
        Assert.Equal(VerificationState.Verified, Row(run, "equals_a_whole_literal").State);
    }

    private static void AssertAnalysisClean(VerifyRun run)
    {
        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    private static VerificationResult Row(VerifyRun run, string nameFragment) =>
        run.Results.Single(r =>
            r.EntryName.Contains(
                nameFragment.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase));

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);
}
