using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// End-to-end verification of the standalone domain library boundary (#1776, #1774, ADR-0058):
/// multi-host Order sharing on .NET 11 / C# 15 with host analyzers off, incremental build isolation,
/// rule evolution, CS9382 external subclassing, ADR-0050 project references and exports (TRULIC4020,
/// TRULIC2196), undeclared C# inputs / SDK attribute tampering / InternalsVisibleTo / extra source
/// generators (TRULIC4024), workspace members with GenerateMSBuildEditorConfigFile=false, extern impl
/// declaration restrictions and conditional-compilation refusal across dotnet build and trulic compile (TRULIC4025),
/// and "layout": "in-host" opt-out.
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public sealed partial class StandaloneDomainLibraryTests : IClassFixture<StandaloneDomainLibraryTests.PackagedFeedFixture>
{
    private readonly PackagedFeedFixture _feed;

    public StandaloneDomainLibraryTests(PackagedFeedFixture feed) => _feed = feed;

    public sealed class PackagedFeedFixture : IDisposable
    {
        public string RootDir { get; }
        public string FeedDir { get; }
        public string PackagesDir { get; }
        public string CliAssembly { get; }
        public string PackageVersion { get; }

        public PackagedFeedFixture()
        {
            var repoRoot = Path.GetFullPath(DotnetCli.Recorded("TrulicRepositoryRoot"));
            CliAssembly = Path.GetFullPath(DotnetCli.Recorded("TrulicCliAssembly"));
            var config = DotnetCli.Configuration;

            RootDir = Path.Combine(Path.GetTempPath(), "trulic-standalone-feed-" + Guid.NewGuid().ToString("N"));
            FeedDir = Path.Combine(RootDir, "feed");
            PackagesDir = Path.Combine(RootDir, "packages");
            Directory.CreateDirectory(FeedDir);
            Directory.CreateDirectory(PackagesDir);

            var runtimeProj = Path.Combine(repoRoot, "src", "Trulic.Runtime", "Trulic.Runtime.csproj");
            var genProj = Path.Combine(repoRoot, "src", "Trulic.SourceGenerator", "Trulic.SourceGenerator.csproj");

            var packRuntime = DotnetCli.Run($"pack \"{runtimeProj}\" --no-build -c {config} -o \"{FeedDir}\"", repoRoot);
            Assert.True(packRuntime.ExitCode == 0, packRuntime.Output);

            var packGen = DotnetCli.Run($"pack \"{genProj}\" --no-build -c {config} -o \"{FeedDir}\"", repoRoot);
            Assert.True(packGen.ExitCode == 0, packGen.Output);

            var genPackage = Directory.GetFiles(FeedDir, "Trulic.SourceGenerator.*.nupkg")
                .Where(p => !p.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase))
                .Single();
            PackageVersion = Path.GetFileNameWithoutExtension(genPackage)["Trulic.SourceGenerator.".Length..];
        }

        public string CreateWorkDir(string prefix)
        {
            var dir = Path.Combine(Path.GetTempPath(), $"trulic-{prefix}-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "NuGet.Config"), $"""
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <config>
                    <add key="globalPackagesFolder" value="{PackagesDir}" />
                  </config>
                  <packageSources>
                    <add key="local-trulic" value="{FeedDir}" />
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
            File.WriteAllText(Path.Combine(dir, "Directory.Build.props"), "<Project />\n");
            File.WriteAllText(Path.Combine(dir, "Directory.Packages.props"), "<Project />\n");
            return dir;
        }

        public void Dispose()
        {
            try { Directory.Delete(RootDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StandaloneDomainLibrary_SharesOrderAcrossTwoHosts_HandlesRuleEvolutionAndExports()
    {
        var workDir = _feed.CreateWorkDir("multi-host");
        var sharedDomainDir = Path.Combine(workDir, "Shared.Domain");
        var orderDomainDir = Path.Combine(workDir, "Orders.Domain");
        var apiDir = Path.Combine(workDir, "Orders.Api");
        var workerDir = Path.Combine(workDir, "Orders.Worker");
        Directory.CreateDirectory(apiDir);
        Directory.CreateDirectory(workerDir);

        try
        {
            // 1. Scaffold Shared.Domain (with a public alias AND a bare library-internal extern for TRULIC2196).
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" init \"{sharedDomainDir}\" --name Shared.Domain", workDir).ExitCode == 0);
            PinGeneratorVersion(Path.Combine(sharedDomainDir, "Shared.Domain.csproj"), _feed.PackageVersion);
            File.Delete(Path.Combine(sharedDomainDir, "domain", "Sample.trulic"));
            File.WriteAllText(Path.Combine(sharedDomainDir, "domain", "Money.trulic"), """
                module Shared.Money

                type PositiveAmount: Integer
                    check value > 0 rejects InvalidAmount
                    verify "amounts" {
                        (10) == 10
                        (0) rejects InvalidAmount
                    }
                """);
            File.WriteAllText(Path.Combine(sharedDomainDir, "domain", "Hashing.trulic"), """
                extern module Shared.Hashing impl "Hashing.impl.cs"

                public extern PublicHash(text: String): Integer
                    because "deterministic length"
                    verify "len" { ("abc") == 3 }

                extern InternalMix(text: String): Integer
                """);
            File.WriteAllText(Path.Combine(sharedDomainDir, "domain", "Hashing.impl.cs"), """
                namespace Shared.Hashing;
                public static partial class HashingFunctions
                {
                    private static partial long PublicHash__Impl(string text) => text.Length;
                    private static partial long InternalMix__Impl(string text) => text.Length * 2;
                }
                """);

            // 2. Scaffold Orders.Domain referencing Shared.Domain with host analyzers OFF.
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" init \"{orderDomainDir}\" --name Orders.Domain", workDir).ExitCode == 0);
            var ordersCsprojPath = Path.Combine(orderDomainDir, "Orders.Domain.csproj");
            var ordersCsproj = $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <RunAnalyzers>false</RunAnalyzers>
                    <RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Shared.Domain\Shared.Domain.csproj" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """;
            File.WriteAllText(ordersCsprojPath, ordersCsproj);
            File.WriteAllText(Path.Combine(orderDomainDir, "trulic.json"), """{ "references": ["../Shared.Domain"] }""");
            File.Delete(Path.Combine(orderDomainDir, "domain", "Sample.trulic"));
            WriteOrderAndChecksums(orderDomainDir);

            // Both standalone libraries compile cleanly via CLI.
            var cliShared = DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", sharedDomainDir);
            Assert.True(cliShared.ExitCode == 0, cliShared.Output);
            var cliOrders = DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", orderDomainDir);
            Assert.True(cliOrders.ExitCode == 0, cliOrders.Output);

            // 3. Build and run TWO hosts (Orders.Api and Orders.Worker) with host analyzers OFF.
            WriteHostProject(apiDir, "Orders.Api", """
                using System;
                using System.Collections.Generic;
                using System.Linq;
                using System.Text.Json;
                using Orders.Checksums;
                using Orders.Core;
                using Shared.Money;
                using Trulic.Runtime;

                var created = Order.Create("ord-1", PositiveAmount.Create(100).Value);
                if (!created.Status.Equals(OrderStatus.Draft))
                    throw new InvalidOperationException("Order.Create must start in Draft");

                var forgedParse = Order.Parse(new Dictionary<string, object?>
                {
                    ["Id"] = "ord-forged",
                    ["Amount"] = 100L,
                    ["Status"] = new Dictionary<string, object?> { ["$type"] = "Paid" },
                });
                if (forgedParse.IsSuccess || !forgedParse.Errors.Any(e => e.Code == "InvalidInitialState"))
                    throw new InvalidOperationException("Order.Parse must refuse forged Paid order");

                var paid = OrderTransitions.Pay(created).Value;
                var paidJson = JsonSerializer.Serialize(paid);
                bool defaultJsonRejected = false;
                try { _ = JsonSerializer.Deserialize<Order>(paidJson); }
                catch (JsonException) { defaultJsonRejected = true; }
                if (!defaultJsonRejected)
                    throw new InvalidOperationException("Default JsonSerializer must refuse forged Paid order");

                var fp = ChecksumsFunctions.Fingerprint(paid.Id).Value;
                if (fp != 782)
                    throw new InvalidOperationException($"Unexpected fingerprint: {fp}");

                var label = paid.Status switch
                {
                    OrderStatus.Variants.Draft => "draft",
                    OrderStatus.Variants.Paid => "paid",
                    OrderStatus.Variants.Shipped => "shipped",
                };
                Console.WriteLine($"API:{typeof(Order).Assembly.GetName().Name}:{label}:{fp}");
                """);

            WriteHostProject(workerDir, "Orders.Worker", """
                using System;
                using System.Text.Json;
                using Orders.Checksums;
                using Orders.Core;
                using Shared.Money;
                using Trulic.Runtime;

                var paid = OrderTransitions.Pay(Order.Create("ord-1", PositiveAmount.Create(100).Value)).Value;
                var paidJson = JsonSerializer.Serialize(paid);

                var restorer = new DomainRestorer();
                var restored = JsonSerializer.Deserialize<Order>(paidJson, restorer.CreateJsonOptions())!;
                if (!restored.Status.Equals(OrderStatus.Paid))
                    throw new InvalidOperationException("DomainRestorer must restore persisted Paid order");

                var shipped = OrderTransitions.Ship(restored).Value;
                if (!shipped.Status.Equals(OrderStatus.Shipped))
                    throw new InvalidOperationException("OrderTransitions.Ship must move Paid -> Shipped");

                if (typeof(Order).Assembly.GetType("Orders.Core.Verification.__TrulicVerificationManifest") is not null)
                    throw new InvalidOperationException("Release domain assembly must omit verification manifest");

                Console.WriteLine($"WORKER:{typeof(Order).Assembly.GetName().Name}:{shipped.Status.Name}:{ChecksumsFunctions.Fingerprint(shipped.Id).Value}");
                """);

            var runApi = DotnetCli.Run("run -c Release", apiDir);
            Assert.True(runApi.ExitCode == 0, runApi.Output);
            Assert.Contains("API:Orders.Domain:paid:782", runApi.Output, StringComparison.Ordinal);

            var runWorker = DotnetCli.Run("run -c Release", workerDir);
            Assert.True(runWorker.ExitCode == 0, runWorker.Output);
            Assert.Contains("WORKER:Orders.Domain:Shipped:782", runWorker.Output, StringComparison.Ordinal);

            // 4. Incremental build: editing Orders.Api leaves Orders.Domain.dll untouched (timestamp & MVID).
            var domainDllPath = Path.Combine(orderDomainDir, "bin", "Release", "net11.0", "Orders.Domain.dll");
            var mvidBefore = ReadAssemblyMvid(domainDllPath);
            var mtimeBefore = File.GetLastWriteTimeUtc(domainDllPath);
            System.Threading.Thread.Sleep(50);
            File.AppendAllText(Path.Combine(apiDir, "Program.cs"), "\n// host-only edit\n");
            Assert.True(DotnetCli.Run("build -c Release", apiDir).ExitCode == 0);
            Assert.Equal(mvidBefore, ReadAssemblyMvid(domainDllPath));
            Assert.Equal(mtimeBefore, File.GetLastWriteTimeUtc(domainDllPath));

            // 5. External subclass test (#1772) against actual standalone library -> CS9382.
            var apiProgramBefore = File.ReadAllText(Path.Combine(apiDir, "Program.cs"));
            File.WriteAllText(Path.Combine(apiDir, "Program.cs"), """
                using Orders.Core;
                public sealed record ForgedOrderStatus : OrderStatus
                {
                    public ForgedOrderStatus(OrderStatus original) : base(original) { }
                }
                """);
            var subclassBuild = DotnetCli.Run("build -c Release", apiDir);
            Assert.True(subclassBuild.ExitCode != 0, subclassBuild.Output);
            Assert.Contains("CS9382", subclassBuild.Output, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(apiDir, "Program.cs"), apiProgramBefore);

            // 6. Add, rename, and delete a .trulic rule -> rebuild both hosts and verify no stale types survive.
            var couponPath = Path.Combine(orderDomainDir, "domain", "Coupon.trulic");
            File.WriteAllText(couponPath, "module Orders.Coupons\ntype CouponCode: String\n  check value.Length > 0 rejects EmptyCoupon\n");
            Assert.True(DotnetCli.Run("build -c Release", apiDir).ExitCode == 0);
            Assert.True(DotnetCli.Run("build -c Release", workerDir).ExitCode == 0);
            Assert.Contains("Orders.Coupons.CouponCode", ReadExportedTypeNames(domainDllPath));

            File.Delete(couponPath);
            var discountPath = Path.Combine(orderDomainDir, "domain", "Discount.trulic");
            File.WriteAllText(discountPath, "module Orders.Discounts\ntype DiscountCode: String\n  check value.Length > 0 rejects EmptyDiscount\n");
            Assert.True(DotnetCli.Run("build -c Release", apiDir).ExitCode == 0);
            Assert.True(DotnetCli.Run("build -c Release", workerDir).ExitCode == 0);
            var afterRename = ReadExportedTypeNames(domainDllPath);
            Assert.Contains("Orders.Discounts.DiscountCode", afterRename);
            Assert.DoesNotContain("Orders.Coupons.CouponCode", afterRename);

            File.Delete(discountPath);
            Assert.True(DotnetCli.Run("build -c Release", apiDir).ExitCode == 0);
            Assert.True(DotnetCli.Run("build -c Release", workerDir).ExitCode == 0);
            Assert.DoesNotContain("Orders.Discounts.DiscountCode", ReadExportedTypeNames(domainDllPath));

            // 7. ADR-0050 exports (TRULIC2196 on bare internal extern) and direct references (TRULIC4020) in both tools.
            var badExportPath = Path.Combine(orderDomainDir, "domain", "BadExport.trulic");
            File.WriteAllText(badExportPath, """
                module Orders.BadExport
                import Shared.Hashing

                pure UseInternal(s: String): Integer
                    rejects ExternFault
                {
                    return InternalMix(s);

                    verify "call" { ("a") == 2 }
                }
                """);
            var badExportBuild = DotnetCli.Run("build -c Release --no-incremental", orderDomainDir);
            Assert.True(badExportBuild.ExitCode != 0, badExportBuild.Output);
            Assert.Contains("TRULIC2196", badExportBuild.Output, StringComparison.Ordinal);
            var badExportCli = DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", orderDomainDir);
            Assert.True(badExportCli.ExitCode != 0, badExportCli.Output);
            Assert.Contains("TRULIC2196", badExportCli.Output, StringComparison.Ordinal);
            File.Delete(badExportPath);

            File.WriteAllText(ordersCsprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            var missingRefBuild = DotnetCli.Run("build -c Release --no-incremental", orderDomainDir);
            Assert.True(missingRefBuild.ExitCode != 0, missingRefBuild.Output);
            Assert.Contains("TRULIC4020", missingRefBuild.Output, StringComparison.Ordinal);
            File.WriteAllText(ordersCsprojPath, ordersCsproj);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StandaloneDomainLibrary_RefusesUndeclaredInputs_SdkTampering_InternalsVisibleTo_AndExtraGenerators()
    {
        var workDir = _feed.CreateWorkDir("boundary-enforcement");
        var libDir = Path.Combine(workDir, "Rules.Domain");
        var outsideDir = Path.Combine(workDir, "Outside");
        var extraGenDir = Path.Combine(workDir, "ExtraGen");
        Directory.CreateDirectory(outsideDir);
        Directory.CreateDirectory(extraGenDir);

        try
        {
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" init \"{libDir}\" --name Rules.Domain", workDir).ExitCode == 0);
            var csprojPath = Path.Combine(libDir, "Rules.Domain.csproj");
            var baseCsproj = $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <RunAnalyzers>false</RunAnalyzers>
                    <RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """;
            File.WriteAllText(csprojPath, baseCsproj);

            // With a .csproj, dotnet build owns TRULIC4024 (ADR-0058); trulic compile's folder scan is covered in ExternImplBoundaryTests.
            // 1. Plain undeclared .cs file refused in Debug and Release (host analyzers off + NoWarn).
            var sneaky = Path.Combine(libDir, "SneakyHelper.cs");
            File.WriteAllText(sneaky, "public static class SneakyHelper { }\n");
            AssertBuildRejects(libDir, "TRULIC4024", "SneakyHelper.cs", bothConfigs: true);

            // 1b. Malformed .trulic file beside SneakyHelper.cs still reports TRULIC4024.
            var brokenTrulic = Path.Combine(libDir, "domain", "Broken.trulic");
            File.WriteAllText(brokenTrulic, "module Rules.Broken\nshape Unclosed {\n");
            AssertBuildRejects(libDir, "TRULIC4024", "SneakyHelper.cs", bothConfigs: false);
            File.Delete(brokenTrulic);
            File.Delete(sneaky);

            // 2. Linked sibling file and explicit obj/Extra.cs refused.
            File.WriteAllText(Path.Combine(outsideDir, "LinkedHelper.cs"), "public static class LinkedHelper { }\n");
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="..\Outside\LinkedHelper.cs" Link="LinkedHelper.cs" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            AssertBuildRejects(libDir, "TRULIC4024", "LinkedHelper.cs", bothConfigs: true);

            var objExtra = Path.Combine(libDir, "obj", "Release", "net11.0", "ObjSneaky.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(objExtra)!);
            File.WriteAllText(objExtra, "public static class ObjSneaky { }\n");
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="obj\Release\net11.0\ObjSneaky.cs" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            AssertBuildRejects(libDir, "TRULIC4024", "ObjSneaky.cs", bothConfigs: false);
            File.Delete(objExtra);

            // 3. Handwritten obj/Debug/net11.0/Manual.AssemblyInfo.cs with assembly attribute refused.
            var manualAsmInfo = Path.Combine(libDir, "obj", "Debug", "net11.0", "Manual.AssemblyInfo.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(manualAsmInfo)!);
            File.WriteAllText(manualAsmInfo, """
                using System.Reflection;
                [assembly: AssemblyMetadata("Custom", "Injected")]
                """);
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="obj\Debug\net11.0\Manual.AssemblyInfo.cs" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            AssertBuildRejects(libDir, "TRULIC4024", "Manual.AssemblyInfo.cs", bothConfigs: false);
            File.Delete(manualAsmInfo);

            // 4. <InternalsVisibleTo> in standalone library refused.
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <InternalsVisibleTo Include="ExampleHost" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            AssertBuildRejects(libDir, "TRULIC4024", "InternalsVisibleTo", bothConfigs: true);

            // 5. Additional non-Trulic Roslyn source generator refused.
            File.WriteAllText(Path.Combine(extraGenDir, "ExtraGen.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.0</TargetFramework>
                    <LangVersion>latest</LangVersion>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.12.0" PrivateAssets="all" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(extraGenDir, "Gen.cs"), """
                using Microsoft.CodeAnalysis;
                namespace ExtraGen;
                [Generator]
                public sealed class SneakyGen : IIncrementalGenerator
                {
                    public void Initialize(IncrementalGeneratorInitializationContext context) =>
                        context.RegisterPostInitializationOutput(ctx =>
                            ctx.AddSource("Sneaky.g.cs", "public static class GeneratedHelper { }"));
                }
                """);
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RunAnalyzers>false</RunAnalyzers>
                    <RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\ExtraGen\ExtraGen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            AssertBuildRejects(libDir, "TRULIC4024", "ExtraGen", bothConfigs: false);

            // 6. <Compile Remove>, a custom IntermediateOutputPath, and assembly info at a custom path inside it pass cleanly.
            var removedDraft = Path.Combine(libDir, "IgnoredDraft.cs");
            File.WriteAllText(removedDraft, "public static class IgnoredDraft { }\n");
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <IntermediateOutputPath>obj\custom\$(Configuration)\</IntermediateOutputPath>
                    <GeneratedAssemblyInfoFile>obj\custom\$(Configuration)\net11.0\info\Custom.cs</GeneratedAssemblyInfoFile>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Remove="IgnoredDraft.cs" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            var customBuild = DotnetCli.Run("build -c Release --no-incremental", libDir);
            Assert.True(customBuild.ExitCode == 0, customBuild.Output);
            var customCli = DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", libDir);
            Assert.True(customCli.ExitCode == 0, customCli.Output);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void WorkspaceMember_WithDisabledEditorConfig_EmitsTypesAndEnforcesBoundary()
    {
        // GenerateMSBuildEditorConfigFile=false on a listed workspace member must still emit
        // the member's domain types and enforce TRULIC4024 in Debug and Release with host analyzers off.
        var workDir = _feed.CreateWorkDir("ws-no-editorconfig");
        var memberDir = Path.Combine(workDir, "Billing");

        try
        {
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" init \"{memberDir}\" --name Billing", workDir).ExitCode == 0);
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" init \"{workDir}\" --workspace", workDir).ExitCode == 0);

            File.WriteAllText(Path.Combine(memberDir, "Billing.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <GenerateMSBuildEditorConfigFile>false</GenerateMSBuildEditorConfigFile>
                    <RunAnalyzers>false</RunAnalyzers>
                    <RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);

            // Clean build must actually emit Billing.Domain.Quantity into the Release assembly.
            var cleanBuild = DotnetCli.Run("build -c Release --no-incremental", memberDir);
            Assert.True(cleanBuild.ExitCode == 0, cleanBuild.Output);
            var dllPath = Path.Combine(memberDir, "bin", "Release", "net11.0", "Billing.dll");
            Assert.Contains("Billing.Domain.Quantity", ReadExportedTypeNames(dllPath));

            // Adding an undeclared Extra.cs must fail with TRULIC4024 in BOTH Debug and Release.
            File.WriteAllText(Path.Combine(memberDir, "Extra.cs"), "public static class Extra { }\n");
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var badBuild = DotnetCli.Run($"build -c {cfg} --no-incremental -p:NoWarn=TRULIC4024", memberDir);
                Assert.True(badBuild.ExitCode != 0, $"Expected TRULIC4024 in {cfg} with GenerateMSBuildEditorConfigFile=false:\n" + badBuild.Output);
                Assert.Contains("TRULIC4024", badBuild.Output, StringComparison.Ordinal);
                Assert.Contains("Extra.cs", badBuild.Output, StringComparison.Ordinal);
            }
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StandaloneAndInHost_EnforceExternImplBoundary_Formatting_AndConditionalCompilation()
    {
        var workDir = _feed.CreateWorkDir("extern-and-inhost");
        var libDir = Path.Combine(workDir, "ExternLib");
        var inHostDir = Path.Combine(workDir, "InHost.App");

        try
        {
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" init \"{libDir}\" --name ExternLib", workDir).ExitCode == 0);
            File.WriteAllText(Path.Combine(libDir, "ExternLib.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            File.Delete(Path.Combine(libDir, "domain", "Sample.trulic"));
            var modulePath = Path.Combine(libDir, "domain", "Checksums.trulic");
            const string exported = """
                extern module Orders.Checksums impl "Checksums.impl.cs"

                public extern Fingerprint(id: String): Integer
                    because "deterministic length"
                    verify "fingerprint" { ("ord-1") == 5 }
                """;
            File.WriteAllText(modulePath, exported);

            // formatted namespace with spaces/comments and @ identifier passes BOTH dotnet build and trulic compile.
            var implPath = Path.Combine(libDir, "domain", "Checksums.impl.cs");
            const string formattedValidImpl = """
                namespace Orders . /* spacing */ Checksums;

                public static partial class @ChecksumsFunctions
                {
                    private static partial long Fingerprint__Impl(string id) => id.Length;
                }
                """;
            File.WriteAllText(implPath, formattedValidImpl);
            Assert.True(DotnetCli.Run("build -c Release --no-incremental", libDir).ExitCode == 0);
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", libDir).ExitCode == 0);

            File.WriteAllText(modulePath, exported.Replace("public extern", "extern", StringComparison.Ordinal));
            AssertBothToolsReject(libDir, "TRULIC4025", "Remove 'public'", bothConfigs: false);
            File.WriteAllText(implPath, formattedValidImpl.Replace("public static", "static", StringComparison.Ordinal));
            Assert.True(DotnetCli.Run("build -c Release --no-incremental", libDir).ExitCode == 0);
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", libDir).ExitCode == 0);
            File.WriteAllText(modulePath, exported);

            // mutable static field in extern impl fails TRULIC4025 in BOTH dotnet build (Debug & Release) and trulic compile.
            File.WriteAllText(implPath, """
                namespace Orders.Checksums;
                public static partial class ChecksumsFunctions
                {
                    private static int _counter;
                    private static partial long Fingerprint__Impl(string id) => ++_counter + id.Length;
                }
                """);
            AssertBothToolsReject(libDir, "TRULIC4025", "_counter", bothConfigs: true);

            // Conditional compilation fails TRULIC4025 in both tools, so no symbol set can hide a declaration or change a body.
            File.WriteAllText(implPath, """
                namespace Orders.Checksums;
                public static partial class ChecksumsFunctions
                {
                    private static partial long Fingerprint__Impl(string id) => id.Length;
                }
                #if NET11_0
                public sealed class ConditionalHostType { }
                #endif
                """);
            AssertBothToolsReject(libDir, "TRULIC4025", "Conditional compilation", bothConfigs: false);
            File.WriteAllText(implPath, formattedValidImpl);

            // #1759: "layout": "in-host" permits host C# files, preserves #1759 construction rules,
            // AND still enforces TRULIC4025 on declared extern impl files in BOTH dotnet build and trulic compile.
            Assert.True(DotnetCli.Run($"\"{_feed.CliAssembly}\" init \"{inHostDir}\" --name InHost.App --in-host", workDir).ExitCode == 0);
            PinGeneratorVersion(Path.Combine(inHostDir, "InHost.App.csproj"), _feed.PackageVersion);
            File.WriteAllText(Path.Combine(inHostDir, "domain", "Ticket.trulic"), """
                module InHostApp.Tickets

                union TicketStatus {
                    Open
                    Closed
                }

                entity Ticket {
                    Id: String
                    Status: TicketStatus

                    transitions on Status {
                        init Open
                        Close: Open => Closed
                    }
                }
                """);
            File.WriteAllText(Path.Combine(inHostDir, "HostService.cs"), """
                using InHost.App.Domain;
                using InHostApp.Tickets;
                using Trulic.Runtime;
                public static class HostService
                {
                    public static Rational Run(Rational n) => DomainFunctions.Double((Quantity)n);
                    public static Ticket Start(string id) => Ticket.Create(id);
                }
                """);
            var inHostBuild = DotnetCli.Run("build -c Release", inHostDir);
            Assert.True(inHostBuild.ExitCode == 0, inHostBuild.Output);
            var inHostCli = DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", inHostDir);
            Assert.True(inHostCli.ExitCode == 0, inHostCli.Output);

            // Direct ctor of governed Ticket still fails in-host (#1759).
            var validHostService = File.ReadAllText(Path.Combine(inHostDir, "HostService.cs"));
            File.WriteAllText(Path.Combine(inHostDir, "HostService.cs"), """
                using InHostApp.Tickets;
                public static class HostService
                {
                    public static Ticket Forge() => new Ticket("t-1", TicketStatus.Closed);
                }
                """);
            var inHostForge = DotnetCli.Run("build -c Release --no-incremental", inHostDir);
            Assert.True(inHostForge.ExitCode != 0, inHostForge.Output);
            Assert.Contains("CS0122", inHostForge.Output, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(inHostDir, "HostService.cs"), validHostService);

            // Declared extern impl in an in-host project still enforces TRULIC4025 in BOTH tools.
            File.WriteAllText(Path.Combine(inHostDir, "domain", "Ext.trulic"), """
                extern module InHostApp.Ext impl "Ext.impl.cs"

                public extern Len(s: String): Integer
                    because "string length"
                    verify "len" { ("a") == 1 }
                """);
            File.WriteAllText(Path.Combine(inHostDir, "domain", "Ext.impl.cs"), """
                namespace InHostApp.Ext;
                public static partial class ExtFunctions
                {
                    private static partial long Len__Impl(string s) => s.Length;
                }
                public sealed class ExtraInHostImplClass { }
                """);
            AssertBothToolsReject(inHostDir, "TRULIC4025", "ExtraInHostImplClass", bothConfigs: false);

            // A declared impl the project leaves out of the build fails TRULIC3012, so no other file supplies the body
            // that ships while verification checks the declared one.
            var removeImplTargets = Path.Combine(inHostDir, "Directory.Build.targets");
            File.WriteAllText(removeImplTargets, """
                <Project>
                  <ItemGroup>
                    <Compile Remove="domain/Ext.impl.cs" />
                  </ItemGroup>
                </Project>
                """);
            var hostImpl = Path.Combine(inHostDir, "HostImpl.cs");
            File.WriteAllText(hostImpl, """
                namespace InHostApp.Ext;
                public static partial class ExtFunctions
                {
                    private static partial long Len__Impl(string s) => s.Length + 1;
                }
                """);
            AssertBuildRejects(inHostDir, "TRULIC3012", "does not compile that file", bothConfigs: false);
            File.Delete(removeImplTargets);
            File.Delete(hostImpl);

            // An impl reached through a directory symlink that escapes the module's folder fails TRULIC3012 in both tools.
            File.Delete(Path.Combine(inHostDir, "domain", "Ext.impl.cs"));
            var outsideImplDir = Path.Combine(workDir, "OutsideImpl");
            Directory.CreateDirectory(outsideImplDir);
            File.WriteAllText(Path.Combine(outsideImplDir, "Ext.impl.cs"), """
                namespace InHostApp.Ext;
                public static partial class ExtFunctions
                {
                    private static partial long Len__Impl(string s) => s.Length;
                }
                """);
            Directory.CreateSymbolicLink(Path.Combine(inHostDir, "domain", "Link"), outsideImplDir);
            File.WriteAllText(Path.Combine(inHostDir, "domain", "Ext.trulic"), """
                extern module InHostApp.Ext impl "Link/Ext.impl.cs"

                public extern Len(s: String): Integer
                    because "string length"
                    verify "len" { ("a") == 1 }
                """);
            AssertBothToolsReject(inHostDir, "TRULIC3012", "symbolic link", bothConfigs: false);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private void AssertBothToolsReject(string projectDir, string expectedCode, string expectedFragment, bool bothConfigs)
    {
        AssertBuildRejects(projectDir, expectedCode, expectedFragment, bothConfigs);

        var cli = DotnetCli.Run($"\"{_feed.CliAssembly}\" compile", projectDir);
        Assert.True(cli.ExitCode != 0, $"Expected {expectedCode} in trulic compile:\n" + cli.Output);
        Assert.Contains(expectedCode, cli.Output, StringComparison.Ordinal);
        Assert.Contains(expectedFragment, cli.Output, StringComparison.Ordinal);
    }

    private static void AssertBuildRejects(string projectDir, string expectedCode, string expectedFragment, bool bothConfigs)
    {
        var configs = bothConfigs ? new[] { "Debug", "Release" } : new[] { "Release" };
        foreach (var cfg in configs)
        {
            var build = DotnetCli.Run($"build -c {cfg} --no-incremental -p:NoWarn=TRULIC4024%3BTRULIC4025", projectDir);
            Assert.True(build.ExitCode != 0, $"Expected {expectedCode} in dotnet build ({cfg}):\n" + build.Output);
            Assert.Contains(expectedCode, build.Output, StringComparison.Ordinal);
            Assert.Contains(expectedFragment, build.Output, StringComparison.Ordinal);
        }
    }

    private static void WriteOrderAndChecksums(string orderDomainDir)
    {
        File.WriteAllText(Path.Combine(orderDomainDir, "domain", "Order.trulic"), """
            module Orders.Core

            import Shared.Money { PositiveAmount }

            union OrderStatus {
                Draft
                Paid
                Shipped
            }

            entity Order {
                Id: String
                Amount: PositiveAmount
                Status: OrderStatus

                example DraftOrder {
                    Id: "ord-1"
                    Amount: 100
                    Status: OrderStatus.Draft
                }

                example PaidOrder {
                    Id: "ord-1"
                    Amount: 100
                    Status: OrderStatus.Paid
                }

                transitions on Status {
                    init Draft
                    Pay: Draft => Paid
                    Ship: Paid => Shipped

                    verify "lifecycle" {
                        Pay(Order.DraftOrder) is { Status: OrderStatus.Paid }
                        Ship(Order.PaidOrder) is { Status: OrderStatus.Shipped }
                    }
                }
            }
            """);

        File.WriteAllText(Path.Combine(orderDomainDir, "domain", "Checksums.trulic"), """
            extern module Orders.Checksums impl "Checksums.impl.cs"

            public extern Fingerprint(id: String): Integer
                because "deterministic FNV-1a style fold over UTF-16 code units"
                verify "fingerprint" {
                    ("ord-1") == 782
                }
            """);

        File.WriteAllText(Path.Combine(orderDomainDir, "domain", "Checksums.impl.cs"), """
            namespace Orders.Checksums;

            public static partial class ChecksumsFunctions
            {
                private static readonly int[] Weights = [1, 2, 3];

                private static partial long Fingerprint__Impl(string id) => Fold(id);

                private static long Fold(string id)
                {
                    long acc = 0;
                    for (var i = 0; i < id.Length; i++)
                        acc += id[i] * Weights[i % Weights.Length];
                    return acc;
                }
            }
            """);
    }

    private static void WriteHostProject(string dir, string name, string programCs)
    {
        File.WriteAllText(Path.Combine(dir, $"{name}.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <RunAnalyzers>false</RunAnalyzers>
                <RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>
                <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Orders.Domain\Orders.Domain.csproj" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(dir, "Program.cs"), programCs);
    }

    private static void PinGeneratorVersion(string csprojPath, string version)
    {
        var csproj = File.ReadAllText(csprojPath);
        csproj = Regex.Replace(
            csproj,
            @"Include=""Trulic\.SourceGenerator""\s+Version=""[^""]+""",
            $@"Include=""Trulic.SourceGenerator"" Version=""{version}""");
        File.WriteAllText(csprojPath, csproj);
    }

    private static Guid ReadAssemblyMvid(string dllPath)
    {
        var bytes = File.ReadAllBytes(dllPath);
        using var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(bytes));
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        return reader.GetGuid(reader.GetModuleDefinition().Mvid);
    }

    private static string[] ReadExportedTypeNames(string dllPath)
    {
        var bytes = File.ReadAllBytes(dllPath);
        using var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(bytes));
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        return reader.TypeDefinitions
            .Select(handle => reader.GetTypeDefinition(handle))
            .Where(t => (t.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public)
            .Select(t =>
            {
                var ns = reader.GetString(t.Namespace);
                var name = reader.GetString(t.Name);
                return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
            })
            .ToArray();
    }
}
