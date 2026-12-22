namespace Trulic.Verification;

/// <summary>Optional benchmark observation. Scopes follow work into parallel discharges and variant runs.</summary>
internal abstract class VerificationWork
{
    internal static readonly AsyncLocal<VerificationWork?> Current = new();

    internal abstract IDisposable Scope(string phase);
    internal abstract void Count(string operation, int count = 1);
    internal abstract Action<object?[]> StartComparison();
    internal abstract void Call(string function, object?[] arguments, int capabilityCount, bool evaluator = false);
}
