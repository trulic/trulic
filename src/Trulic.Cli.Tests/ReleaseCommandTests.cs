using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Trulic.Compiler.Docs;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary><c>trulic release</c> (#1777) on packages that the test writes. <c>StandaloneDomainLibraryTests</c> packs a
/// library that the generator built.</summary>
[Collection("CliConsole")]
public sealed class ReleaseCommandTests : IDisposable
{
    private const string Review = """
        module Orders.Review

        pure IsLarge(amount: Integer): Boolean {
          return amount > 1000

          verify "the limit" {
            (1000) == false
            (1001) == true
          }
        }

        """;

    private const string Package = "Orders.1.2.0.nupkg";
    private const string Record = "Orders.1.2.0.trulic-release.json";
    private const string NoSettings = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private readonly string _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public ReleaseCommandTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(In("trulic.json"), """{ "docs": { "formats": ["json", "markdown"] } }""");
        File.WriteAllText(In("review.trulic"), Review);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string In(string file) => Path.Combine(_root, file);

    private void Compile(int exit = 0, params string[] options)
    {
        var (actual, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", options);
        Assert.True(exit == actual, output);
    }

    private (int Exit, string Output) Release(params string[] arguments)
    {
        var (exit, output) = CliCommandHarness.RunIn<ReleaseCommand>(_root, "release", arguments.Length == 0 ? [Package] : arguments);
        return (exit, output.ReplaceLineEndings("\n").TrimEnd());
    }

    private JsonNode Docs => JsonNode.Parse(File.ReadAllText(In("docs/generated/docs.json")))!;

    /// <summary>Writes a package whose library names the sources of the current docs, except for <paramref name="stamp"/>.</summary>
    private void Pack(params (string Key, string Value)[] stamp) => Write(Stamp(stamp));

    private Dictionary<string, string> Stamp(params (string Key, string Value)[] stamp)
    {
        var metadata = new Dictionary<string, string>
        {
            ["Trulic.SourceDigest"] = (string)Docs["revision"]!["sourceDigest"]!,
            ["Trulic.SettingsDigest"] = NoSettings,
            ["Trulic.Toolchain"] = TrulicVersion.Current,
        };
        foreach (var (key, value) in stamp)
            metadata[key] = value;
        return metadata;
    }

    private void Write(Dictionary<string, string> metadata, string dependency = "Trulic.Runtime")
    {
        File.Delete(In(Package));
        using var package = ZipFile.Open(In(Package), ZipArchiveMode.Create);
        Add(package, "Orders.nuspec", Encoding.UTF8.GetBytes($"""
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>Orders</id>
                <version>1.2.0</version>
                <dependencies>
                  <group targetFramework="net11.0"><dependency id="{dependency}" version="0.5.0" /></group>
                </dependencies>
              </metadata>
            </package>
            """));
        Add(package, "lib/net11.0/Orders.dll", Library(metadata));
        Add(package, "lib/net11.0/Orders.xml", "<doc />"u8.ToArray());
        Add(package, "lib/net11.0/Other.dll", Library([]));
    }

    private static void Add(ZipArchive package, string name, byte[] bytes)
    {
        using var entry = package.CreateEntry(name).Open();
        entry.Write(bytes);
    }

    private static byte[] Library(Dictionary<string, string> metadata)
    {
        var library = new PersistedAssemblyBuilder(new AssemblyName("Orders"), typeof(object).Assembly);
        var attribute = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
        foreach (var (key, value) in metadata)
            library.SetCustomAttribute(new CustomAttributeBuilder(attribute, [key, value]));
        library.DefineDynamicModule("Orders");
        using var bytes = new MemoryStream();
        library.Save(bytes);
        return bytes.ToArray();
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public void APackageOfTheSameSources_GetsARecordOfEachInputAndOutput()
    {
        Compile();
        Pack();

        Assert.Equal((0, """
            Orders 1.2.0 holds the rules that docs/generated gives evidence for.
            Release record written to Orders.1.2.0.trulic-release.json.
            The checks ran on the verification build. Test this package in a host before you publish it.
            """.ReplaceLineEndings("\n")), Release());

        var record = File.ReadAllText(In(Record));
        var stated = JsonNode.Parse(record)!;
        using (var package = ZipFile.OpenRead(In(Package)))
        {
            foreach (var (path, digest) in new[] { ("dll", stated["libraries"]![0]!["sha256"]), ("xml", stated["libraries"]![0]!["documentation"]!["sha256"]) })
            {
                using var bytes = new MemoryStream();
                using var entry = package.GetEntry($"lib/net11.0/Orders.{path}")!.Open();
                entry.CopyTo(bytes);
                Assert.Equal(Sha256(bytes.ToArray()), (string)digest!);
            }
        }
        Assert.Equal(Sha256(File.ReadAllBytes(In(Package))), (string)stated["package"]!["sha256"]!);
        Assert.Equal((string)Docs["revision"]!["sourceDigest"]!, (string)stated["libraries"]![0]!["sourceDigest"]!);
        Assert.All(stated["docs"]!.AsArray(), file => Assert.Equal(
            Sha256(File.ReadAllBytes(In($"docs/generated/{file!["path"]}"))), (string)file["sha256"]!));
        Assert.Equal($$"""
            {
              "version": "1",
              "package": {
                "file": "Orders.1.2.0.nupkg",
                "id": "Orders",
                "version": "1.2.0",
                "sha256": "<digest>",
                "contentSha256": "<digest>",
                "dependencies": [
                  {
                    "id": "Trulic.Runtime",
                    "version": "0.5.0",
                    "targetFramework": "net11.0"
                  }
                ]
              },
              "libraries": [
                {
                  "path": "lib/net11.0/Orders.dll",
                  "sha256": "<digest>",
                  "sourceDigest": "<digest>",
                  "settings": [],
                  "documentation": {
                    "path": "lib/net11.0/Orders.xml",
                    "sha256": "<digest>"
                  }
                }
              ],
              "tools": {
                "trulic": "{{TrulicVersion.Current}}",
                "z3": "{{typeof(Microsoft.Z3.Context).Assembly.GetName().Version}}"
              },
              "checks": {
                "verificationBuild": "passed",
                "shippedLibrary": "not tested by Trulic"
              },
              "docs": [
                {
                  "path": "docs.json",
                  "sha256": "<digest>"
                },
                {
                  "path": "Orders.Review.md",
                  "sha256": "<digest>"
                },
                {
                  "path": "README.md",
                  "sha256": "<digest>"
                }
              ]
            }

            """.ReplaceLineEndings("\n"), Regex.Replace(record, "[0-9a-f]{64}", "<digest>"));

        Assert.Equal(0, Release().Exit);
        Assert.Equal(record, File.ReadAllText(In(Record)));

        Write(Stamp(), "Trulic.SourceGenerator");
        Assert.Equal((0, """
            Orders 1.2.0 holds the rules that docs/generated gives evidence for.
            Release record written to Orders.1.2.0.trulic-release.json.
            Note: each application that installs the package also installs Trulic.SourceGenerator. To ship the runtime alone, set PrivateAssets="all" on that package reference and add one to Trulic.Runtime.
            The checks ran on the verification build. Test this package in a host before you publish it.
            """.ReplaceLineEndings("\n")), Release());
    }

    [Fact]
    public void APackageOfOtherInputs_IsRefusedWithTheInputThatDiffers()
    {
        const string again = "Run `trulic compile` and `dotnet pack -c Release` on the same files.";
        const string option = "An option of `trulic compile`, such as --no-explore or --no-discover, also changes a setting.";
        Compile();

        Pack(("Trulic.SourceDigest", "other"));
        File.WriteAllText(In(Record), "a record of an earlier package");
        Assert.Equal((1, $"Error: lib/net11.0/Orders.dll was built from other .trulic files than docs/generated. {again}"), Release());
        Assert.False(File.Exists(In(Record)));

        Pack(("Trulic.SettingsDigest", "other"));
        Assert.Equal((1, $"Error: lib/net11.0/Orders.dll was built with other settings than docs/generated, which used the default settings. {again} {option}"), Release());

        Pack(("Trulic.ImplDigest", "other"));
        Assert.Equal((1, $"Error: lib/net11.0/Orders.dll holds or uses other C# code behind an `impl` clause than the build of docs/generated. {again}"), Release());

        Pack(("Trulic.Toolchain", "0.4.9"));
        Assert.Equal((1, $"Error: Trulic 0.4.9 generated lib/net11.0/Orders.dll, and this is Trulic {TrulicVersion.Current}. "
            + "Use one version for the package reference of Trulic.SourceGenerator and for this tool."), Release());

        Write([]);
        Assert.Equal((1, $"Error: Orders.1.2.0.nupkg holds no library that names its rules. Set the package reference of Trulic.SourceGenerator to {TrulicVersion.Current}, "
            + "and pack a domain library in the Release configuration. A project with \"layout\": \"in-host\" gets no release record."), Release());

        // The same package, with docs of a build whose options change the search for counterexamples.
        Pack();
        Compile(0, "--explore-budget", "10", "--explore-seed", "7");
        Assert.Equal((1, "Error: lib/net11.0/Orders.dll was built with other settings than docs/generated, which used verify.explore.budget = 10, "
            + $"verify.explore.seed = 7. {again} {option}"), Release());
        Compile(0, "--no-explore");
        Assert.Equal((1, $"Error: lib/net11.0/Orders.dll was built with other settings than docs/generated, which used verify.explore = off. {again} {option}"), Release());
        Assert.False(File.Exists(In(Record)));
    }

    [Fact]
    public void DocsThatGiveNoEvidence_AreRefusedWithTheirOwnResults()
    {
        Compile();
        Pack();
        var page = In("docs/generated/Orders.Review.md");
        var text = File.ReadAllText(page);

        File.WriteAllText(page, text.Replace("\n", "\r\n", StringComparison.Ordinal));
        Assert.Equal(0, Release().Exit);
        File.WriteAllText(page, text + "Approved.\n");
        Assert.Equal((1, "Error: docs/generated/Orders.Review.md is not the file that `trulic compile` wrote. Run `trulic compile`."), Release());
        File.Delete(page);
        Assert.Equal((1, "Error: docs/generated/Orders.Review.md is missing. Run `trulic compile`."), Release());
        File.WriteAllText(page, text);
        File.WriteAllText(In("docs/generated/Orders.Approval.md"), "Approved.\n");
        Assert.Equal((1, "Error: docs/generated/Orders.Approval.md is not one of the files that `trulic compile` wrote. Run `trulic compile`."), Release());
        File.Delete(In("docs/generated/Orders.Approval.md"));
        File.WriteAllText(In("docs/generated/.nojekyll"), "");
        Assert.Equal(0, Release().Exit);

        var built = File.ReadAllText(In("docs/generated/docs.json"));
        EditDocs(docs => docs["modules"] = new JsonArray());
        Assert.Equal((1, "Error: docs/generated holds no evidence, because the build that wrote it ran no claims. Run `trulic compile`."), Release());
        File.WriteAllText(In("docs/generated/docs.json"), built);

        // Two nightly builds of one release can differ.
        foreach (var other in new[] { "0.4.9", TrulicVersion.Current + ".1" })
        {
            EditDocs(docs => docs["revision"]!["toolchain"] = other);
            Assert.Equal((1, $"Error: Trulic {other} wrote docs/generated, and this is Trulic {TrulicVersion.Current}. "
                + "Run `trulic compile` and `dotnet pack -c Release` with one version."), Release());
        }
        EditDocs(docs => docs["revision"]!["evidenceRevision"] = "other");
        Assert.Equal((1, "Error: the evidence in docs/generated belongs to another source revision. Run `trulic compile`."), Release());
        EditDocs(docs => docs["revision"]!.AsObject().Remove("evidenceRevision"));
        Assert.Equal((1, "Error: docs/generated holds no evidence, because the build that wrote it ran no claims. Run `trulic compile`."), Release());
        EditDocs(docs => docs["version"] = "0.73");
        Assert.Equal((1, $"Error: docs/generated/docs.json: An earlier Trulic wrote the file: it has the format 0.73, and this Trulic writes the format {DocSystem.ArtifactVersion}. Run `trulic compile`."), Release());
        foreach (var other in new[] { "[]", $$"""{ "version": "{{DocSystem.ArtifactVersion}}" }""" })
        {
            File.WriteAllText(In("docs/generated/docs.json"), other);
            Assert.Equal((1, "Error: docs/generated/docs.json: The file is not a docs.json of Trulic."), Release());
        }
        File.Delete(In("docs/generated/docs.json"));
        Assert.Equal((1, "Error: docs/generated/docs.json: The folder has no docs.json. Add \"json\" to docs.formats in trulic.json, and run `trulic compile`."), Release());

        File.WriteAllText(In("review.trulic"), Review.Replace("(1000) == false", "(1000) == true", StringComparison.Ordinal));
        Compile(1);
        Assert.Equal((1, """
            Error: the build that wrote docs/generated failed.
              1 verification claim(s) failed
              mutation gate failed
              Orders.Review.IsLarge IsLarge_the_limit_Case1: failed
            Correct the build, then run `trulic compile` and `dotnet pack -c Release` again.
            """.ReplaceLineEndings("\n")), Release());
        File.WriteAllText(In("review.trulic"), Review.Replace("amount > 1000", "total > 1000", StringComparison.Ordinal));
        Compile(1);
        Assert.Equal((1, """
            Error: the build that wrote docs/generated failed.
              1 module(s) failed to compile
              review.trulic(4,10): TRULIC2002 Value 'total' is not defined
            Correct the build, then run `trulic compile` and `dotnet pack -c Release` again.
            """.ReplaceLineEndings("\n")), Release());
    }

    /// <summary>The docs name the C# code that the examples ran against, not the file as it is when the build ends.</summary>
    [Fact]
    public void HostCodeThatChangesDuringTheBuild_IsNotTheVerifiedCode()
    {
        static string Code(string body) => $$"""
            namespace Orders.Review;

            public static partial class ReviewFunctions
            {
                private static partial long Rounded__Impl(long amount) => {{body}};
            }
            """;
        File.WriteAllText(In("review.trulic"), """
            extern module Orders.Review impl "Review.cs"

            public extern Rounded(amount: Integer): Integer
              because "the host rounds"

              verify "a whole amount" {
                (1) == 1
              }

            """);
        string? Verified(string body)
        {
            File.WriteAllText(In("Review.cs"), Code(body));
            Compile();
            return (string?)Docs["revision"]!["implDigest"];
        }
        var other = Verified("amount + 0");
        var own = Verified("amount");
        Assert.NotEqual(other, own);

        using (VerifyRunner.ObserveLoadContextsForTests(_ => File.WriteAllText(In("Review.cs"), Code("amount + 0"))))
            Assert.Equal(own, Verified("amount"));

        Pack(("Trulic.ImplDigest", other!));
        Assert.Equal((1, "Error: lib/net11.0/Orders.dll holds or uses other C# code behind an `impl` clause than the build of docs/generated. "
            + "Run `trulic compile` and `dotnet pack -c Release` on the same files."), Release());
    }

    [Fact]
    public void Check_ComparesThePackageAndTheDocsWithTheRecord()
    {
        Compile();
        Pack();
        Assert.Equal((1, "Error: Orders.1.2.0.trulic-release.json: The package has no release record. Run `trulic release` first, or put the record beside the package."),
            Release(Package, "--check"));
        Assert.Equal(0, Release().Exit);
        Assert.Equal((0, "Orders 1.2.0 and docs/generated match their release record."), Release(Package, "--check"));

        // A feed signs a package, and a host has the docs in a folder of its own.
        using (var package = ZipFile.Open(In(Package), ZipArchiveMode.Update))
            Add(package, ".signature.p7s", [1, 2, 3]);
        Directory.Move(In("docs/generated"), In("installed"));
        File.Delete(In("trulic.json"));
        Assert.Equal((0, "Orders 1.2.0 and installed match their release record."), Release(Package, "--check", "--docs", "installed"));
        Assert.Equal((1, "Error: no trulic.json here or in a parent folder. Name the docs folder with --docs."), Release(Package, "--check"));

        var record = File.ReadAllText(In(Record));
        File.WriteAllText(In("installed/Approval.html"), "Approved.");
        Assert.Equal((1, "Error: installed/Approval.html is not one of the files that the release record names."), Release(Package, "--check", "--docs", "installed"));
        File.Delete(In("installed/Approval.html"));
        File.AppendAllText(In("installed/README.md"), "Approved.\n");
        Assert.Equal((1, "Error: installed/README.md is not the file that the release record names."), Release(Package, "--check", "--docs", "installed"));
        File.WriteAllText(In(Record), record.Replace("\"version\": \"1\"", "\"version\": \"2\"", StringComparison.Ordinal));
        Assert.Equal((1, "Error: Orders.1.2.0.trulic-release.json: A later Trulic wrote the release record: it has the format 2, and this Trulic reads the format 1."),
            Release(Package, "--check", "--docs", "installed"));
        var pages = JsonNode.Parse(record)!;
        pages["docs"]!.AsArray().RemoveAt(0);
        foreach (var other in new[] { "[]", "{", "{}", """{ "version": "1" }""", pages.ToJsonString() })
        {
            File.WriteAllText(In(Record), other);
            Assert.Equal((1, "Error: Orders.1.2.0.trulic-release.json: The file is not a release record."), Release(Package, "--check", "--docs", "installed"));
        }

        File.WriteAllText(In(Record), record);
        using (var package = ZipFile.Open(In(Package), ZipArchiveMode.Update))
            package.GetEntry("lib/net11.0/Other.dll")!.Delete();
        Assert.Equal((1, "Error: Orders.1.2.0.nupkg is not the package in its release record, which names Orders 1.2.0."), Release(Package, "--check", "--docs", "installed"));
        Assert.Equal(record, File.ReadAllText(In(Record)));
    }

    [Fact]
    public void AFileThatIsNoPackage_IsNamed()
    {
        Assert.Equal((1, "Error: trulic.json: The file is not a NuGet package."), Release("trulic.json"));
        ZipFile.Open(In("empty.zip"), ZipArchiveMode.Create).Dispose();
        Assert.Equal((1, "Error: empty.zip: The file is not a NuGet package."), Release("empty.zip"));
        Assert.Equal((1, "Error: missing.nupkg: There is no such file."), Release("missing.nupkg"));
    }

    private void EditDocs(Action<JsonNode> edit)
    {
        var docs = Docs;
        edit(docs);
        File.WriteAllText(In("docs/generated/docs.json"), docs.ToJsonString());
    }
}
