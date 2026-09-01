using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The test classes xunit's own discovery finds in an assembly.
/// </summary>
/// <remarks>
/// <b>Asking the runner, not a second reading of it.</b>
/// <see cref="GateProvenanceAudit.TestClasses"/> reads an attribute and infers
/// what xunit would do with it. That inference is right today and cannot say so
/// on its own: a fact whose discoverer yields nothing leaves the run rather than
/// failing, and a suite that drops a test reports the same green as a suite that
/// passes it. This runs <see cref="XunitTestFrameworkDiscoverer"/> — the type
/// the runner itself uses — so the two readings can be crossed instead of one
/// standing for both.
/// <para>
/// <b>What it does not reproduce, measured rather than assumed.</b> The runner
/// passes its own discovery options and this passes an empty set. Empty is not
/// "no options": xunit asks for each by name and applies its own default where
/// the value is absent. It asks for four — <c>SynchronousMessageReporting</c>,
/// <c>MethodDisplay</c>, <c>MethodDisplayOptions</c> and
/// <c>PreEnumerateTheories</c>. Only the last changes what discovery yields,
/// and it changes the number of CASES rather than the set of CLASSES, which is
/// the side
/// <c>GateProvenanceAuditTests.TheDerivation_FindsWhatXunitItselfDiscovers</c>
/// crosses. Two of the four take a string, and a string naming no member of the
/// enum behind it yields no class at all — which that gate reports, because it
/// asserts the discovered set is not empty. This repository commits no
/// <c>xunit.runner.json</c> and no <c>.runsettings</c>, so nothing outside the
/// runner sets any of them.
/// </para>
/// <para>
/// Every type named here is public xunit surface, so a version that moves one
/// fails the BUILD rather than this gate.
/// </para>
/// </remarks>
internal static class XunitDiscovery
{
    public static IReadOnlyList<string> TestClassNames(Assembly assembly)
    {
        using var sink = new Collector();
        using var source = new NoSourceInformation();
        using var discoverer = new XunitTestFrameworkDiscoverer(
            Reflector.Wrap(assembly), source, new NullMessageSink());

        discoverer.Find(includeSourceInformation: false, sink, new EmptyOptions());

        if (!sink.Finished.Wait(TimeSpan.FromMinutes(2)))
        {
            throw new InvalidOperationException(
                "xunit's discovery did not finish, so the set it finds is unknown rather than "
                + "empty. An empty answer here would read as 'the runner runs nothing'.");
        }

        return sink.Cases
            .Select(testCase => testCase.TestMethod.TestClass.Class.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    private sealed class Collector : LongLivedMarshalByRefObject, IMessageSink, IDisposable
    {
        public readonly List<ITestCase> Cases = [];
        public readonly ManualResetEventSlim Finished = new(initialState: false);

        public bool OnMessage(IMessageSinkMessage message)
        {
            if (message is ITestCaseDiscoveryMessage found) Cases.Add(found.TestCase);
            if (message is IDiscoveryCompleteMessage) Finished.Set();
            return true;
        }

        public void Dispose() => Finished.Dispose();
    }

    /// <summary>Source positions are not part of the question asked here.</summary>
    private sealed class NoSourceInformation : LongLivedMarshalByRefObject, ISourceInformationProvider
    {
        public ISourceInformation GetSourceInformation(ITestCase testCase) => new SourceInformation();

        public void Dispose() { }
    }

    private sealed class EmptyOptions : LongLivedMarshalByRefObject, ITestFrameworkDiscoveryOptions
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        public TValue GetValue<TValue>(string name) =>
            _values.TryGetValue(name, out var value) && value is TValue typed ? typed : default!;

        public void SetValue<TValue>(string name, TValue value) => _values[name] = value;
    }
}
