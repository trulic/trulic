namespace Trulic.Verification;

/// <summary>Optional benchmark observation. Scopes follow work into parallel discharges and variant runs.</summary>
internal abstract class VerificationWork
{
    [ThreadStatic]
    private static VerificationWork? _threadCurrent;

    internal static readonly AsyncLocal<VerificationWork?> Current = new(OnCurrentChanged);

    private static void OnCurrentChanged(AsyncLocalValueChangedArgs<VerificationWork?> change)
    {
        _threadCurrent = change.CurrentValue;
    }

    internal static VerificationWork? Active => _threadCurrent;

    internal abstract IDisposable Scope(string phase);
    internal abstract void Count(string operation, int count = 1);
    internal virtual void Decision(string target, string reason, int? consumer = null, int? source = null) => Count(reason);
    internal abstract Action<object?[]> StartComparison();
    internal abstract void Call(string function, object?[] arguments, int capabilityCount, bool evaluator = false);
}
