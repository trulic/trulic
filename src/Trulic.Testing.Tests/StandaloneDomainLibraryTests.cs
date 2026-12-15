using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// End-to-end verification of the standalone domain library boundary (#1776, #1774, ADR-0055):
/// - Two hosts (API + Worker) referencing one standalone Order domain library on .NET 11 / C# 15
///   with host analyzers disabled, exercising #1765 creation, transition, and DomainRestorer rules.
/// - External subclass rejection (CS9382) against the actual standalone domain library.
/// - Incremental build isolation: editing a host project leaves the domain assembly unchanged.
/// - Rule evolution: adding, renaming, and deleting a .trulic module rebuilds both hosts with zero stale types.
/// - Declared extern module + impl file accepted by both dotnet build and trulic compile.
/// - Undeclared C# inputs (plain, explicit Compile, linked Compile, handwritten obj/ file) and
///   unrelated declarations inside an extern impl file (subclass, public/internal helper) refused
///   in both Debug and Release with host analyzers off and NoWarn=TRULIC4024;TRULIC4025.
/// - "layout": "in-host" permits host C# beside .trulic files while keeping public construction rules.
/// - ADR-0050 project ownership, direct references (TRULIC4020), and exports preserved across standalone libraries.
/// - Verification remains separate from ordinary Release builds (no verification manifest in Release output).
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public sealed class StandaloneDomainLibraryTests
{
    [Fact]
    public void StandaloneDomainLibrary_SharesOrderAcrossTwoHosts_AndEnforcesBoundary()
    {
        var repoRoot = Path.GetFullPath(DotnetCli.Recorded("TrulicRepositoryRoot"));
        var cliAssembly = Path.GetFullPath(DotnetCli.Recorded("TrulicCliAssembly"));
        var config = DotnetCli.Configuration;

        var workDir = Path.Combine(Path.GetTempPath(), "trulic-standalone-lib-" + Guid.NewGuid().ToString("N"));
        var feedDir = Path.Combine(workDir, "feed");
        var packagesDir = Path.Combine(workDir, "packages");
        var sharedDomainDir = Path.Combine(workDir, "Shared.Domain");
        var orderDomainDir = Path.Combine(workDir, "Orders.Domain");
        var apiDir = Path.Combine(workDir, "Orders.Api");
        var workerDir = Path.Combine(workDir, "Orders.Worker");
        var externalSharedDir = Path.Combine(workDir, "ExternalHostCode");

        Directory.CreateDirectory(feedDir);
        Directory.CreateDirectory(packagesDir);
        Directory.CreateDirectory(apiDir);
        Directory.CreateDirectory(workerDir);
        Directory.CreateDirectory(externalSharedDir);

        try
        {
            // 1. Pack Trulic.Runtime and Trulic.SourceGenerator to a local feed.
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

            WriteIsolatedNuGetConfig(workDir, feedDir, packagesDir);

            // 2. Scaffold two standalone domain libraries (`Shared.Domain` referenced by `Orders.Domain`)
            //    to verify ADR-0050 project ownership, direct references, and exports stay intact.
            var initShared = DotnetCli.Run($"\"{cliAssembly}\" init \"{sharedDomainDir}\" --name Shared.Domain", workDir);
            Assert.True(initShared.ExitCode == 0, initShared.Output);
            PinGeneratorVersion(Path.Combine(sharedDomainDir, "Shared.Domain.csproj"), version);
            File.Delete(Path.Combine(sharedDomainDir, "domain", "Sample.trulic"));
            File.WriteAllText(Path.Combine(sharedDomainDir, "domain", "Money.trulic"), """
                module Shared.Money

                type PositiveAmount: Integer
                    check value > 0 rejects InvalidAmount
                    verify "amounts" {
                        (10) == 10
                        (0) rejects InvalidAmount
                    }

                private type SecretNote: String
                """);

            var initOrders = DotnetCli.Run($"\"{cliAssembly}\" init \"{orderDomainDir}\" --name Orders.Domain", workDir);
            Assert.True(initOrders.ExitCode == 0, initOrders.Output);
            var ordersCsprojPath = Path.Combine(orderDomainDir, "Orders.Domain.csproj");
            PinGeneratorVersion(ordersCsprojPath, version);
            File.WriteAllText(ordersCsprojPath, $"""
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
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(Path.Combine(orderDomainDir, "trulic.json"), """
                {
                  "references": ["../Shared.Domain"]
                }
                """);

            File.Delete(Path.Combine(orderDomainDir, "domain", "Sample.trulic"));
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

            // Add a declared extern module + valid pure impl file inside the standalone library.
            File.WriteAllText(Path.Combine(orderDomainDir, "domain", "Checksums.trulic"), """
                extern module Orders.Checksums impl "Checksums.impl.cs"

                public extern Fingerprint(id: String): Integer
                    because "deterministic FNV-1a style fold over UTF-16 code units"
                    verify "fingerprint" {
                        ("ord-1") == 782
                    }
                """);

            const string validImpl = """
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
                """;
            var implPath = Path.Combine(orderDomainDir, "domain", "Checksums.impl.cs");
            File.WriteAllText(implPath, validImpl);

            // Verify CLI compile on both standalone libraries.
            var cliShared = DotnetCli.Run($"\"{cliAssembly}\" compile", sharedDomainDir);
            Assert.True(cliShared.ExitCode == 0, cliShared.Output);
            var cliOrders = DotnetCli.Run($"\"{cliAssembly}\" compile", orderDomainDir);
            Assert.True(cliOrders.ExitCode == 0, cliOrders.Output);

            // 3. Create TWO hosts (Orders.Api and Orders.Worker) with host analyzers OFF.
            WriteHostProject(apiDir, "Orders.Api", """
                using System;
                using System.Collections.Generic;
                using System.Linq;
                using System.Text.Json;
                using Orders.Checksums;
                using Orders.Core;
                using Shared.Money;
                using Trulic.Runtime;

                // #1765 creation rules: Order.Create starts in Draft; forged Paid order is refused.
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

                // Declared extern runs cleanly.
                var fp = ChecksumsFunctions.Fingerprint(paid.Id).Value;
                if (fp != 782)
                    throw new InvalidOperationException($"Unexpected fingerprint: {fp}");

                // Exhaustive switch on closed union without fallback.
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

                // Simulate receiving a persisted Paid order JSON and restoring it explicitly via DomainRestorer.
                var paid = OrderTransitions.Pay(Order.Create("ord-1", PositiveAmount.Create(100).Value)).Value;
                var paidJson = JsonSerializer.Serialize(paid);

                var restorer = new DomainRestorer();
                var restored = JsonSerializer.Deserialize<Order>(paidJson, restorer.CreateJsonOptions())!;
                if (!restored.Status.Equals(OrderStatus.Paid))
                    throw new InvalidOperationException("DomainRestorer must restore persisted Paid order");

                var shipped = OrderTransitions.Ship(restored).Value;
                if (!shipped.Status.Equals(OrderStatus.Shipped))
                    throw new InvalidOperationException("OrderTransitions.Ship must move Paid -> Shipped");

                // Verification stays separate from ordinary Release builds (no manifest type in Release assembly).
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
            Assert.True(File.Exists(domainDllPath), "Expected built Orders.Domain.dll");
            var mvidBefore = ReadAssemblyMvid(domainDllPath);
            var mtimeBefore = File.GetLastWriteTimeUtc(domainDllPath);

            System.Threading.Thread.Sleep(50);
            File.AppendAllText(Path.Combine(apiDir, "Program.cs"), "\n// host-only edit\n");
            var rebuildApi = DotnetCli.Run("build -c Release", apiDir);
            Assert.True(rebuildApi.ExitCode == 0, rebuildApi.Output);
            Assert.Equal(mvidBefore, ReadAssemblyMvid(domainDllPath));
            Assert.Equal(mtimeBefore, File.GetLastWriteTimeUtc(domainDllPath));

            // 5. Repeat #1772 external subclass test against the actual standalone domain library -> CS9382.
            var apiProgramBefore = File.ReadAllText(Path.Combine(apiDir, "Program.cs"));
            File.WriteAllText(Path.Combine(apiDir, "Program.cs"), """
                using Orders.Core;
                public sealed record ForgedOrderStatus : OrderStatus
                {
                    public ForgedOrderStatus(OrderStatus original) : base(original) { }
                }
                """);
            var subclassBuild = DotnetCli.Run("build -c Release", apiDir);
            Assert.True(subclassBuild.ExitCode != 0, "Expected CS9382 on external subclass of closed union:\n" + subclassBuild.Output);
            Assert.Contains("CS9382", subclassBuild.Output, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(apiDir, "Program.cs"), apiProgramBefore);

            // 6. Add, rename, and delete a .trulic rule -> rebuild both hosts and assert no stale types survive.
            var couponPath = Path.Combine(orderDomainDir, "domain", "Coupon.trulic");
            File.WriteAllText(couponPath, """
                module Orders.Coupons
                type CouponCode: String
                    check value.Length > 0 rejects EmptyCoupon
                """);
            Assert.True(DotnetCli.Run("build -c Release", apiDir).ExitCode == 0);
            Assert.True(DotnetCli.Run("build -c Release", workerDir).ExitCode == 0);
            Assert.Contains("Orders.Coupons.CouponCode", ReadExportedTypeNames(domainDllPath));

            // Rename Coupon.trulic -> Discount.trulic (different module & type)
            File.Delete(couponPath);
            var discountPath = Path.Combine(orderDomainDir, "domain", "Discount.trulic");
            File.WriteAllText(discountPath, """
                module Orders.Discounts
                type DiscountCode: String
                    check value.Length > 0 rejects EmptyDiscount
                """);
            Assert.True(DotnetCli.Run("build -c Release", apiDir).ExitCode == 0);
            Assert.True(DotnetCli.Run("build -c Release", workerDir).ExitCode == 0);
            var afterRenameTypes = ReadExportedTypeNames(domainDllPath);
            Assert.Contains("Orders.Discounts.DiscountCode", afterRenameTypes);
            Assert.DoesNotContain("Orders.Coupons.CouponCode", afterRenameTypes);

            // Delete Discount.trulic
            File.Delete(discountPath);
            Assert.True(DotnetCli.Run("build -c Release", apiDir).ExitCode == 0);
            Assert.True(DotnetCli.Run("build -c Release", workerDir).ExitCode == 0);
            var afterDeleteTypes = ReadExportedTypeNames(domainDllPath);
            Assert.DoesNotContain("Orders.Discounts.DiscountCode", afterDeleteTypes);

            // 7. Refuse undeclared C# inputs in BOTH Debug and Release (host analyzers OFF, NoWarn ignored) AND CLI.
            var sneakyPath = Path.Combine(orderDomainDir, "SneakyHelper.cs");
            File.WriteAllText(sneakyPath, """
                namespace Orders.Core;
                public sealed record SneakyStatus : OrderStatus
                {
                    public SneakyStatus(OrderStatus original) : base(original) { }
                }
                """);
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var badBuild = DotnetCli.Run($"build -c {cfg} --no-incremental -p:NoWarn=TRULIC4024%3BTRULIC4025", orderDomainDir);
                Assert.True(badBuild.ExitCode != 0, $"Expected TRULIC4024 in {cfg}:\n" + badBuild.Output);
                Assert.Contains("TRULIC4024", badBuild.Output, StringComparison.Ordinal);
                Assert.Contains("SneakyHelper.cs", badBuild.Output, StringComparison.Ordinal);
            }
            var badCli = DotnetCli.Run($"\"{cliAssembly}\" compile", orderDomainDir);
            Assert.True(badCli.ExitCode != 0, "Expected TRULIC4024 in trulic compile:\n" + badCli.Output);
            Assert.Contains("TRULIC4024", badCli.Output, StringComparison.Ordinal);
            Assert.Contains("SneakyHelper.cs", badCli.Output, StringComparison.Ordinal);
            File.Delete(sneakyPath);

            // 7b. Linked and explicitly included <Compile> files (with EnableDefaultCompileItems=false) are also refused.
            var linkedSrc = Path.Combine(externalSharedDir, "LinkedHelper.cs");
            File.WriteAllText(linkedSrc, "public static class LinkedHelper { }\n");
            var originalOrdersCsproj = File.ReadAllText(ordersCsprojPath);
            File.WriteAllText(ordersCsprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="..\ExternalHostCode\LinkedHelper.cs" Link="LinkedHelper.cs" />
                    <Compile Include="domain\Checksums.impl.cs" />
                    <ProjectReference Include="..\Shared.Domain\Shared.Domain.csproj" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                </Project>
                """);
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var linkedBuild = DotnetCli.Run($"build -c {cfg} --no-incremental \"-p:NoWarn=TRULIC4024\"", orderDomainDir);
                Assert.True(linkedBuild.ExitCode != 0, $"Expected TRULIC4024 on linked file in {cfg}:\n" + linkedBuild.Output);
                Assert.Contains("TRULIC4024", linkedBuild.Output, StringComparison.Ordinal);
                Assert.Contains("LinkedHelper.cs", linkedBuild.Output, StringComparison.Ordinal);
            }

            // 7c. Handwritten .cs file placed inside obj/ and explicitly compiled is also refused.
            var objSneaky = Path.Combine(orderDomainDir, "obj", "Release", "net11.0", "ObjSneaky.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(objSneaky)!);
            File.WriteAllText(objSneaky, "public static class ObjSneaky { }\n");
            File.WriteAllText(ordersCsprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="obj\Release\net11.0\ObjSneaky.cs" />
                    <ProjectReference Include="..\Shared.Domain\Shared.Domain.csproj" />
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                </Project>
                """);
            var objBuild = DotnetCli.Run("build -c Release --no-incremental \"-p:NoWarn=TRULIC4024\"", orderDomainDir);
            Assert.True(objBuild.ExitCode != 0, "Expected TRULIC4024 on handwritten file in obj/:\n" + objBuild.Output);
            Assert.Contains("TRULIC4024", objBuild.Output, StringComparison.Ordinal);
            Assert.Contains("ObjSneaky.cs", objBuild.Output, StringComparison.Ordinal);
            File.Delete(objSneaky);
            File.WriteAllText(ordersCsprojPath, originalOrdersCsproj);

            // 8. Refuse extra subclass AND extra public helper inside the declared extern impl file
            //    in Debug, Release (host analyzers off, NoWarn ignored), and trulic compile.
            var implWithSubclass = validImpl + """

                public sealed record ForgedFromImpl : Orders.Core.OrderStatus
                {
                    public ForgedFromImpl(Orders.Core.OrderStatus original) : base(original) { }
                }
                """;
            File.WriteAllText(implPath, implWithSubclass);
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var subBuild = DotnetCli.Run($"build -c {cfg} --no-incremental \"-p:NoWarn=TRULIC4025\"", orderDomainDir);
                Assert.True(subBuild.ExitCode != 0, $"Expected TRULIC4025 on subclass in impl ({cfg}):\n" + subBuild.Output);
                Assert.Contains("TRULIC4025", subBuild.Output, StringComparison.Ordinal);
                Assert.Contains("Checksums.impl.cs", subBuild.Output, StringComparison.Ordinal);
            }
            var subCli = DotnetCli.Run($"\"{cliAssembly}\" compile", orderDomainDir);
            Assert.True(subCli.ExitCode != 0, "Expected TRULIC4025 in trulic compile:\n" + subCli.Output);
            Assert.Contains("TRULIC4025", subCli.Output, StringComparison.Ordinal);

            var implWithPublicHelper = validImpl.Replace(
                "private static long Fold(string id)",
                "public static long ExposedHelper(string id) => Fold(id);\n    private static long Fold(string id)",
                StringComparison.Ordinal);
            File.WriteAllText(implPath, implWithPublicHelper);
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var helperBuild = DotnetCli.Run($"build -c {cfg} --no-incremental \"-p:NoWarn=TRULIC4025\"", orderDomainDir);
                Assert.True(helperBuild.ExitCode != 0, $"Expected TRULIC4025 on public helper in impl ({cfg}):\n" + helperBuild.Output);
                Assert.Contains("TRULIC4025", helperBuild.Output, StringComparison.Ordinal);
                Assert.Contains("ExposedHelper", helperBuild.Output, StringComparison.Ordinal);
            }
            File.WriteAllText(implPath, validImpl);

            // 9. ADR-0050: dropping the <ProjectReference> while keeping "references" still triggers TRULIC4020,
            //    and importing a private declaration from Shared.Domain still triggers TRULIC2196.
            var badImportPath = Path.Combine(orderDomainDir, "domain", "BadImport.trulic");
            File.WriteAllText(badImportPath, """
                module Orders.BadImport
                import Shared.Money

                shape Leaked {
                    Note: SecretNote
                }
                """);
            var privateImportBuild = DotnetCli.Run("build -c Release --no-incremental", orderDomainDir);
            Assert.True(privateImportBuild.ExitCode != 0, privateImportBuild.Output);
            Assert.Contains("TRULIC2176", privateImportBuild.Output, StringComparison.Ordinal);
            File.Delete(badImportPath);

            File.WriteAllText(ordersCsprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RunAnalyzers>false</RunAnalyzers>
                    <TrulicDisableHostAnalyzers>true</TrulicDisableHostAnalyzers>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Trulic.SourceGenerator" Version="{version}" />
                  </ItemGroup>
                </Project>
                """);
            var missingRefBuild = DotnetCli.Run("build -c Release --no-incremental", orderDomainDir);
            Assert.True(missingRefBuild.ExitCode != 0, missingRefBuild.Output);
            Assert.Contains("TRULIC4020", missingRefBuild.Output, StringComparison.Ordinal);
            File.WriteAllText(ordersCsprojPath, originalOrdersCsproj);

            // 10. "layout": "in-host" allows handwritten host C# beside .trulic files while preserving #1759 rules.
            var inHostDir = Path.Combine(workDir, "InHost.App");
            var initInHost = DotnetCli.Run($"\"{cliAssembly}\" init \"{inHostDir}\" --name InHost.App --in-host", workDir);
            Assert.True(initInHost.ExitCode == 0, initInHost.Output);
            PinGeneratorVersion(Path.Combine(inHostDir, "InHost.App.csproj"), version);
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
                using InHostApp.Domain;
                using InHostApp.Tickets;
                public static class HostService
                {
                    public static long Run(long n) => DomainFunctions.Double((Quantity)n);
                    public static Ticket Start(string id) => Ticket.Create(id);
                }
                """);
            var inHostBuild = DotnetCli.Run("build -c Release", inHostDir);
            Assert.True(inHostBuild.ExitCode == 0, inHostBuild.Output);
            var inHostCli = DotnetCli.Run($"\"{cliAssembly}\" compile", inHostDir);
            Assert.True(inHostCli.ExitCode == 0, inHostCli.Output);

            // In-host generation still enforces #1759 public construction rules (no direct `new Ticket(...)`).
            File.WriteAllText(Path.Combine(inHostDir, "HostService.cs"), """
                using InHostApp.Tickets;
                public static class HostService
                {
                    public static Ticket Forge() => new Ticket("t-1", TicketStatus.Closed);
                }
                """);
            var inHostForge = DotnetCli.Run("build -c Release --no-incremental", inHostDir);
            Assert.True(inHostForge.ExitCode != 0, "Expected direct ctor of governed Ticket to fail in-host:\n" + inHostForge.Output);
            Assert.Contains("CS0122", inHostForge.Output, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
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

    private static void WriteIsolatedNuGetConfig(string workDir, string feedDir, string packagesDir)
    {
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
        File.WriteAllText(Path.Combine(workDir, "Directory.Build.props"), "<Project />\n");
        File.WriteAllText(Path.Combine(workDir, "Directory.Packages.props"), "<Project />\n");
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
