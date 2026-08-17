using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Ties the two readings of "this reads the machine's zone" (#795, ADR-0029).
/// <para>
/// <see cref="AmbientZone.IsRead"/> guards the code Trulic EMITS, at IL level.
/// <c>BannedSymbols.txt</c> guards the C# an ADOPTER writes behind an
/// <c>extern</c>. They answer one question about one hazard, and they diverged:
/// the denylist named one route while the IL reading named seven, and the
/// weaker one guarded the surface ADR-0029's machine-independence claim is
/// actually about.
/// </para>
/// <para>
/// The two sides come from different subjects — one a C# predicate, one a data
/// file — so neither can be extended without the other noticing.
/// </para>
/// </summary>
public class AmbientZoneDenylistTests
{
    /// <summary>
    /// The routes the IL predicate names, probed by asking it about the real
    /// reflected members rather than by restating its source.
    /// </summary>
    public static TheoryData<string, string> RoutesTheIlGateRefuses()
    {
        var data = new TheoryData<string, string>();
        foreach (var (member, entry) in Routes())
            data.Add(Describe(member), entry);
        return data;
    }

    /// <summary>
    /// Every route the IL gate refuses is also refused for an adopter's
    /// extern — either by a denylist entry, or by the gate's tier-2b rule for
    /// the conversion the compiler inserts, which carries no name to ban.
    /// </summary>
    [Theory]
    [MemberData(nameof(RoutesTheIlGateRefuses))]
    public void EveryRouteTheIlGateRefuses_IsRefusedForAnExternToo(string route, string entry)
    {
        Assert.NotEmpty(route);

        if (entry == InsertedByTheCompiler)
        {
            // `PurityGateTests.ImpureApi_FiresTrulic3011_NamingTheApi` runs the
            // real gate over this one; it has no symbol for the denylist to
            // carry, so its absence here is the correct answer.
            Assert.DoesNotContain("op_Implicit", DenylistEntries());
            return;
        }

        Assert.Contains(entry, DenylistEntries());
    }

    /// <summary>
    /// The predicate really does refuse each route. Without this the sweep
    /// above would pass on a list nobody checks against the predicate.
    /// </summary>
    [Fact]
    public void TheIlPredicate_RefusesEveryRouteListedHere()
    {
        foreach (var (member, _) in Routes())
            Assert.True(AmbientZone.IsRead(member), $"{Describe(member)} is not refused");
    }

    /// <summary>
    /// The predicate is not vacuously permissive: an ordinary member of the
    /// same types is NOT refused, so the sweep asserts something.
    /// </summary>
    [Theory]
    [InlineData(typeof(DateTime), nameof(DateTime.AddDays))]
    [InlineData(typeof(DateTimeOffset), nameof(DateTimeOffset.AddDays))]
    [InlineData(typeof(DateTimeOffset), "get_UtcDateTime")]
    public void AnOrdinaryMember_IsNotRefused(Type declaring, string name)
    {
        var member = declaring.GetMember(
            name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .OfType<MethodBase>()
            .First();

        Assert.False(AmbientZone.IsRead(member));
    }

    private const string InsertedByTheCompiler = "(no symbol — the compiler inserts it)";

    /// <summary>
    /// One row per host-zone route: the member the IL gate sees, and the
    /// denylist entry that refuses the same route in adopter C#.
    /// </summary>
    private static IEnumerable<(MethodBase Member, string Entry)> Routes()
    {
        yield return (Method(typeof(TimeZoneInfo), "get_Local"), "T:System.TimeZoneInfo");
        yield return (Method(typeof(DateTime), "ToLocalTime"), "M:System.DateTime.ToLocalTime");
        yield return (Method(typeof(DateTime), "ToUniversalTime"), "M:System.DateTime.ToUniversalTime");
        yield return (Method(typeof(DateTimeOffset), "ToLocalTime"), "M:System.DateTimeOffset.ToLocalTime");
        yield return (Method(typeof(DateTimeOffset), "get_LocalDateTime"), "P:System.DateTimeOffset.LocalDateTime");
        yield return (Method(typeof(DateTime), "get_Now"), "P:System.DateTime.Now");
        yield return (
            typeof(DateTimeOffset).GetConstructor([typeof(DateTime)])!,
            "M:System.DateTimeOffset.#ctor(System.DateTime)");
        yield return (
            Method(typeof(DateTimeOffset), "op_Implicit"),
            InsertedByTheCompiler);
    }

    private static MethodInfo Method(Type declaring, string name) =>
        declaring.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .First(m => m.Name == name && (name != "op_Implicit"
                || m.GetParameters()[0].ParameterType == typeof(DateTime)));

    private static string Describe(MethodBase member) =>
        $"{member.DeclaringType!.Name}.{member.Name}";

    private static string[] DenylistEntries() => Denylist.Value;

    private static readonly Lazy<string[]> Denylist = new(() =>
        File.ReadAllLines(DenylistPath())
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToArray());

    private static string DenylistPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var path = Path.Combine(
            dir!.FullName, "src", "Trulic.Verification", "Purity", "BannedSymbols.txt");
        Assert.True(File.Exists(path), $"denylist not found at {path}");
        return path;
    }
}
