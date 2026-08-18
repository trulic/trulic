using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Runtime;
using Trulic.Runtime.Tzdb;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Where a zone answer comes from (#795, ADR-0029).
/// <para>
/// Purity closes the ambient-zone hole: a <c>pure</c> rule cannot reach the
/// clock, and a <c>Zone</c> arrives as a parameter. It does not close the
/// data-version hole. The host reads zone data from the operating system, and
/// it names zones differently on each platform, so two machines disagree while
/// both rules stay pure. <c>Trulic.Runtime</c> therefore ships the data.
/// </para>
/// <para>
/// <c>HostInstantAcceptanceTests.EmittedSupportClass_CallsNothingThatReadsTheMachineZone</c>
/// asks the same question of one emitted class. This asks it of the whole
/// runtime assembly, which is the widening #795 calls for.
/// </para>
/// </summary>
public class ZoneDataProvenanceTests
{
    private static readonly Assembly Runtime = typeof(Zone).Assembly;

    /// <summary>
    /// The acceptance from #795. Every method of the runtime is walked, and
    /// the walk follows the runtime's own calls, so a helper that reached
    /// <c>TimeZoneInfo</c> two hops away fails here as loudly as a direct call.
    /// </summary>
    [Fact]
    public void TheRuntime_ReachesNoHostZoneData()
    {
        var offenders = ReachableCallees(RuntimeMethods())
            .Where(AmbientZone.IsRead)
            .Select(m => $"{m.DeclaringType!.FullName}.{m.Name}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Empty(offenders);
    }

    /// <summary>
    /// The sweep above is a claim about a walk, so the walk has to be able to
    /// fail. This feeds it a method that DOES read the machine's zone and
    /// asserts the same predicate names it.
    /// </summary>
    [Fact]
    public void TheSweep_NamesAMethodThatDoesReadTheMachineZone()
    {
        var offenders = ReachableCallees([typeof(Bait).GetMethod(nameof(Bait.AsksTheMachine))!])
            .Where(AmbientZone.IsRead)
            .Select(m => m.Name)
            .ToList();

        Assert.Contains("get_Local", offenders);
    }

    /// <summary>
    /// <c>Zone.Utc</c> and <c>Zone.FixedOffset</c> are total AND
    /// machine-independent, and #795 asks for that pinned: neither reads the
    /// bundled release, so a rule that states an offset outright does not
    /// depend on a data version at all.
    /// </summary>
    [Fact]
    public void UtcAndFixedOffset_ReachNoBundledData()
    {
        var reached = ReachedTypes(
            typeof(Zone).GetProperty(nameof(Zone.Utc))!.GetGetMethod()!,
            typeof(Zone).GetMethod(nameof(Zone.FixedOffset))!);

        Assert.DoesNotContain(typeof(ZoneDatabase), reached);
        Assert.DoesNotContain(typeof(ZoneRules), reached);

        // Not vacuous: the same walk from `Zone.Of` does reach the database.
        Assert.Contains(typeof(ZoneDatabase), ReachedTypes(typeof(Zone).GetMethod(nameof(Zone.Of))!));
    }

    /// <summary>The blob states the release it was vendored from, and the
    /// verification manifest reports that string.</summary>
    [Fact]
    public void TheBundledData_NamesItsRelease()
    {
        Assert.Matches(@"^\d{4}[a-z]$", ZoneDatabase.Version);
    }

    private static List<Type> ReachedTypes(params MethodBase[] roots) =>
        ReachableCallees(roots)
            .Select(m => m.DeclaringType!)
            .Where(t => t is not null)
            .Distinct()
            .ToList();

    private static IEnumerable<MethodBase> RuntimeMethods() =>
        Runtime.GetTypes().SelectMany(IlProbe.DeclaredMethodsDeep);

    /// <summary>
    /// Every method reachable from <paramref name="roots"/>, following calls
    /// that stay inside the runtime assembly and reporting every call that
    /// leaves it. A gate over one class cannot see a helper one hop away, and
    /// that is exactly what "widened past the parse support class" means.
    /// </summary>
    private static IEnumerable<MethodBase> ReachableCallees(IEnumerable<MethodBase> roots)
    {
        var seen = new HashSet<MethodBase>();
        var queue = new Queue<MethodBase>(roots);
        while (queue.Count > 0)
        {
            var method = queue.Dequeue();
            foreach (var callee in IlProbe.Callees(method))
            {
                if (!seen.Add(callee)) continue;
                yield return callee;
                if (callee.DeclaringType?.Assembly == Runtime || callee.DeclaringType?.Assembly == method.DeclaringType?.Assembly)
                    queue.Enqueue(callee);
            }
        }
    }

    /// <summary>A method that reads the machine's zone, so the sweep above has
    /// something it must catch.</summary>
    private static class Bait
    {
        public static string AsksTheMachine() => TimeZoneInfo.Local.Id;
    }
}
