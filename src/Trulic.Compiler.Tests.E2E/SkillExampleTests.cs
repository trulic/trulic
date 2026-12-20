namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The adopter skill shows a host program that calls the module it shows. The
/// program must compile against the C# the emitter produces for that module and
/// print what the rule gives, so the skill cannot teach a generated surface that
/// no longer exists. The module's own rows run under
/// <see cref="DocsSnippetsCompilationTests"/>.
/// </summary>
public class SkillExampleTests
{
    [Fact]
    public void HostProgram_CallsTheSkillModule()
    {
        var skill = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "skills", "trulic", "SKILL.md"))
            .Replace("\r\n", "\n");
        var module = ReadmeExampleTests.FencedBlock(skill, "trulic emit", 0);
        var program = ReadmeExampleTests.FencedBlock(skill, "csharp", 0);

        var printed = ReadmeExampleTests.RunHostProgram(ReadmeExampleTests.Emitted(module), program);

        // A basket of 49.99 is below the 50.00 threshold, and the promised instant has passed.
        Assert.Equal("fee 4.9\nTrue", printed.Replace("\r\n", "\n").TrimEnd('\n'));
    }
}
