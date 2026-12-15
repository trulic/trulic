using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// End-to-end packaged consumer verification on .NET 11 / C# 15 (#1772):
/// packs Trulic.Runtime and Trulic.SourceGenerator to a local feed, scaffolds a
/// fresh domain project with <c>trulic init</c>, builds and runs a separate .NET 11
/// consumer against it, verifies exhaustive switch without fallback, JSON round-trip,
/// CS8509 when a case is added, CS9382 on an external subclass, generated docs for
/// the added case, and CLI-vs-consumer agreement.
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public sealed class Net11PackagedConsumerTests
{
    [Fact]
    public void FreshPackagedConsumer_OnNet11_EnforcesClosedUnionsAndMatchesCli()
    {
        var repoRoot = Path.GetFullPath(DotnetCli.Recorded("TrulicRepositoryRoot"));
        var cliAssembly = Path.GetFullPath(DotnetCli.Recorded("TrulicCliAssembly"));
        var config = DotnetCli.Configuration;

        var workDir = Path.Combine(Path.GetTempPath(), "trulic-net11-pkg-" + Guid.NewGuid().ToString("N"));
        var feedDir = Path.Combine(workDir, "feed");
        var packagesDir = Path.Combine(workDir, "packages");
        var domainDir = Path.Combine(workDir, "Orders.Domain");
        var appDir = Path.Combine(workDir, "Orders.App");
        Directory.CreateDirectory(feedDir);
        Directory.CreateDirectory(packagesDir);
        Directory.CreateDirectory(appDir);

        try
        {
            // 1. Pack Trulic.Runtime and Trulic.SourceGenerator from the built repo.
            var runtimeProj = Path.Combine(repoRoot, "src", "Trulic.Runtime", "Trulic.Runtime.csproj");
            var genProj = Path.Combine(repoRoot, "src", "Trulic.SourceGenerator", "Trulic.SourceGenerator.csproj");

            var packRuntime = DotnetCli.Run($"pack \"{runtimeProj}\" --no-build -c {config} -o \"{feedDir}\"", repoRoot);
            Assert.True(packRuntime.ExitCode == 0, packRuntime.Output);

            var packGen = DotnetCli.Run($"pack \"{genProj}\" --no-build -c {config} -o \"{feedDir}\"", repoRoot);
            Assert.True(packGen.ExitCode == 0, packGen.Output);

            var genPackage = Directory.GetFiles(feedDir, "Trulic.SourceGenerator.*.nupkg")
                .Where(p => !p.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase))
                .Single();
            var version = Path.GetFileNameWithoutExtension(genPackage)["Trulic.SourceGenerator.".Length..];

            // 2. Scaffold a fresh domain project using the built CLI (`trulic init`).
            var initRun = DotnetCli.Run($"\"{cliAssembly}\" init \"{domainDir}\" --name Orders.Domain", workDir);
            Assert.True(initRun.ExitCode == 0, initRun.Output);

            var domainCsprojPath = Path.Combine(domainDir, "Orders.Domain.csproj");
            var domainCsproj = File.ReadAllText(domainCsprojPath);
            Assert.Contains("<TargetFramework>net11.0</TargetFramework>", domainCsproj, StringComparison.Ordinal);

            // Pin the scaffolded package reference to the exact locally packed version.
            domainCsproj = Regex.Replace(
                domainCsproj,
                @"Include=""Trulic\.SourceGenerator""\s+Version=""[^""]+""",
                $@"Include=""Trulic.SourceGenerator"" Version=""{version}""");
            File.WriteAllText(domainCsprojPath, domainCsproj);

            // Configure NuGet to pull Trulic packages from our local feed and isolate the cache.
            File.WriteAllText(Path.Combine(workDir, "NuGet.Config"), $"""
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <config>
                    <add key="globalPackagesFolder" value="{packagesDir}" />
                  </config>
                  <packageSources>
                    <add key="local-trulic" value="{feedDir}" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="local-trulic">
                      <package pattern="Trulic.*" />
                    </packageSource>
                    <packageSource key="nuget.org">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);

            // Avoid inheriting repo Directory.Build.props / global.json from outside temp.
            File.WriteAllText(Path.Combine(workDir, "Directory.Build.props"), "<Project />\n");
            File.WriteAllText(Path.Combine(workDir, "Directory.Packages.props"), "<Project />\n");

            // 3. Replace starter module with a closed-union domain rule.
            File.Delete(Path.Combine(domainDir, "domain", "Sample.trulic"));
            var modulePath = Path.Combine(domainDir, "domain", "Shipping.trulic");
            const string v1Module = """
                module Orders.Shipping

                union ShipmentStatus {
                    Pending
                    Dispatched(Carrier: String)
                }

                pure Describe(status: ShipmentStatus): String
                    verify "describes shipment status" {
                        (ShipmentStatus.Pending) == "pending"
                        (ShipmentStatus.Dispatched("UPS")) == "dispatched:UPS"
                    }
                {
                    return match status {
                        Pending => "pending"
                        Dispatched(carrier) => "dispatched:" + carrier
                    };
                }
                """;
            File.WriteAllText(modulePath, v1Module);

            // Verify through CLI first.
            var cliV1 = DotnetCli.Run($"\"{cliAssembly}\" compile", domainDir);
            Assert.True(cliV1.ExitCode == 0, cliV1.Output);

            // 4. Create a separate .NET 11 consumer app with warnings as errors and exhaustive switch without fallback.
            File.WriteAllText(Path.Combine(appDir, "Orders.App.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net11.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Orders.Domain\Orders.Domain.csproj" />
                  </ItemGroup>
                </Project>
                """);

            const string appProgram = """
                using System.Text.Json;
                using Orders.Shipping;

                static string DescribeInConsumer(ShipmentStatus status) => status switch
                {
                    ShipmentStatus.Variants.Pending => "pending",
                    ShipmentStatus.Variants.Dispatched d => "dispatched:" + d.Carrier,
                };

                ShipmentStatus[] values = [ShipmentStatus.Pending, ShipmentStatus.Dispatched("UPS")];
                foreach (var v in values)
                {
                    var roundTripped = JsonSerializer.Deserialize<ShipmentStatus>(JsonSerializer.Serialize(v))!;
                    if (!Equals(v, roundTripped))
                        throw new InvalidOperationException($"JSON round-trip failed for {v}");

                    var consumer = DescribeInConsumer(roundTripped);
                    var rule = ShippingFunctions.Describe(roundTripped);
                    if (consumer != rule)
                        throw new InvalidOperationException($"Consumer '{consumer}' != rule '{rule}'");

                    Console.WriteLine(rule);
                }
                """;
            File.WriteAllText(Path.Combine(appDir, "Program.cs"), appProgram);

            var runV1 = DotnetCli.Run("run -c Release", appDir);
            Assert.True(runV1.ExitCode == 0, runV1.Output);
            Assert.Contains("pending", runV1.Output, StringComparison.Ordinal);
            Assert.Contains("dispatched:UPS", runV1.Output, StringComparison.Ordinal);

            // 5. Add a case to ShipmentStatus -> CLI docs show the new case, and consumer build fails with CS8509.
            const string v2Module = """
                module Orders.Shipping

                union ShipmentStatus {
                    Pending
                    Dispatched(Carrier: String)
                    Delivered(Proof: String)
                }

                pure Describe(status: ShipmentStatus): String
                    verify "describes shipment status" {
                        (ShipmentStatus.Pending) == "pending"
                        (ShipmentStatus.Dispatched("UPS")) == "dispatched:UPS"
                        (ShipmentStatus.Delivered("sig-1")) == "delivered:sig-1"
                    }
                {
                    return match status {
                        Pending => "pending"
                        Dispatched(carrier) => "dispatched:" + carrier
                        Delivered(proof) => "delivered:" + proof
                    };
                }
                """;
            File.WriteAllText(modulePath, v2Module);

            var cliV2 = DotnetCli.Run($"\"{cliAssembly}\" compile", domainDir);
            Assert.True(cliV2.ExitCode == 0, cliV2.Output);
            var generatedDoc = File.ReadAllText(Path.Combine(domainDir, "docs", "generated", "Orders.Shipping.md"));
            Assert.Contains("Delivered", generatedDoc, StringComparison.Ordinal);

            var buildV2 = DotnetCli.Run("build -c Release", appDir);
            Assert.True(buildV2.ExitCode != 0, "Expected CS8509 failure after adding a union case:\n" + buildV2.Output);
            Assert.Contains("CS8509", buildV2.Output, StringComparison.Ordinal);

            // 6. Attempt an external direct subclass (calling protected copy constructor) -> fails with CS9382.
            File.WriteAllText(Path.Combine(appDir, "Program.cs"), """
                using Orders.Shipping;

                Console.WriteLine(ShipmentStatus.Pending);

                public sealed record ForgedStatus : ShipmentStatus
                {
                    public ForgedStatus(ShipmentStatus original) : base(original) { }
                }
                """);
            var buildSubclass = DotnetCli.Run("build -c Release", appDir);
            Assert.True(buildSubclass.ExitCode != 0, "Expected CS9382 failure for external subclass:\n" + buildSubclass.Output);
            Assert.Contains("CS9382", buildSubclass.Output, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }
}
