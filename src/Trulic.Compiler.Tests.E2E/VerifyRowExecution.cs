using System.Reflection;
using System.Threading;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The outcome a verify row reports through its run context.</summary>
internal enum VerifyOutcome { None, Pass, Fail, Unverified, Refused }

/// <summary>
/// The verify rows an emitted assembly carries. A test that only compiles the
/// manifest proves the rows are legal C#; running them proves the predicate
/// reached the emitted text and still decides.
/// </summary>
internal static class EmittedManifest
{
    /// <summary>Each module emits its own manifest, so a project of several
    /// modules carries the rows of every one.</summary>
    public static IReadOnlyList<VerifyEntry> EntriesIn(Assembly assembly)
    {
        var manifestTypes = assembly.GetTypes()
            .Where(t => t.Name == "__TrulicVerificationManifest")
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(manifestTypes);
        var all = new List<VerifyEntry>();
        foreach (var manifestType in manifestTypes)
        {
            var field = manifestType.GetField("VerifyEntries", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(field);
            var entries = (IReadOnlyList<VerifyEntry>)field!.GetValue(null)!;
            Assert.NotNull(entries);
            all.AddRange(entries);
        }
        return all;
    }
}

/// <summary>
/// Captures the single outcome each verify <c>Run</c> delegate reports. Verify
/// inputs are synthetic and deterministic, so the capability defaults are fixed
/// constants.
/// </summary>
internal sealed class RecordingRunContext : IVerificationRunContext
{
    private readonly bool _capturesBindings;

    public RecordingRunContext(bool capturesBindings = false) => _capturesBindings = capturesBindings;

    public VerifyOutcome Outcome { get; private set; } = VerifyOutcome.None;
    public string? Actual { get; private set; }
    public string? Expected { get; private set; }
    public string? Message { get; private set; }

    public DateTimeOffset Now => DateTimeOffset.UnixEpoch;
    public Guid CauseId => Guid.Empty;
    public Trulic.Runtime.Collation Collation => Trulic.Runtime.Collation.Ordinal;
    public ulong Seed => 0;
    public CancellationToken CancellationToken => default;
    public bool CapturesBindings => _capturesBindings;
    public List<BindingValue> Bindings { get; } = [];

    public void Pass() => Outcome = VerifyOutcome.Pass;

    public void Fail(string actual, string expected, string? message = null)
    {
        Outcome = VerifyOutcome.Fail;
        Actual = actual;
        Expected = expected;
        Message = message;
    }

    public void Unverified(string reason) { Outcome = VerifyOutcome.Unverified; Message = reason; }
    public void Refused(string reason) { Outcome = VerifyOutcome.Refused; Message = reason; }
    public void RecordBranch(int branchId, int outcomeId) { }
    public void RecordBinding(int bindingId, string name, string renderedValue, string[] tags) =>
        Bindings.Add(new BindingValue(bindingId, name, renderedValue, tags));
    public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities) => -1;
    public void ExitCall(int call, int stage, int line, CallExit exit, object? value) { }

    public override string ToString() =>
        $"{Outcome} (actual={Actual}, expected={Expected}, message={Message})";
}
