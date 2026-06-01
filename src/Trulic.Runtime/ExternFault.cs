using System.Diagnostics.CodeAnalysis;

namespace Trulic.Runtime;

public abstract record ExternFault
{
    private ExternFault() { }

    [SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Matches generated union/error variant naming.")]
    public sealed record Unexpected_(string Extern, string ExceptionType, string Detail) : ExternFault;

    public static ExternFault Unexpected(string externName, string exceptionType, string detail) =>
        new Unexpected_(externName, exceptionType, detail);
}
