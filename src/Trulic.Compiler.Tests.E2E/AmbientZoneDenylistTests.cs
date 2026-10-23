using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Ties the two guards on "this reads the machine's zone" (#795, ADR-0029).
/// <para>
/// <see cref="AmbientZone.IsRead"/> guards the code Trulic EMITS, at IL level.
/// The purity gate guards the C# an ADOPTER writes behind an <c>extern</c>.
/// They answer one question about one hazard, and they diverged: the gate
/// refused one route while the IL reading named seven.
/// </para>
/// <para>
/// BOTH halves are asserted by EXECUTION. A gate on a string certifies the
/// string. Every row below runs the real gate over a real extern.
/// </para>
/// </summary>
public class AmbientZoneDenylistTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "trulic-ambient-zone-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// One row for each route to the machine's zone: the member the IL gate
    /// sees, and the C# an adopter would write to reach it.
    /// </summary>
    public static TheoryData<string, string> Routes()
    {
        var data = new TheoryData<string, string>();
        foreach (var route in All) data.Add(route.Name, route.Body);
        return data;
    }

    /// <summary>Every route is refused for an adopter's extern, by the real
    /// gate rather than by a string in a file.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public void EveryRoute_IsRefusedForAnExtern(string name, string body)
    {
        Assert.NotEmpty(name);

        var run = RunExtern(body);

        Assert.Contains(run.Diagnostics, d => d.Code == DiagnosticCodes.ImpureExternImplementation);
    }

    /// <summary>The same routes, refused by the IL predicate that guards
    /// EMITTED code.</summary>
    [Fact]
    public void EveryRoute_IsRefusedByTheIlPredicate()
    {
        foreach (var route in All)
            Assert.True(AmbientZone.IsRead(route.Member), $"{route.Name} is not refused");
    }

    /// <summary>
    /// Neither guard is vacuously strict. A pure extern that names the same
    /// types is accepted. An ordinary member of those types is not refused by
    /// the predicate. So the sweeps above assert something.
    /// </summary>
    [Fact]
    public void AZoneFreeExtern_IsAccepted()
    {
        var run = RunExtern(
            "return System.BitConverter.GetBytes("
            + "new System.DateTimeOffset(2026, 1, 1, 0, 0, 0, System.TimeSpan.Zero)"
            + ".AddDays(1).Ticks);");

        Assert.DoesNotContain(
            run.Diagnostics, d => d.Code == DiagnosticCodes.ImpureExternImplementation);
    }

    [Theory]
    [InlineData(typeof(System.DateTime), nameof(System.DateTime.AddDays))]
    [InlineData(typeof(DateTimeOffset), nameof(DateTimeOffset.AddDays))]
    [InlineData(typeof(DateTimeOffset), "get_UtcDateTime")]
    public void AnOrdinaryMember_IsNotRefusedByTheIlPredicate(Type declaring, string name)
    {
        var member = declaring
            .GetMember(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .OfType<MethodBase>()
            .First();

        Assert.False(AmbientZone.IsRead(member));
    }

    private sealed record Route(string Name, MethodBase Member, string Body);

    /// <summary>
    /// Every route to the machine's zone. Each row names a symbol the denylist
    /// carries, except the last two: those spell one route — the PROMOTION of a
    /// zone-less value to an instant — which the gate owns in tier 2b because
    /// the denylist can express neither spelling.
    /// </summary>
    private static readonly Route[] All =
    [
        new("TimeZoneInfo.Local", Method(typeof(TimeZoneInfo), "get_Local"),
            "return System.Text.Encoding.UTF8.GetBytes(System.TimeZoneInfo.Local.Id);"),
        new("System.DateTime.Now", Method(typeof(System.DateTime), "get_Now"),
            "return System.BitConverter.GetBytes(System.DateTime.Now.Ticks);"),
        new("System.DateTime.Today", Method(typeof(System.DateTime), "get_Today"),
            "return System.BitConverter.GetBytes(System.DateTime.Today.Ticks);"),
        new("DateTimeOffset.Now", Method(typeof(DateTimeOffset), "get_Now"),
            "return System.BitConverter.GetBytes(System.DateTimeOffset.Now.Ticks);"),
        new("System.DateTime.ToLocalTime", Method(typeof(System.DateTime), "ToLocalTime"),
            "return System.BitConverter.GetBytes(new System.DateTime(2026, 1, 1).ToLocalTime().Ticks);"),
        new("System.DateTime.ToUniversalTime", Method(typeof(System.DateTime), "ToUniversalTime"),
            "return System.BitConverter.GetBytes(new System.DateTime(2026, 1, 1).ToUniversalTime().Ticks);"),
        new("DateTimeOffset.ToLocalTime", Method(typeof(DateTimeOffset), "ToLocalTime"),
            "return System.BitConverter.GetBytes(System.DateTimeOffset.UnixEpoch.ToLocalTime().Ticks);"),
        new("DateTimeOffset.LocalDateTime", Method(typeof(DateTimeOffset), "get_LocalDateTime"),
            "return System.BitConverter.GetBytes(System.DateTimeOffset.UnixEpoch.LocalDateTime.Ticks);"),
        new("DateTimeOffset promotion, explicit",
            typeof(DateTimeOffset).GetConstructor([typeof(System.DateTime)])!,
            "return System.BitConverter.GetBytes(new System.DateTimeOffset(new System.DateTime(2026, 1, 1)).Ticks);"),
        new("DateTimeOffset promotion, inserted", Method(typeof(DateTimeOffset), "op_Implicit"),
            "System.DateTimeOffset o = new System.DateTime(2026, 1, 1); return System.BitConverter.GetBytes(o.Ticks);"),
    ];

    private static MethodInfo Method(Type declaring, string name) =>
        declaring.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .First(m => m.Name == name
                && (name != "op_Implicit"
                    || m.GetParameters()[0].ParameterType == typeof(System.DateTime)));

    private VerifyRun RunExtern(string body)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(
            Path.Combine(_root, "M.trulic"),
            "extern module Test.Ext impl \"M.impl.cs\"\n\npublic extern Run(data: Bytes): Bytes\n");
        File.WriteAllText(
            Path.Combine(_root, "M.impl.cs"),
            "using Trulic.Runtime;\nnamespace Test.Ext;\npublic static partial class ExtFunctions\n{\n"
            + "    public static partial TrulicBytes Run(TrulicBytes data)\n    {\n"
            + $"        {body}\n    }}\n}}\n");
        return VerifyRunner.Run(_root);
    }
}
