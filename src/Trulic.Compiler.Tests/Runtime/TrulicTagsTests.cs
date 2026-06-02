using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class TrulicTagsTests
{
    private sealed record PersonRecord(
        [property: TrulicTag("PII", Propagates = true)] string Email,
        [property: TrulicTag("Secret", Propagates = true, Blocks = new[] { "Logging" })] string Password,
        string Name);

    [Fact]
    public void Has_ReturnsTrueForTaggedProperty()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        Assert.True(TrulicTags.Has(person, "Email", "PII"));
    }

    [Fact]
    public void Has_ReturnsFalseForUntaggedProperty()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        Assert.False(TrulicTags.Has(person, "Name", "PII"));
    }

    [Fact]
    public void Has_ReturnsFalseForWrongTagName()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        Assert.False(TrulicTags.Has(person, "Email", "Secret"));
    }

    [Fact]
    public void Has_ReturnsFalseForUnknownProperty()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        Assert.False(TrulicTags.Has(person, "Unknown", "PII"));
    }

    [Fact]
    public void GetTags_ReturnsAllTagsForProperty()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        var tags = TrulicTags.GetTags(person, "Email");
        Assert.Single(tags);
        Assert.Equal("PII", tags[0].Name);
        Assert.True(tags[0].Propagates);
    }

    [Fact]
    public void GetTags_ReturnsBlocksMetadata()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        var tags = TrulicTags.GetTags(person, "Password");
        Assert.Single(tags);
        Assert.Equal("Secret", tags[0].Name);
        Assert.True(tags[0].Propagates);
        Assert.NotNull(tags[0].Blocks);
        Assert.Contains("Logging", tags[0].Blocks!);
    }

    [Fact]
    public void GetTags_ReturnsEmptyForUntaggedProperty()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        var tags = TrulicTags.GetTags(person, "Name");
        Assert.Empty(tags);
    }

    [Fact]
    public void GetTags_ReturnsEmptyForUnknownProperty()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        var tags = TrulicTags.GetTags(person, "DoesNotExist");
        Assert.Empty(tags);
    }

    [Fact]
    public void Has_ThrowsForNullObject()
    {
        Assert.Throws<ArgumentNullException>(() => TrulicTags.Has(null!, "Email", "PII"));
    }

    [Fact]
    public void GetTags_ThrowsForNullObject()
    {
        Assert.Throws<ArgumentNullException>(() => TrulicTags.GetTags(null!, "Email"));
    }

    [Fact]
    public void Has_ThrowsForNullPropertyName()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        Assert.Throws<ArgumentNullException>(() => TrulicTags.Has(person, null!, "PII"));
    }

    [Fact]
    public void Has_ThrowsForNullTagName()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        Assert.Throws<ArgumentNullException>(() => TrulicTags.Has(person, "Email", null!));
    }

    [Fact]
    public void GetTags_ThrowsForNullPropertyName()
    {
        var person = new PersonRecord("a@b.com", "secret", "Alice");
        Assert.Throws<ArgumentNullException>(() => TrulicTags.GetTags(person, null!));
    }
}
