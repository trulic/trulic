using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A backticked name in a <c>///</c> comment becomes a <c>&lt;see cref&gt;</c>
/// when it names a declaration of the module or one it imports, generic
/// ones included (#922). C# binds the cref when
/// it writes the documentation file, so this compiles the emitted code and
/// reads the file back: every cref must bind, and each one must bind to the
/// member the name declares.
/// </summary>
public sealed class XmlDocCrefCompilationTests
{
    private const string Rates = """
        module Docs.Rates

        type Rate: Decimal

        shape Pair<A, B> {
          First: A
          Second: B
        }

        pure Convert(rate: Rate): Rate {
          return rate;
        }
        """;

    private const string Units = """
        module Docs.Units

        enum Unit {
          Kg
          Lb
        }
        """;

    private const string Module = """
        module Docs.Links

        import Docs.Rates { Rate, Convert, Pair }
        import Docs.Units as U

        trait Priced {
          Price: Decimal
        }

        type Amount: Decimal

        enum Channel {
          Web
          Store
        }

        error PayError {
          Declined
        }

        union Outcome {
          Paid
          Pending
        }

        shape Box<T> {
          Value: T
        }

        /// Settles one `Order`.
        entity Order {
          Id: Uuid
          Total: Amount
        }

        /// Names `Priced`, `Amount`, `Channel`, `PayError`, `Outcome`,
        /// `Order` and `Refund`, the generic `Box`, the imported `Rate`,
        /// `Convert` and `Pair`, and `U.Unit` through its alias; `Nowhere` is
        /// not declared.
        pure Settle(total: Amount): Amount {
          return total;
        }

        /// Undoes `Settle`.
        pure Refund(total: Amount): Amount {
          return total;
        }
        """;

    [Fact]
    public void EveryEmittedCref_BindsToTheDeclarationItNames()
    {
        var modules = new[] { TrulicParser.Parse(Module), TrulicParser.Parse(Rates), TrulicParser.Parse(Units) };
        var config = new Trulic.Compiler.Config.TrulicProjectConfig(
            new Dictionary<string, string>(), new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme");
        var emitted = CodeGenPipeline.EmitProject(
            modules, ["Links.trulic", "Rates.trulic", "Units.trulic"], config).ToList();
        var parseOptions = new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose);
        var compilation = CSharpCompilation.Create(
            "XmlDocCrefs_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, parseOptions, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        using var xml = new MemoryStream();
        var result = compilation.Emit(pe, xmlDocumentationStream: xml);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        // A cref C# cannot bind is a warning, not an error: none may appear.
        Assert.Empty(result.Diagnostics.Where(d => d.Id is "CS1574" or "CS1580" or "CS1581" or "CS1584" or "CS0419"));

        var members = XDocument.Parse(System.Text.Encoding.UTF8.GetString(xml.ToArray()))
            .Descendants("member")
            .ToDictionary(m => (string)m.Attribute("name")!, StringComparer.Ordinal);

        static IEnumerable<string> CrefsOf(XElement member) =>
            member.Descendants("see").Select(s => (string)s.Attribute("cref")!);

        var settle = members.Single(m => m.Key.StartsWith("M:Acme.Docs.Links.LinksFunctions.Settle(", StringComparison.Ordinal)).Value;
        Assert.Equal(
            [
                "T:Acme.Docs.Links.IPriced",
                "T:Acme.Docs.Links.Amount",
                "T:Acme.Docs.Links.Channel",
                "T:Acme.Docs.Links.PayError",
                "T:Acme.Docs.Links.Outcome",
                "T:Acme.Docs.Links.Order",
                "M:Acme.Docs.Links.LinksFunctions.Refund(Acme.Docs.Links.Amount)",
                "T:Acme.Docs.Links.Box`1",
                "T:Acme.Docs.Rates.Rate",
                "M:Acme.Docs.Rates.RatesFunctions.Convert(Acme.Docs.Rates.Rate)",
                "T:Acme.Docs.Rates.Pair`2",
                "T:Acme.Docs.Units.Unit",
            ],
            CrefsOf(settle));
        Assert.Equal(
            ["Nowhere"],
            settle.Descendants("c").Select(c => c.Value));

        var refund = members.Single(m => m.Key.StartsWith("M:Acme.Docs.Links.LinksFunctions.Refund(", StringComparison.Ordinal)).Value;
        Assert.Equal(["M:Acme.Docs.Links.LinksFunctions.Settle(Acme.Docs.Links.Amount)"], CrefsOf(refund));

        Assert.Equal(["T:Acme.Docs.Links.Order"], CrefsOf(members["T:Acme.Docs.Links.Order"]));

        // Every cref in the file bound: C# writes an unbound one as `!:`.
        Assert.All(
            members.Values.SelectMany(CrefsOf),
            cref => Assert.Matches("^[TM]:Acme\\.Docs\\.", cref));
    }

    private const string ShadowingModule = """
        module Docs.Shadows

        type Sku: String

        type Amount: Integer

        /// A line holds one `Sku`.
        shape LineItem {
          Sku: Sku
          Quantity: Integer
        }

        /// Carries an `Amount`.
        trait Priced {
          Amount: Amount
        }

        /// Either a `Sku` code or `Amount` cash.
        union Payment {
          Sku(Code: String)
          Amount(Value: Integer)
        }

        /// Sorts by `Sku`.
        enum Order {
          Sku
          Price
        }
        """;

    [Fact]
    public void A_Cref_On_A_Type_Binds_To_The_Declaration_Not_To_A_Member_Of_The_Same_Name()
    {
        // The documented type's own members are in cref scope, so a bare
        // `Sku` on `LineItem` would bind to its field `Sku`.
        var members = DocumentationOf(ShadowingModule, "Shadows.trulic");

        static IEnumerable<string> CrefsOf(XElement member) =>
            member.Descendants("see").Select(s => (string)s.Attribute("cref")!);

        Assert.Equal(["T:Docs.Shadows.Sku"], CrefsOf(members["T:Docs.Shadows.LineItem"]));
        Assert.Equal(["T:Docs.Shadows.Amount"], CrefsOf(members["T:Docs.Shadows.IPriced"]));
        Assert.Equal(["T:Docs.Shadows.Sku", "T:Docs.Shadows.Amount"], CrefsOf(members["T:Docs.Shadows.Payment"]));
        Assert.Equal(["T:Docs.Shadows.Sku"], CrefsOf(members["T:Docs.Shadows.Order"]));
    }

    private static Dictionary<string, XElement> DocumentationOf(string source, string path)
    {
        var module = TrulicParser.Parse(source);
        var emitted = CodeGenPipeline.EmitProject([module], [path], config: null).ToList();
        var parseOptions = new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose);
        var compilation = CSharpCompilation.Create(
            "XmlDocCrefs_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, parseOptions, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        using var xml = new MemoryStream();
        var result = compilation.Emit(pe, xmlDocumentationStream: xml);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        return XDocument.Parse(System.Text.Encoding.UTF8.GetString(xml.ToArray()))
            .Descendants("member")
            .ToDictionary(m => (string)m.Attribute("name")!, StringComparer.Ordinal);
    }
}
