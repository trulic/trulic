namespace Trulic.Compiler.CodeGen;

public static class DocVerificationStatus
{
    public const string Verify = "verify";
    public const string Forall = "forall";

    public const string Arrow = "arrow";

    private const char Sep = '\u0001';

    public static string KeyFor(string targetFunction, string claimKind, int line, int column) =>
        targetFunction + Sep + claimKind + Sep + line + ":" + column;
}
