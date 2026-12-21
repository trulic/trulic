using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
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
            AssertSymbolsMatchAssemblies(genPackage);
            AssertSymbolsMatchAssemblies(Path.Combine(feedDir, $"Trulic.Runtime.{version}.nupkg"));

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

            // Enable Markdown, JSON, and HTML docs so the test checks the added case across all formats.
            File.WriteAllText(Path.Combine(domainDir, "trulic.json"), """
                {
                  "docs": {
                    "formats": ["markdown", "json", "html"]
                  }
                }
                """);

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
                {
                    return match status {
                        Pending => "pending"
                        Dispatched(carrier) => "dispatched:" + carrier
                    }

                    verify "describes shipment status" {
                        (ShipmentStatus.Pending) == "pending"
                        (ShipmentStatus.Dispatched("UPS")) == "dispatched:UPS"
                    }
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
                {
                    return match status {
                        Pending => "pending"
                        Dispatched(carrier) => "dispatched:" + carrier
                        Delivered(proof) => "delivered:" + proof
                    }

                    verify "describes shipment status" {
                        (ShipmentStatus.Pending) == "pending"
                        (ShipmentStatus.Dispatched("UPS")) == "dispatched:UPS"
                        (ShipmentStatus.Delivered("sig-1")) == "delivered:sig-1"
                    }
                }
                """;
            File.WriteAllText(modulePath, v2Module);

            var cliV2 = DotnetCli.Run($"\"{cliAssembly}\" compile", domainDir);
            Assert.True(cliV2.ExitCode == 0, cliV2.Output);
            var generatedMd = File.ReadAllText(Path.Combine(domainDir, "docs", "generated", "Orders.Shipping.md"));
            var generatedJson = File.ReadAllText(Path.Combine(domainDir, "docs", "generated", "docs.json"));
            var generatedHtml = File.ReadAllText(Path.Combine(domainDir, "docs", "generated", "index.html"));

            // Assert the new variant specifically under ShipmentStatus's union declaration in every format.
            using (var doc = JsonDocument.Parse(generatedJson))
            {
                var union = doc.RootElement
                    .GetProperty("modules").EnumerateArray()
                    .Single(m => m.GetProperty("name").GetString() == "Orders.Shipping")
                    .GetProperty("unions").EnumerateArray()
                    .Single(u => u.GetProperty("name").GetString() == "ShipmentStatus");
                var variantNames = union.GetProperty("variants").EnumerateArray()
                    .Select(v => v.GetProperty("name").GetString())
                    .ToList();
                Assert.Equal(["Pending", "Dispatched", "Delivered"], variantNames);
            }

            var mdUnionStart = generatedMd.IndexOf("### `ShipmentStatus`", StringComparison.Ordinal);
            Assert.True(mdUnionStart >= 0, generatedMd);
            var mdUnionEnd = generatedMd.IndexOf("\n## ", mdUnionStart, StringComparison.Ordinal);
            var mdUnionSection = mdUnionEnd > mdUnionStart ? generatedMd[mdUnionStart..mdUnionEnd] : generatedMd[mdUnionStart..];
            Assert.Contains("Delivered", mdUnionSection, StringComparison.Ordinal);
            Assert.Contains("Proof", mdUnionSection, StringComparison.Ordinal);

            var htmlUnionStart = generatedHtml.IndexOf("<h3><code>ShipmentStatus</code></h3>", StringComparison.Ordinal);
            Assert.True(htmlUnionStart >= 0, generatedHtml);
            var htmlNextHeading = generatedHtml.IndexOf("<h2", htmlUnionStart + 1, StringComparison.Ordinal);
            var htmlUnionSection = htmlNextHeading > htmlUnionStart
                ? generatedHtml[htmlUnionStart..htmlNextHeading]
                : generatedHtml[htmlUnionStart..];
            Assert.Contains("Delivered", htmlUnionSection, StringComparison.Ordinal);
            Assert.Contains("Proof", htmlUnionSection, StringComparison.Ordinal);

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

            // 7. Unsupported host target, LangVersion, or SDK must fail loudly before CoreCompile (ADR-0054).
            var oldTfmDir = Path.Combine(workDir, "OldTfm.Domain");
            Directory.CreateDirectory(oldTfmDir);
            File.WriteAllText(Path.Combine(oldTfmDir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(oldTfmDir, "Alias.trulic"), "module OldTfm.Rules\ntype Qty: Integer\n");
            File.WriteAllText(Path.Combine(oldTfmDir, "OldTfm.Domain.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                </Project>
                """);
            var oldTfmBuild = DotnetCli.Run("build -c Release", oldTfmDir);
            Assert.True(oldTfmBuild.ExitCode != 0, "Expected net10.0 target to fail:\n" + oldTfmBuild.Output);
            Assert.Contains("TargetFramework net11.0 or later", oldTfmBuild.Output, StringComparison.Ordinal);

            var oldLangDir = Path.Combine(workDir, "OldLang.Domain");
            Directory.CreateDirectory(oldLangDir);
            File.WriteAllText(Path.Combine(oldLangDir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(oldLangDir, "Alias.trulic"), "module OldLang.Rules\ntype Qty: Integer\n");
            File.WriteAllText(Path.Combine(oldLangDir, "OldLang.Domain.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <LangVersion>14</LangVersion>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                </Project>
                """);
            var oldLangBuild = DotnetCli.Run("build -c Release", oldLangDir);
            Assert.True(oldLangBuild.ExitCode != 0, "Expected LangVersion 14 alias-only module to fail:\n" + oldLangBuild.Output);
            Assert.Contains("C# 15 or later", oldLangBuild.Output, StringComparison.Ordinal);

            var oldSdkBuild = DotnetCli.Run("build -c Release -p:NETCoreSdkVersion=10.0.405", domainDir);
            Assert.True(oldSdkBuild.ExitCode != 0, "Expected SDK < 11.0 to fail:\n" + oldSdkBuild.Output);
            Assert.Contains(".NET 11 SDK or later", oldSdkBuild.Output, StringComparison.Ordinal);

            // Even if a project sets its own WarningsAsErrors in .csproj or selects an older Roslyn compiler
            // under SDK 11, CS9057 must remain escalated to an error so Roslyn cannot silently skip the generator.
            var warnOverrideDir = Path.Combine(workDir, "WarnOverride.Domain");
            Directory.CreateDirectory(warnOverrideDir);
            File.WriteAllText(Path.Combine(warnOverrideDir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(warnOverrideDir, "Alias.trulic"), "module WarnOverride.Rules\ntype Qty: Integer\n");
            File.WriteAllText(Path.Combine(warnOverrideDir, "WarnOverride.Domain.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <WarningsAsErrors>CS0168</WarningsAsErrors>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                </Project>
                """);
            var warnCheck = DotnetCli.Run("build -c Release --tl:off -v:normal --no-incremental", warnOverrideDir);
            Assert.True(warnCheck.ExitCode == 0, warnCheck.Output);
            Assert.Matches(@"/warnaserror\+:[^\s']*CS0168[^\s']*CS9057", warnCheck.Output);

            // Bare compiler name override (CscToolExe without CscToolPath) and disabled generated editorconfig both build clean.
            var bareExe = OperatingSystem.IsWindows() ? "csc.exe" : "csc";
            var bareExeBuild = DotnetCli.Run($"build -c Release --no-incremental -p:CscToolExe={bareExe}", warnOverrideDir);
            Assert.True(bareExeBuild.ExitCode == 0, bareExeBuild.Output);

            var noEditorConfigBuild = DotnetCli.Run("build -c Release --no-incremental -p:GenerateMSBuildEditorConfigFile=false", warnOverrideDir);
            Assert.True(noEditorConfigBuild.ExitCode == 0, noEditorConfigBuild.Output);

            // If Roslyn skips Trulic.SourceGenerator (even with CS9057 suppressed AND a referenced friend assembly
            // granting InternalsVisibleTo), the partial-method sentinel fails CoreCompile with unsuppressible CS8795.
            var friendDir = Path.Combine(workDir, "FriendLib.Domain");
            Directory.CreateDirectory(friendDir);
            File.WriteAllText(Path.Combine(friendDir, "trulic.json"), """{ "layout": "in-host" }""");
            File.WriteAllText(Path.Combine(friendDir, "Friend.trulic"), "module FriendLib.Rules\ntype Count: Integer\n");
            File.WriteAllText(Path.Combine(friendDir, "FriendLib.Domain.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <InternalsVisibleTo Include="SkippedGen.Domain" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                </Project>
                """);

            var skippedGenDir = Path.Combine(workDir, "SkippedGen.Domain");
            Directory.CreateDirectory(skippedGenDir);
            File.WriteAllText(Path.Combine(skippedGenDir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(skippedGenDir, "Alias.trulic"), "module SkippedGen.Rules\ntype Qty: Integer\n");
            File.WriteAllText(Path.Combine(skippedGenDir, "SkippedGen.Domain.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                    <NoWarn>CS9057</NoWarn>
                    <WarningsNotAsErrors>CS9057</WarningsNotAsErrors>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\FriendLib.Domain\FriendLib.Domain.csproj" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                  <Target Name="_SimulateSkippedGenerator" BeforeTargets="CoreCompile">
                    <ItemGroup>
                      <Analyzer Remove="@(Analyzer)" Condition="'%(Filename)' == 'Trulic.SourceGenerator'" />
                    </ItemGroup>
                  </Target>
                </Project>
                """);
            var skippedGenBuild = DotnetCli.Run("build -c Release --no-incremental", skippedGenDir);
            Assert.True(skippedGenBuild.ExitCode != 0, "Expected skipped generator to fail with CS8795 even with CS9057 suppressed and a friend assembly:\n" + skippedGenBuild.Output);
            Assert.Contains("CS8795", skippedGenBuild.Output, StringComparison.Ordinal);
            Assert.Contains("__RequireGenerator", skippedGenBuild.Output, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private static void AssertSymbolsMatchAssemblies(string packagePath)
    {
        using var package = ZipFile.OpenRead(packagePath);
        using var symbols = ZipFile.OpenRead(Path.ChangeExtension(packagePath, ".snupkg"));
        var expected = package.Entries
            .Where(e => e.Name.StartsWith("Trulic.", StringComparison.Ordinal) && e.Name.EndsWith(".dll", StringComparison.Ordinal))
            .Select(e => Path.ChangeExtension(e.FullName, ".pdb"))
            .Order(StringComparer.Ordinal).ToArray();
        var actual = symbols.Entries
            .Where(e => e.Name.EndsWith(".pdb", StringComparison.Ordinal))
            .Select(e => e.FullName)
            .Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }
}
