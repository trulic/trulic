using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Testing.Tests;

public sealed partial class StandaloneDomainLibraryTests
{
    /// <summary>A test project starts from an example of the release build of the library. An application that uses the same
    /// library cannot name the example (#1769, ADR-0113).</summary>
    [Fact]
    public void TestProject_StartsFromAnExample_ThatNoApplicationCanUse()
    {
        var workDir = _feed.CreateWorkDir("examples");
        try
        {
            var shared = Scaffold(workDir, "Shared.Domain");
            File.WriteAllText(Path.Combine(shared, "domain", "Money.trulic"), """
                module Shared.Money

                type PositiveAmount: Integer
                    check value > 0 rejects InvalidAmount
                    verify "amounts" {
                        (10) == 10
                        (0) rejects InvalidAmount
                    }
                """);
            var orders = Scaffold(workDir, "Orders.Domain");
            WriteOrderAndChecksums(orders);
            File.WriteAllText(Path.Combine(orders, "trulic.json"), """{ "references": ["../Shared.Domain"] }""");
            var project = Path.Combine(orders, "Orders.Domain.csproj");
            File.WriteAllText(project, File.ReadAllText(project).Replace("</Project>",
                "<ItemGroup><ProjectReference Include=\"..\\Shared.Domain\\Shared.Domain.csproj\" /></ItemGroup></Project>", StringComparison.Ordinal));

            const string Ship = """
                using System;
                using Orders.Core;

                var order = OrderExamples.PaidOrder;
                Console.WriteLine($"{order.Id} {order.Amount.Value} {order.Status.Name} {OrderTransitions.Ship(order).Value.Status.Name}");
                """;
            var tests = Path.Combine(workDir, "Orders.Tests");
            Directory.CreateDirectory(tests);
            WriteHostProject(tests, "Orders.Tests", Ship);
            var testProject = Path.Combine(tests, "Orders.Tests.csproj");
            var generator = $"""<PackageReference Include="Trulic.SourceGenerator" Version="{_feed.PackageVersion}" PrivateAssets="all" />""";
            var asked = File.ReadAllText(testProject)
                .Replace("Orders.Domain.csproj\" />", "Orders.Domain.csproj\" TrulicExamples=\"true\" />", StringComparison.Ordinal)
                .Replace("</Project>", $"<ItemGroup>{generator}</ItemGroup></Project>", StringComparison.Ordinal);
            File.WriteAllText(testProject, asked.Replace("<PropertyGroup>", "<PropertyGroup><IsTestProject>true</IsTestProject>", StringComparison.Ordinal));

            foreach (var configuration in new[] { "Debug", "Release" })
                Runs(tests, configuration, "ord-1 100 Paid Shipped");

            // The build of the test project reads a changed example.
            var order = Path.Combine(orders, "domain", "Order.trulic");
            var written = File.ReadAllText(order);
            var paid = written.IndexOf("example PaidOrder", StringComparison.Ordinal);
            File.WriteAllText(order, written[..paid] + written[paid..].Replace("Amount: 100", "Amount: 250", StringComparison.Ordinal));
            Runs(tests, "Release", "ord-1 250 Paid Shipped");
            File.WriteAllText(order, written);

            // An application has the types and the transitions, and no example in either configuration.
            var api = Path.Combine(workDir, "Orders.Api");
            Directory.CreateDirectory(api);
            WriteHostProject(api, "Orders.Api", Ship);
            foreach (var configuration in new[] { "Debug", "Release" })
                Refuses(api, configuration, "error CS0103: The name 'OrderExamples' does not exist in the current context");
            Assert.DoesNotContain(
                new[] { "Debug", "Release" }.SelectMany(configuration => ReadExportedTypeNames(Path.Combine(orders, "bin", configuration, "net11.0", "Orders.Domain.dll"))),
                name => name.EndsWith("Examples", StringComparison.Ordinal));

            File.WriteAllText(Path.Combine(api, "Orders.Api.csproj"), asked);
            Refuses(api, "Release", "TrulicExamples=\"true\" is for a test project.");

            var plain = Path.Combine(workDir, "Plain");
            Directory.CreateDirectory(plain);
            File.WriteAllText(Path.Combine(plain, "Plain.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
            File.WriteAllText(testProject, File.ReadAllText(testProject).Replace(@"..\Orders.Domain\Orders.Domain.csproj", @"..\Plain\Plain.csproj", StringComparison.Ordinal));
            Refuses(tests, "Release", "Plain.csproj' has no trulic.json.");
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    private static void Runs(string projectDir, string configuration, string expected)
    {
        var run = DotnetCli.Run($"run -c {configuration}", projectDir);
        Assert.True(run.ExitCode == 0 && run.Output.Contains(expected, StringComparison.Ordinal), run.Output);
        Assert.DoesNotContain("warning", run.Output, StringComparison.Ordinal);
    }

    private static void Refuses(string projectDir, string configuration, string expected)
    {
        var build = DotnetCli.Run($"build -c {configuration}", projectDir);
        Assert.True(build.ExitCode != 0 && build.Output.Contains(expected, StringComparison.Ordinal), build.Output);
    }
}
