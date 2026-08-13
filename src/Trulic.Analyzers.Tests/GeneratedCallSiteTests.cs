using Trulic.SourceGenerator;

namespace Trulic.Analyzers.Tests;

/// <summary>
/// The rule's only load-bearing constant. The analyzer cannot reference the
/// generator assembly, so it names the generator's Roslyn path segment as text;
/// this test reads the same fact from the generator type itself. Move either
/// side and the rule stops seeing generated code, which is a silent under-fire.
/// </summary>
public class GeneratedCallSiteTests
{
    [Fact]
    public void PathSegment_IsTheGeneratorTypeName()
    {
        Assert.Equal(GeneratedCallSite.GeneratorPathSegment, typeof(TrulicGenerator).FullName);
    }
}
