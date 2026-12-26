using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace Trulic.Testing.Tests;

public sealed partial class StandaloneDomainLibraryTests
{
    /// <summary>A domain library ships as a package with a record that binds it to the docs of its exact rules (#1777).</summary>
    [Fact]
    public void PackedDomainLibrary_RunsInACleanHost_AndItsReleaseRecordRefusesOtherRules()
    {
        var workDir = _feed.CreateWorkDir("release");
        try
        {
            File.WriteAllText(Path.Combine(workDir, "trulic.json"),
                """{ "projects": ["Shared.Domain", "Orders.Domain"], "docs": { "formats": ["markdown", "html", "json"] } }""");
            var shared = Scaffold(workDir, "Shared.Domain");
            var money = Path.Combine(shared, "domain", "Money.trulic");
            File.WriteAllText(money, """
                module Shared.Money

                /// What a customer pays.
                type PositiveAmount: Integer
                    check value > 0 rejects InvalidAmount
                    verify "amounts" {
                        (10) == 10
                        (0) rejects InvalidAmount
                    }
                """);
            File.WriteAllText(Path.Combine(shared, "domain", "Ledger.trulic"), """
                extern module Shared.Ledger impl "Ledger.impl.cs"

                public extern Units(amount: Integer): Integer
                    because "the ledger counts whole units"
                    verify "units" {
                        (5) == 5
                    }
                """);
            var ledger = Path.Combine(shared, "domain", "Ledger.impl.cs");
            File.WriteAllText(ledger, """
                namespace Shared.Ledger;

                public static partial class LedgerFunctions
                {
                    private static partial long Units__Impl(long amount) => amount;
                }
                """);
            var orders = Scaffold(workDir, "Orders.Domain");
            WriteOrderAndChecksums(orders);
            // The build does not start to check the comments of C# that the project already had.
            var implementation = Path.Combine(orders, "domain", "Checksums.impl.cs");
            File.WriteAllText(implementation, File.ReadAllText(implementation).Replace("public static partial class", "/// <summary>Sums < 1000.</summary>\n    public static partial class", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(orders, "trulic.json"), """{ "references": ["../Shared.Domain"] }""");
            var project = Path.Combine(orders, "Orders.Domain.csproj");
            File.WriteAllText(project, File.ReadAllText(project).Replace("</Project>",
                "<ItemGroup><ProjectReference Include=\"..\\Shared.Domain\\Shared.Domain.csproj\" /></ItemGroup></Project>", StringComparison.Ordinal));

            var docs = Path.Combine(workDir, "docs", "generated");
            var package = Pack(orders, "packages");
            Compile(workDir);
            Release(workDir, 0, package, "Orders.Domain 1.0.0 holds the rules that docs/generated gives evidence for.");
            Release(workDir, 0, Pack(shared, "packages"), "Shared.Domain 1.0.0 holds the rules that docs/generated gives evidence for.");

            var record = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(package, ".trulic-release.json")))!;
            var library = Assert.Single(record["libraries"]!.AsArray())!;
            Assert.Equal("lib/net11.0/Orders.Domain.dll", (string)library["path"]!);
            Assert.Equal("Orders.Domain", (string)library["project"]!);
            Assert.NotNull(library["implDigest"]);
            Assert.Equal(["Shared.Domain", "Trulic.Runtime"], record["package"]!["dependencies"]!.AsArray().Select(dependency => (string)dependency!["id"]!).Order());
            Assert.Equal(Directory.GetFiles(docs).Select(Path.GetFileName).Order(StringComparer.Ordinal),
                record["docs"]!.AsArray().Select(file => (string)file!["path"]!).Order(StringComparer.Ordinal));

            // Examples are no part of the library, and neither are they part of its documentation file.
            using (var contents = ZipFile.OpenRead(package))
            using (var text = new StreamReader(contents.GetEntry("lib/net11.0/Orders.Domain.xml")!.Open()))
                Assert.DoesNotContain("DraftOrder", text.ReadToEnd(), StringComparison.Ordinal);
            using (var contents = ZipFile.OpenRead(Path.Combine(workDir, "packages", "Shared.Domain.1.0.0.nupkg")))
            using (var text = new StreamReader(contents.GetEntry("lib/net11.0/Shared.Domain.xml")!.Open()))
                Assert.Contains("What a customer pays.", text.ReadToEnd(), StringComparison.Ordinal);
            using (var contents = ZipFile.OpenRead(Pack(shared, "undocumented", "-p:GenerateDocumentationFile=false")))
                Assert.Null(contents.GetEntry("lib/net11.0/Shared.Domain.xml"));

            // An in-host project holds C# of its own. The project that contains the folder of a library does not count.
            var workspace = File.ReadAllText(Path.Combine(workDir, "trulic.json"));
            File.WriteAllText(Path.Combine(workDir, "trulic.json"), workspace.Replace("{ \"projects\"", "{ \"layout\": \"in-host\", \"projects\"", StringComparison.Ordinal));
            Assert.Equal("true", WritesDocumentation(orders), ignoreCase: true);
            File.WriteAllText(Path.Combine(workDir, "trulic.json"), workspace);
            var settings = File.ReadAllText(Path.Combine(orders, "trulic.json"));
            File.WriteAllText(Path.Combine(orders, "trulic.json"), settings.Replace("{ ", "{ \"layout\": \"in-host\", ", StringComparison.Ordinal));
            Assert.Equal("false", WritesDocumentation(orders));
            File.WriteAllText(Path.Combine(orders, "trulic.json"), settings);

            // A project that asks for the file also asks for the warnings about its comments.
            var silent = File.ReadAllText(project);
            File.WriteAllText(project, silent.Replace("</Project>", "<PropertyGroup><GenerateDocumentationFile>TRUE</GenerateDocumentationFile></PropertyGroup></Project>", StringComparison.Ordinal));
            var documented = DotnetCli.Run("build -c Release", orders);
            Assert.True(documented.ExitCode == 0, documented.Output);
            Assert.Contains("Checksums.impl.cs(3,20): warning CS1570", documented.Output, StringComparison.Ordinal);
            File.WriteAllText(project, silent);

            RunInCleanHost(workDir);

            // The rule changes in the project that Orders references.
            File.WriteAllText(money, File.ReadAllText(money).Replace("value > 0", "value > 1", StringComparison.Ordinal).Replace("(0)", "(1)", StringComparison.Ordinal));
            var oldDocs = Path.Combine(workDir, "old-docs");
            CopyFiles(docs, oldDocs);
            Compile(workDir);
            Release(workDir, 1, package, "was built from other .trulic files than docs/generated");
            Assert.False(File.Exists(Path.ChangeExtension(package, ".trulic-release.json")));

            package = Pack(orders, "packages");
            Release(workDir, 0, package, "Orders.Domain 1.0.0 holds the rules");
            Release(workDir, 1, package, "was built from other .trulic files than old-docs", "--docs old-docs");

            // Orders names the types of Shared, and reads their fields, by the settings of Shared.
            File.WriteAllText(Path.Combine(shared, "trulic.json"), """{ "namespace_prefix": "Acme", "boundary": { "casing": "camel" } }""");
            Compile(workDir);
            Release(workDir, 1, package, "was built with other settings than docs/generated, which used references.namespace_prefix = Acme for Shared.Ledger, Shared.Money, references.boundary.casing = camel for Shared.Ledger, Shared.Money.");
            package = Pack(orders, "packages");
            Release(workDir, 0, package, "Orders.Domain 1.0.0 holds the rules");

            // The C# code of Shared runs for Orders too.
            File.WriteAllText(ledger, File.ReadAllText(ledger).Replace("=> amount;", "=> amount + 0;", StringComparison.Ordinal));
            Compile(workDir);
            Release(workDir, 1, package, "holds or uses other C# code behind an `impl` clause than the build of docs/generated.");
            Release(workDir, 0, Pack(orders, "packages"), "Orders.Domain 1.0.0 holds the rules");
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private string Scaffold(string workDir, string name)
    {
        var init = DotnetCli.Run($"\"{_feed.CliAssembly}\" init {name}", workDir);
        Assert.True(init.ExitCode == 0, init.Output);
        File.Delete(Path.Combine(workDir, name, "domain", "Sample.trulic"));
        return Path.Combine(workDir, name);
    }

    private void Compile(string workDir)
    {
        var compile = DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", workDir);
        Assert.True(compile.ExitCode == 0, compile.Output);
    }

    /// <summary>Packs the project in Release. NU5104 warns about the prerelease version of the toolchain under test.</summary>
    private static string Pack(string projectDir, string output, string options = "")
    {
        var directory = Path.Combine(projectDir, "..", output);
        var pack = DotnetCli.Run($"pack -c Release -warnaserror -p:NoWarn=NU5104 -o \"{directory}\" {options}", projectDir);
        Assert.True(pack.ExitCode == 0, pack.Output);
        return Path.GetFullPath(Path.Combine(directory, Path.GetFileName(projectDir) + ".1.0.0.nupkg"));
    }

    private static string WritesDocumentation(string projectDir)
    {
        var property = DotnetCli.Run("msbuild -getProperty:GenerateDocumentationFile", projectDir);
        Assert.True(property.ExitCode == 0, property.Output);
        return property.Output.Trim();
    }

    private void Release(string workDir, int exit, string package, string expected, string options = "")
    {
        var release = DotnetCli.Run($"\"{_feed.CliAssembly}\" release \"{package}\" {options}", workDir);
        Assert.True(release.ExitCode == exit, release.Output);
        Assert.True(release.Output.Contains(expected, StringComparison.Ordinal), release.Output);
    }

    private static void CopyFiles(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    }

    /// <summary>Runs an order through its states in an application whose only feed for Trulic holds the runtime.</summary>
    private void RunInCleanHost(string workDir)
    {
        var host = Path.Combine(workDir, "host");
        var feed = Path.Combine(host, "feed");
        Directory.CreateDirectory(feed);
        foreach (var package in Directory.GetFiles(Path.Combine(workDir, "packages"), "*.nupkg")
            .Concat(Directory.GetFiles(_feed.FeedDir, "Trulic.Runtime.*.nupkg")))
            File.Copy(package, Path.Combine(feed, Path.GetFileName(package)));
        var installed = Path.Combine(host, "installed");
        File.WriteAllText(Path.Combine(host, "NuGet.Config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config><add key="globalPackagesFolder" value="{installed}" /></config>
              <packageSources><clear /><add key="release" value="{feed}" /></packageSources>
              <packageSourceMapping><clear /><packageSource key="release"><package pattern="*" /></packageSource></packageSourceMapping>
            </configuration>
            """);
        WriteHostProject(host, "Orders.Host", """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.Json;
            using Orders.Checksums;
            using Orders.Core;
            using Shared.Money;
            using Trulic.Runtime;

            var created = Order.Create("ord-1", PositiveAmount.Create(100).Value);
            var paid = OrderTransitions.Pay(created).Value;
            var shipped = OrderTransitions.Ship(paid).Value;
            var forged = Order.Parse(new Dictionary<string, object?>
            {
                ["Id"] = "ord-forged",
                ["Amount"] = 100L,
                ["Status"] = new Dictionary<string, object?> { ["$type"] = "Paid" },
            });
            var early = OrderTransitions.Ship(created);
            var restored = JsonSerializer.Deserialize<Order>(JsonSerializer.Serialize(paid), new DomainRestorer().CreateJsonOptions())!;
            var examples = typeof(Order).Assembly.GetTypes().SelectMany(type => type.GetMembers()).Count(member => member.Name == "DraftOrder");
            Console.WriteLine(string.Join(" ", created.Status.Name, paid.Status.Name, shipped.Status.Name, forged.IsSuccess, early.IsOk,
                restored.Status.Name, ChecksumsFunctions.Fingerprint(paid.Id).Value, examples));
            """);
        var project = Path.Combine(host, "Orders.Host.csproj");
        File.WriteAllText(project, File.ReadAllText(project).Replace(
            "<ProjectReference Include=\"..\\Orders.Domain\\Orders.Domain.csproj\" />", "<PackageReference Include=\"Orders.Domain\" Version=\"1.0.0\" />", StringComparison.Ordinal));

        var run = DotnetCli.Run("run -c Release", host);
        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Contains("Draft Paid Shipped False False Paid 782 0", run.Output, StringComparison.Ordinal);
        Assert.Equal(["trulic.runtime"], Directory.GetDirectories(installed).Select(Path.GetFileName).Where(name => name!.StartsWith("trulic", StringComparison.Ordinal)));
    }
}
