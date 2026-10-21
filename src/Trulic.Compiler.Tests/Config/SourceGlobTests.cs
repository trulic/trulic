using Trulic.Compiler.Config;

namespace Trulic.Compiler.Tests.Config;

/// <summary>
/// The exclude-glob dialect (#922): <c>**</c>, <c>*</c> and <c>?</c> over
/// root-relative <c>/</c> paths, case-sensitive, no negation.
/// </summary>
public class SourceGlobTests
{
    private static SourceGlob Parse(string pattern)
    {
        var glob = SourceGlob.TryParse(pattern, out var error);
        Assert.True(glob is not null, $"'{pattern}' did not parse: {error}");
        return glob!;
    }

    [Theory]
    [InlineData("samples/bad/**", "samples/bad/X.trulic", true)]
    [InlineData("samples/bad/**", "samples/bad/deep/er/X.trulic", true)]
    [InlineData("samples/bad/**", "samples/badder/X.trulic", false)]
    [InlineData("samples/bad/**", "samples/X.trulic", false)]
    [InlineData("**/fixtures/**", "fixtures/X.trulic", true)]
    [InlineData("**/fixtures/**", "src/a/fixtures/b/X.trulic", true)]
    [InlineData("**/fixtures/**", "src/a/fixture/X.trulic", false)]
    [InlineData("**/*.trulic", "X.trulic", true)]
    [InlineData("**/*.trulic", "a/b/X.trulic", true)]
    [InlineData("src/*.Tests/**", "src/Trulic.Cli.Tests/A.trulic", true)]
    [InlineData("src/*.Tests/**", "src/Trulic.Cli/A.trulic", false)]
    [InlineData("*.trulic", "X.trulic", true)]
    [InlineData("*.trulic", "a/X.trulic", false)]
    [InlineData("a/?.trulic", "a/X.trulic", true)]
    [InlineData("a/?.trulic", "a/XY.trulic", false)]
    [InlineData("a/?.trulic", "a//.trulic", false)]
    [InlineData("a/*b*c", "a/xxbyyc", true)]
    [InlineData("a/*b*c", "a/xxbyyd", false)]
    [InlineData("a/*", "a/b/c", false)]
    [InlineData("a/**/c", "a/c", true)]
    [InlineData("a/**/c", "a/b/b/c", true)]
    [InlineData("a/**/c", "a/b/b/d", false)]
    [InlineData("Samples/**", "samples/X.trulic", false)]
    [InlineData("samples/**", "Samples/X.trulic", false)]
    [InlineData("a/X.trulic", "a/X.trulic", true)]
    [InlineData("a/X.trulic", "a/x.trulic", false)]
    public void IsMatch_FollowsTheDialect(string pattern, string path, bool expected) =>
        Assert.Equal(expected, Parse(pattern).IsMatch(path));

    [Theory]
    [InlineData("", "is empty")]
    [InlineData("!samples/**", "starts with '!', and exclude globs have no negation")]
    [InlineData("/samples/**", "starts with '/'; write it relative to the root")]
    [InlineData("samples\\bad", "contains '\\'; separate path segments with '/'")]
    [InlineData("samples//bad", "has an empty path segment")]
    [InlineData("samples/", "has an empty path segment")]
    [InlineData("./samples", "has a '.' segment")]
    [InlineData("../samples", "has a '..' segment")]
    [InlineData("samples/**bad", "puts '**' inside a segment; '**' must be a whole segment")]
    public void TryParse_RefusesWhatTheDialectLacks(string pattern, string expected)
    {
        var glob = SourceGlob.TryParse(pattern, out var error);

        Assert.Null(glob);
        Assert.Equal(expected, error);
    }

    [Fact]
    public void Pattern_IsTheTextAsWritten() =>
        Assert.Equal("src/*.Tests/**", Parse("src/*.Tests/**").ToString());
}
