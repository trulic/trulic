using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// A workspace of four .csproj projects, each with its own <c>trulic.json</c> (ADR-0050): Billing references Core, and
/// Orders references Billing and Tax, so it reaches Core only through Billing. <c>dotnet build</c> builds each project
/// with the modules of its references, emits only its own modules, and gives each member the workspace's settings.
/// <c>trulic compile</c> compiles the same project clean, and a <c>references</c> entry with no matching
/// <c>&lt;ProjectReference&gt;</c> is TRULIC4020.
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
                Fixture, project, "obj", DotnetCli.Configuration, "net11.0", "generated",
                "Trulic.SourceGenerator", "Trulic.SourceGenerator.TrulicGenerator"))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

    [Fact]
    public void Each_Project_Builds_With_Its_References_And_Emits_Only_Its_Own_Modules()
    {
        var build = BuildOrders();

        Assert.True(build.ExitCode == 0, build.Output);
        // The generated folder keeps files an earlier build wrote, so each project is checked for its own module
        // and for the absence of the others.
        string[] modules = ["TotalsFunctions.g.cs", "PricesFunctions.g.cs", "MoneyFunctions.g.cs", "RatesFunctions.g.cs"];
        foreach (var (project, own) in new[] { ("Orders", 0), ("Billing", 1), ("Core", 2), ("Tax", 3) })
        {
            var generated = Generated(project);
            Assert.Contains(modules[own], generated);
            Assert.Empty(generated.Intersect(modules.Where((_, i) => i != own)));
        }
        // The workspace's namespace_prefix reaches each member, and Orders calls Billing's emitted code.
        var totals = File.ReadAllText(Path.Combine(
            Fixture, "Orders", "obj", DotnetCli.Configuration, "net11.0", "generated",
            "Trulic.SourceGenerator", "Trulic.SourceGenerator.TrulicGenerator", "TotalsFunctions.g.cs"));
        Assert.Contains("namespace Acme.Orders.Totals;", totals, StringComparison.Ordinal);
        Assert.Contains("global::Acme.Billing.Prices.PricesFunctions.Charge(total)", totals, StringComparison.Ordinal);
        Assert.Contains("global::Acme.Tax.Rates.RatesFunctions.Levy(total)", totals, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_The_Sdks_Transitive_References_Orders_Still_Reads_Core()
    {
        var build = BuildOrders("-p:DisableTransitiveProjectReferences=true");

        Assert.True(build.ExitCode == 0, build.Output);
    }

    [Fact]
    public void Deleting_A_Module_Of_A_Reference_Fails_The_Next_Build_Of_Its_Importer()
    {
        var sentinel = Path.Combine(Fixture, "Billing", "Sentinel.trulic");
        var importer = Path.Combine(Fixture, "Orders", "UsesSentinel.trulic");
        try
        {
            File.WriteAllText(sentinel, "module Billing.Sentinel\n\npure Seven(): Integer\n{\n  return 7\n\n  verify \"seven\" {\n    () == 7\n  }\n}\n");
            File.WriteAllText(importer, "module Orders.UsesSentinel\n\nimport Billing.Sentinel\n\npure AlsoSeven(): Integer\n{\n  return Seven()\n\n  verify \"seven\" {\n    () == 7\n  }\n}\n");
            var first = BuildOrders();
            Assert.True(first.ExitCode == 0, first.Output);

            File.Delete(sentinel);
            var second = BuildOrders();

            Assert.NotEqual(0, second.ExitCode);
            Assert.Contains("UsesSentinel.trulic", second.Output, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(sentinel);
            File.Delete(importer);
        }
    }

    [Fact]
    public void A_Reference_With_No_Project_Reference_Fails_The_Build_With_Trulic4020()
    {
        var build = BuildOrders("-p:TrulicFixtureDropReference=true");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Contains("error TRULIC4020: The reference '../Billing'", build.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void NoWarn_Does_Not_Lower_Trulic4020()
    {
        var build = BuildOrders("-p:TrulicFixtureDropReference=true \"-p:NoWarn=TRULIC4020\"");

        Assert.NotEqual(0, build.ExitCode);
        Assert.Contains("error TRULIC4020", build.Output, StringComparison.Ordinal);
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
