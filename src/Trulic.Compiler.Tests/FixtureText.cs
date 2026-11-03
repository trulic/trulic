namespace Trulic.Compiler.Tests;

internal static class FixtureText
{
    public static string ReplaceOnce(this string source, string before, string after)
    {
        source = source.ReplaceLineEndings("\n");
        before = before.ReplaceLineEndings("\n");
        after = after.ReplaceLineEndings("\n");
        Assert.Equal(1, source.Split(before, StringSplitOptions.None).Length - 1);
        return source.Replace(before, after, StringComparison.Ordinal);
    }
}
