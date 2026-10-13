using Microsoft.CodeAnalysis.CSharp;

namespace Trulic.Compiler.Tests.E2E;

public class ProjectSourceIndexTests
{
    [Fact]
    public void RepeatedLookups_ParseEveryFileExactlyOnce()
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["first.cs"] = "class First { class Nested { } }",
            ["second.cs"] = "partial class Second { } partial class Second { }",
            ["last.cs"] = "record Last(int Value);",
        };
        var reads = sources.Keys.ToDictionary(path => path, _ => 0, StringComparer.Ordinal);
        var index = new ProjectSourceIndex(sources.Keys.ToArray(), path =>
        {
            reads[path]++;
            return CSharpSyntaxTree.ParseText(sources[path]).GetCompilationUnitRoot();
        });

        Assert.Equal("last.cs", index.SourceOf("Last"));
        Assert.Equal("first.cs", index.SourceOf("Nested"));
        Assert.Equal("second.cs", index.SourceOf("Second"));
        Assert.Equal("last.cs", index.SourceOf("Last"));
        Assert.Equal([1, 1, 1], sources.Keys.Select(path => reads[path]));
    }

    [Fact]
    public void ConcurrentLookups_BuildTheIndexOnce()
    {
        var reads = new int[2];
        var index = new ProjectSourceIndex(["first.cs", "second.cs"], path =>
        {
            var position = path == "first.cs" ? 0 : 1;
            Interlocked.Increment(ref reads[position]);
            var name = position == 0 ? "First" : "Second";
            return CSharpSyntaxTree.ParseText($"class {name} {{ }}").GetCompilationUnitRoot();
        });
        var results = new string[16];

        Parallel.For(0, results.Length, position =>
            results[position] = index.SourceOf(position % 2 == 0 ? "First" : "Second"));

        Assert.Equal(Enumerable.Range(0, results.Length)
            .Select(position => position % 2 == 0 ? "first.cs" : "second.cs"), results);
        Assert.Equal([1, 1], reads);
    }

    [Fact]
    public void Construction_SnapshotsThePopulationWithoutParsingIt()
    {
        var files = new List<string> { "initial.cs" };
        var reads = new List<string>();
        var index = new ProjectSourceIndex(files, path =>
        {
            reads.Add(path);
            var name = path == "initial.cs" ? "Initial" : "Changed";
            return CSharpSyntaxTree.ParseText($"class {name} {{ }}").GetCompilationUnitRoot();
        });
        Assert.Empty(reads);
        files.Clear();
        files.Add("changed.cs");

        Assert.Equal("initial.cs", index.SourceOf("Initial"));
        Assert.Equal(
            "0 compiled file(s) of this project declare a type named "
            + "'Changed'. The reader surface reads exactly one.",
            Assert.Throws<InvalidOperationException>(() => index.SourceOf("Changed")).Message);
        Assert.Equal(["initial.cs"], reads);
    }

    [Theory]
    [InlineData("Missing", 0)]
    [InlineData("Duplicate", 2)]
    public void MissingOrAmbiguousDeclarations_StillRefuse(string name, int matches)
    {
        var index = new ProjectSourceIndex(["a.cs", "b.cs"], _ =>
            CSharpSyntaxTree.ParseText("class Duplicate { }").GetCompilationUnitRoot());

        var error = Assert.Throws<InvalidOperationException>(() => index.SourceOf(name));
        Assert.Equal(
            $"{matches} compiled file(s) of this project declare a type named "
            + $"'{name}'. The reader surface reads exactly one.", error.Message);
    }

    [Fact]
    public void TheSuppliedParseOptions_DetermineTheVisibleDeclarations()
    {
        const string Source = "#if INCLUDED\nclass Included { }\n#else\nclass Excluded { }\n#endif";
        var index = new ProjectSourceIndex(["guarded.cs"], _ => CSharpSyntaxTree.ParseText(
            Source, new CSharpParseOptions(preprocessorSymbols: ["INCLUDED"]))
            .GetCompilationUnitRoot());

        Assert.Equal("guarded.cs", index.SourceOf("Included"));
        Assert.Throws<InvalidOperationException>(() => index.SourceOf("Excluded"));
    }

    [Fact]
    public void AnUnreadableFile_DoesNotDisappearFromThePopulation()
    {
        var index = new ProjectSourceIndex(["present.cs", "missing.cs"], path =>
            path == "present.cs"
                ? CSharpSyntaxTree.ParseText("class Present { }").GetCompilationUnitRoot()
                : throw new IOException("missing.cs"));

        Assert.Equal("missing.cs", Assert.Throws<IOException>(() => index.SourceOf("Present")).Message);
    }
}
