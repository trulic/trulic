using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// A workspace of three .csproj projects, each with its own <c>trulic.json</c> (ADR-0050): Billing references Core,
/// and Orders references Billing only. <c>dotnet build</c> builds each project with the modules of its references, emits
/// only its own modules, and gives each member the workspace's settings. <c>trulic compile</c> compiles the same
/// project clean, and a <c>references</c> entry with no matching <c>&lt;ProjectReference&gt;</c> is TRULIC4020.
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public sealed class ReferenceBuildTests
{
    private static string Fixture => Path.GetFullPath(DotnetCli.Recorded("TrulicReferencesFixtureDirectory"));

    private static ProcessRun BuildOrders(string extra = "") =>
        DotnetCli.Run(
            $"build \"{Path.Combine(Fixture, "Orders", "Orders.csproj")}\" -c {DotnetCli.Configuration} --nologo {extra}",
            Path.Combine(Fixture, "Orders"));

    private static string[] Generated(string project) =>
        [.. Directory.GetFiles(Path.Combine(
                Fixture, project, "obj", DotnetCli.Configuration, "net10.0", "generated",
                "Trulic.SourceGenerator", "Trulic.SourceGenerator.TrulicGenerator"))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

    [Fact]
    public void Each_Project_Builds_With_Its_References_And_Emits_Only_Its_Own_Modules()
    {
        var build = BuildOrders();

        Assert.True(build.ExitCode == 0, build.Output);
        Assert.Equal(["Orders.Totals.__TrulicVerificationManifest.g.cs", "TotalsFunctions.g.cs"], Generated("Orders"));
        Assert.Equal(["Billing.Prices.__TrulicVerificationManifest.g.cs", "PricesFunctions.g.cs"], Generated("Billing"));
        Assert.Equal(["Core.Money.__TrulicVerificationManifest.g.cs", "MoneyFunctions.g.cs"], Generated("Core"));
        // The workspace's namespace_prefix reaches each member, and Orders calls Billing's emitted code.
        var totals = File.ReadAllText(Path.Combine(
            Fixture, "Orders", "obj", DotnetCli.Configuration, "net10.0", "generated",
            "Trulic.SourceGenerator", "Trulic.SourceGenerator.TrulicGenerator", "TotalsFunctions.g.cs"));
        Assert.Contains("namespace Acme.Orders.Totals;", totals, StringComparison.Ordinal);
        Assert.Contains("global::Acme.Billing.Prices.PricesFunctions.Charge(total)", totals, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Reference_With_No_Project_Reference_Fails_The_Build_With_Trulic4020()
    {
        var build = BuildOrders("-p:TrulicFixtureDropReference=true");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Contains("error TRULIC4020: The reference '../Billing'", build.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Trulic_Compile_Compiles_The_Same_Project_Clean()
    {
        // A copy, so the CLI's docs and cache do not land in the checkout.
        var copy = Path.Combine(Path.GetTempPath(), "trulic-references-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var file in Directory.EnumerateFiles(Fixture, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(Fixture, file);
                if (relative.Split(Path.DirectorySeparatorChar).Any(segment => segment is "bin" or "obj"))
                    continue;
                var target = Path.Combine(copy, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            Directory.CreateDirectory(Path.Combine(copy, ".git"));

            var compile = DotnetCli.Run(
                $"\"{Path.GetFullPath(DotnetCli.Recorded("TrulicCliAssembly"))}\" compile",
                Path.Combine(copy, "Orders"));

            Assert.True(compile.ExitCode == 0, compile.Output);
            Assert.DoesNotContain("Billing.Prices", compile.Output, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(copy))
                Directory.Delete(copy, recursive: true);
        }
    }
}
