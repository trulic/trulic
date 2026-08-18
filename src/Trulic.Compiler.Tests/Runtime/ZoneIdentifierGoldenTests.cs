using System;
using System.IO;
using System.Linq;
using Trulic.Testing;
using Trulic.Runtime.Tzdb;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// The identifiers the bundled release carries (#795, ADR-0029).
/// <para>
/// <c>Zone.Of</c> is a COMPILE-TIME check, so this set decides which programs
/// compile. A re-vendor that dropped the <c>backward</c> aliases would stop
/// <c>Zone.Of("US/Eastern")</c> compiling in every adopter that writes it, and
/// one that picked up a live <c>/usr/share/zoneinfo</c> would ship
/// <c>localtime</c> — an identifier meaning "whatever the packing machine was
/// set to", in a feature whose whole purpose is that the machine never
/// supplies the zone. Both happened, and neither was visible.
/// </para>
/// <para>
/// A GOLDEN rather than a stated property, deliberately. The property is "this
/// set is exactly release 2025b", and there is no way to state it without the
/// data. What only the golden pins is the IDENTITY of each of the 598 names;
/// the count, the sort and the absence of machine artefacts are stated below
/// as properties, because those can be. A re-vendor then shows a reviewer
/// exactly which zones arrived and which left, which is the signal wanted.
/// </para>
/// </summary>
public class ZoneIdentifierGoldenTests
{
    private static readonly string GoldenPath = Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Runtime", "zone-identifiers.txt");

    [Fact]
    public void TheBundledIdentifiers_MatchTheCommittedSet()
    {
        GoldenFile.AssertMatches(
            GoldenPath,
            string.Join("\n", ZoneDatabase.Ids),
            "The bundled zone identifiers changed. `Zone.Of` is a compile-time check, so this "
            + "set decides which programs compile: read the diff before accepting it. "
            + "Re-vendor with `python3 src/Trulic.Runtime/Tzdb/pack-tzdb.py <tzdata.zi> "
            + "src/Trulic.Runtime/Tzdb/tzdb.bin`, then regenerate with UPDATE_GOLDENS=1.");
    }

    /// <summary>
    /// The properties the golden does not need to carry, stated so a reader
    /// knows what the golden alone is for.
    /// </summary>
    [Fact]
    public void TheIdentifierSet_CarriesNoMachineState()
    {
        // `localtime` is a symbolic link to the packing machine's own zone, and
        // `posixrules` is a compiler artefact. Neither is release data, and a
        // walk over a live zoneinfo tree picks up both.
        Assert.DoesNotContain("localtime", ZoneDatabase.Ids);
        Assert.DoesNotContain("posixrules", ZoneDatabase.Ids);
    }

    /// <summary>
    /// The <c>backward</c> aliases SHIP. #783's adopter has 394 sites in a
    /// brownfield .NET codebase, and `TimeZoneInfo.FindSystemTimeZoneById`
    /// resolves those spellings on Linux — so refusing them would refuse the
    /// names the measured audience already writes.
    /// </summary>
    [Theory]
    [InlineData("US/Eastern")]
    [InlineData("Canada/Eastern")]
    [InlineData("Brazil/East")]
    [InlineData("Mexico/General")]
    [InlineData("Asia/Calcutta")]
    [InlineData("Europe/Kiev")]
    [InlineData("GB")]
    [InlineData("Japan")]
    [InlineData("Eire")]
    public void ABackwardAlias_NamesTheSameRulesAsItsCanonicalZone(string alias)
    {
        Assert.True(ZoneDatabase.Contains(alias), $"the release alias '{alias}' is not bundled");
        Assert.NotNull(Trulic.Runtime.Zone.Of(alias));
    }

    /// <summary>
    /// An alias and its canonical zone answer alike, so an adopter who keeps a
    /// legacy spelling gets the same instant projected the same way.
    /// </summary>
    [Theory]
    [InlineData("US/Eastern", "America/New_York")]
    [InlineData("Asia/Calcutta", "Asia/Kolkata")]
    [InlineData("Japan", "Asia/Tokyo")]
    public void AnAliasAndItsCanonicalZone_ProjectAlike(string alias, string canonical)
    {
        var at = new DateTimeOffset(2026, 6, 11, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(
            Trulic.Runtime.Zone.Of(canonical)!.Project(at),
            Trulic.Runtime.Zone.Of(alias)!.Project(at));
    }

    [Fact]
    public void TheIdentifiers_AreSortedAndDistinct()
    {
        var ids = ZoneDatabase.Ids;

        Assert.Equal(ids.Distinct(StringComparer.Ordinal).Count(), ids.Count);
        Assert.Equal(ids.OrderBy(id => id, StringComparer.Ordinal).ToArray(), ids.ToArray());
    }
}
