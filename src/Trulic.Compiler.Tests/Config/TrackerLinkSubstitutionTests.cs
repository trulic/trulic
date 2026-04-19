using Trulic.Compiler.Config;

namespace Trulic.Compiler.Tests.Config;

public class TrackerLinkSubstitutionTests
{
    private static readonly Dictionary<string, string> GhTrackers = new()
    {
        ["GH"] = "https://github.com/trulic/trulic/issues/{id}",
    };

    // -------------------------------------------------------------------------
    // Apply — basic substitution
    // -------------------------------------------------------------------------

    [Fact]
    public void Apply_EmptyTrackers_ReturnsOriginal()
    {
        var result = TrackerLinkSubstitution.Apply("See GH-123 for details", new Dictionary<string, string>());
        Assert.Equal("See GH-123 for details", result);
    }

    [Fact]
    public void Apply_MatchingPrefix_ProducesMarkdownLink()
    {
        var result = TrackerLinkSubstitution.Apply("See GH-123 for details", GhTrackers);
        Assert.Equal("See [GH-123](https://github.com/trulic/trulic/issues/123) for details", result);
    }

    [Fact]
    public void Apply_MultipleMatches_SubstitutesAll()
    {
        var result = TrackerLinkSubstitution.Apply("GH-1 and GH-2 and GH-99", GhTrackers);
        Assert.Equal(
            "[GH-1](https://github.com/trulic/trulic/issues/1) and " +
            "[GH-2](https://github.com/trulic/trulic/issues/2) and " +
            "[GH-99](https://github.com/trulic/trulic/issues/99)",
            result);
    }

    [Fact]
    public void Apply_UnknownPrefix_PassesThrough()
    {
        var result = TrackerLinkSubstitution.Apply("See JIRA-42 for details", GhTrackers);
        Assert.Equal("See JIRA-42 for details", result);
    }

    [Fact]
    public void Apply_MixedPrefixes_OnlySubstitutesConfigured()
    {
        var result = TrackerLinkSubstitution.Apply("GH-1 and JIRA-42 together", GhTrackers);
        Assert.Equal("[GH-1](https://github.com/trulic/trulic/issues/1) and JIRA-42 together", result);
    }

    [Fact]
    public void Apply_AlreadyLinked_NotDoubleWrapped()
    {
        // Already inside Markdown link brackets — should not be replaced
        var result = TrackerLinkSubstitution.Apply("[GH-123](https://example.com)", GhTrackers);
        // The existing link text [GH-123] is excluded by the lookbehind (?<!\[)
        Assert.Equal("[GH-123](https://example.com)", result);
    }

    [Fact]
    public void Apply_TemplateIdReplacement_InsertsCorrectId()
    {
        var trackers = new Dictionary<string, string>
        {
            ["PROJ"] = "https://jira.example.com/browse/PROJ-{id}",
        };
        var result = TrackerLinkSubstitution.Apply("Fix for PROJ-456.", trackers);
        Assert.Equal("Fix for [PROJ-456](https://jira.example.com/browse/PROJ-456).", result);
    }

    [Fact]
    public void Apply_NoMatchInText_ReturnsOriginal()
    {
        var result = TrackerLinkSubstitution.Apply("No references here.", GhTrackers);
        Assert.Equal("No references here.", result);
    }

    [Fact]
    public void Apply_ReferenceInRationale_SubstitutesCorrectly()
    {
        var text = "This module implements GH-100 from the backlog.";
        var result = TrackerLinkSubstitution.Apply(text, GhTrackers);
        Assert.Contains("[GH-100](https://github.com/trulic/trulic/issues/100)", result);
    }

    // -------------------------------------------------------------------------
    // LooksLikeTrackerRef
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("GH-123", true, "GH")]
    [InlineData("JIRA-42", true, "JIRA")]
    [InlineData("PROJ-1", true, "PROJ")]
    public void LooksLikeTrackerRef_TrackerPattern_ReturnsTrue(string input, bool expected, string expectedPrefix)
    {
        var result = TrackerLinkSubstitution.LooksLikeTrackerRef(input, out var prefix);
        Assert.Equal(expected, result);
        Assert.Equal(expectedPrefix, prefix);
    }

    [Theory]
    [InlineData("plain-text")]
    [InlineData("GH-123 and more")]
    [InlineData("some GH-123")]
    [InlineData("123")]
    [InlineData("")]
    public void LooksLikeTrackerRef_NonTrackerPattern_ReturnsFalse(string input)
    {
        var result = TrackerLinkSubstitution.LooksLikeTrackerRef(input, out var prefix);
        Assert.False(result);
        Assert.Null(prefix);
    }
}
