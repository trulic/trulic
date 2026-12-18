using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocumentationJsonEmitterTests
{
    private static DocSystem CallerCollisionModel(bool reverse)
    {
        var imports = reverse ? "import Retry\nimport Timing as T" : "import Timing as T\nimport Retry";
        var modules = new[] {
            "module Timing\npure Decide(n: Integer): Boolean {\n  return n > 0\n\n  verify \"positive\" { (1) == true }\n}",
            "module Retry\npure Decide(n: Integer): Boolean {\n  return n < 0\n\n  verify \"retry\" { (1) == false }\n}",
            $"module Publication\n{imports}\npure Plan(n: Integer): Boolean {{\n  return T.Decide(n)\n\n  verify \"publish\" {{ (1) == true }}\n}}"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(["TRULIC2082"], SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        return DocSystemBuilder.Build(modules).System;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AliasedCall_WithCollidingShortNames_HasExactBacklinks(bool reverse)
    {
        var model = CallerCollisionModel(reverse);
        var links = model.Modules.SelectMany(m => m.DeclarationLinks).ToArray();
        var timing = new DocDeclarationTarget("Timing", "function", "Decide", "/declarations/function/446563696465");
        var plan = new DocDeclarationTarget("Publication", "function", "Plan", "/declarations/function/506c616e");
        Assert.Equal([timing], links.Single(d => d.Target == plan).Calls);
        Assert.Equal([plan], links.Single(d => d.Target == timing).CalledBy);
        Assert.Empty(links.Single(d => d.Target.Module == "Retry").CalledBy);
        Assert.Equal(["Publication"], links.Single(d => d.Target == timing).UsedBy);
        Assert.Empty(links.Single(d => d.Target.Module == "Retry").UsedBy);
        Assert.Equal(["Timing.Decide:Publication"], model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
        Assert.Equal(["Publication.Plan->Timing.Decide"], links.SelectMany(d => d.Calls.Select(t => d.Target.Module + "." + d.Target.Name + "->" + t.Module + "." + t.Name)));
        Assert.Equal(["Timing.Decide<-Publication.Plan"], links.SelectMany(d => d.CalledBy.Select(t => d.Target.Module + "." + d.Target.Name + "<-" + t.Module + "." + t.Name)));
    }

    public static IEnumerable<object[]> CallerPages()
    {
        foreach (var reverse in new[] { false, true })
        foreach (var html in new[] { false, true })
        foreach (var misplaced in new[] { false, true })
            yield return [reverse, html, misplaced];
    }

    [Theory]
    [MemberData(nameof(CallerPages))]
    public void AliasedCall_PagesNameTheTrulicCallerScope(bool reverse, bool html, bool misplaced)
    {
        var model = CallerCollisionModel(reverse);
        var pages = model.Modules.Select(m => new HtmlDocPage("m-" + m.Name, m.Name,
            DocumentationMarkdownEmitter.Emit(model, m), m.Name)).ToList();
        var output = DocumentationHtmlEmitter.Emit(model, pages, "");
        var sections = pages.Select(p => html
            ? output.Substring(output.IndexOf($"<section id=\"{p.Id}\"", StringComparison.Ordinal))
                .Split("</section>", StringSplitOptions.None)[0]
            : p.Markdown).ToArray();
        var backlink = CallerRelationRows(sections[0], html).Single();
        if (misplaced)
        {
            sections[0] = sections[0].Replace(backlink + "\n", "", StringComparison.Ordinal);
            sections[1] += "\n" + backlink + "\n";
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertCallerPages(sections, html));
        }
        else AssertCallerPages(sections, html);
    }

    private static IEnumerable<string> CallerRelationRows(string section, bool html) =>
        section.Split('\n').Where(line => line.StartsWith(html ? "<p><strong>Calls:" : "**Calls:", StringComparison.Ordinal)
            || line.StartsWith(html ? "<p><strong>Called by" : "**Called by", StringComparison.Ordinal));

    private static void AssertCallerPages(string[] sections, bool html)
    {
        var backlink = html
            ? "<p><strong>Called by Trulic functions:</strong> <a href=\"#m-Publication/declarations/function/506c616e\">Publication.Plan</a></p>"
            : "**Called by Trulic functions:** [Publication.Plan](Publication.md#/declarations/function/506c616e)";
        var call = html
            ? "<p><strong>Calls:</strong> <a href=\"#m-Timing/declarations/function/446563696465\">Timing.Decide</a></p>"
            : "**Calls:** [Timing.Decide](Timing.md#/declarations/function/446563696465)";
        var modules = new[] { "Timing", "Retry", "Publication" };
        var anchors = new[] { "446563696465", "446563696465", "506c616e" };
        for (var i = 0; i < sections.Length; i++)
        {
            var expected = i == 0 ? new[] { backlink } : i == 2 ? new[] { call } : [];
            var anchor = $"<a id=\"{(html ? "m-" + modules[i] : "")}/declarations/function/{anchors[i]}\"></a>";
            Assert.Contains(anchor, sections[i], StringComparison.Ordinal);
            var declaration = sections[i].Substring(sections[i].IndexOf(anchor, StringComparison.Ordinal));
            declaration = declaration.Split(html ? "</div>" : "\n## ", StringSplitOptions.None)[0];
            Assert.Equal(expected, CallerRelationRows(declaration, html));
            Assert.Equal(expected, CallerRelationRows(sections[i], html));
        }
    }

    [Theory]
    [MemberData(nameof(Trulic.Compiler.Tests.Analysis.AliasFieldScopeCases.Rows), MemberType = typeof(Trulic.Compiler.Tests.Analysis.AliasFieldScopeCases))]
    public void AliasFieldScopes_RefuseOnlyTheContributingDisagreement(string route, bool ownerReverse, bool callerReverse, string rightBase, string api)
    {
        var modules = Trulic.Compiler.Tests.Analysis.AliasFieldScopeCases.Sources(route, ownerReverse, callerReverse, rightBase)
            .Select(TrulicParser.Parse).ToList();
        var clean = route is "private-callers" or "sole-public";
        Assert.Equal(clean ? [] : new[] { "TRULIC2082" }, SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var owner = ModuleAnalysis.Build(modules[^1], modules);
        var refuses = route is "owner" or "owner-private" or "local" || (!clean && rightBase == "String");
        Assert.Equal(refuses ? null : api == "base" ? "Integer" : "Item", api == "base"
            ? owner.MemberBaseTypeName("Added", "Value") : owner.MemberDeclaredTypeRef("Added", "Value")?.Head);
        var field = modules.SelectMany(m => m.Declarations.OfType<UnionDeclarationSyntax>()).Single().Variants.Single().Fields.Single().Type!;
        var identity = route switch {
            "owner" or "owner-private" => ownerReverse ? "Audit.Text" : "Audit.Number",
            "private-callers" => "Audit.Number",
            "local" => callerReverse ? "Audit.Text" : "Audit.Number",
            _ => "Audit.Owner",
        };
        Assert.Equal(new BoundTypeIdentity.Declared(identity, "Item"), owner.BindType(field)?.Identity);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ContestedDeclaringAlias_ExposesNoMemberChecks(bool ownerReverse, bool privateCaller)
    {
        var modules = Trulic.Compiler.Tests.Analysis.AliasFieldScopeCases.ContradictorySources(ownerReverse, privateCaller)
            .Select(TrulicParser.Parse).ToList();
        Assert.Equal(["TRULIC2082"], SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var owner = ModuleAnalysis.Build(modules[^1], modules);
        var checks = owner.MemberAliasChecks("Added", "Value");
        Assert.Equal(((string?)null, (string?)null, "0:"),
            (owner.MemberBaseTypeName("Added", "Value"), owner.MemberDeclaredTypeRef("Added", "Value")?.Head,
                checks.Count + ":" + string.Join(",", checks.Select(c => Assert.IsType<BinaryExpressionSyntax>(c.Condition).Operator))));
    }

    public static IEnumerable<object[]> ImportedAliasFields()
    {
        foreach (var reverse in new[] { false, true })
        foreach (var rightBase in new[] { "Integer", "String" })
        foreach (var hidden in new[] { false, true })
            yield return [reverse, rightBase, hidden];
    }

    [Theory]
    [MemberData(nameof(ImportedAliasFields))]
    public void ImportedVariantAliasField_UsesTheCallersPublicCandidates(bool reverse, string rightBase, bool hidden)
    {
        var imports = reverse ? "import Links.Right\nimport Links.Left" : "import Links.Left\nimport Links.Right";
        var modules = new[] {
            "module Links.Left\ntype Item: Integer\nunion Envelope { Added(Value: Item) }",
            $"module Links.Right\n{(hidden ? "private " : "")}type Item: {rightBase}",
            $"module Links.Use\n{imports}"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(hidden ? [] : new[] { "TRULIC2082" }, SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var owner = ModuleAnalysis.Build(modules[2], modules);
        var agrees = hidden || rightBase == "Integer";
        Assert.Equal(agrees ? "Integer" : null, owner.MemberBaseTypeName("Added", "Value"));
        Assert.Equal(agrees ? "Item" : null, owner.MemberDeclaredTypeRef("Added", "Value")?.Head);
        var field = modules[0].Declarations.OfType<UnionDeclarationSyntax>().Single().Variants.Single().Fields.Single().Type!;
        Assert.Equal(new BoundTypeIdentity.Declared("Links.Left", "Item"), owner.BindType(field)?.Identity);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ContestedAliasHop_KeepsTheAliasOnlyRecovery(bool mixed, bool reverse)
    {
        var imports = reverse ? "import Links.Right\nimport Links.Left" : "import Links.Left\nimport Links.Right";
        var modules = new[] {
            "module Links.Root\nunion State { Ready }",
            "module Links.Left\nimport Links.Root\n" + (mixed ? "shape Hop { V: Integer }" : "type Hop: State"),
            "module Links.Right\nimport Links.Root\ntype Hop: State\ntype Top: Hop",
            $"module Links.Use\n{imports}\nimport Links.Root"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(["TRULIC2082"], SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        Assert.Equal(mixed || reverse, ModuleAnalysis.Build(modules[3], modules).AliasChainReadsAsDeclared("Top"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BindingOrigin_CleanGenericHeadSurvivesAnUnresolvedArgument(bool supplied)
    {
        var modules = new[] {
            "module Links.Library\nshape Box<T> { Value: T }",
            "module Links.Use\nimport Links.Library\nshape Holder { Value: Box<Missing> }"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(["TRULIC2001"], analysis.Diagnostics.Select(d => d.Code));
        var model = DocSystemBuilder.Build(modules, supplied ? analysis : null).System;
        Assert.Equal(["Links.Library.Box:Links.Use"], model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
        var parts = model.Modules[1].DeclarationLinks.Single().Types.Single().Parts;
        Assert.Equal(new DocTypePart[] {
            new("Box", new("Links.Library", "shape", "Box", "/declarations/shape/426f78")),
            new("<", null), new("Missing", null), new(">", null)
        }, parts);
        var page = DocumentationMarkdownEmitter.Emit(model, model.Modules[1]);
        Assert.Equal("| `Value` | [Box](Links.Library.md#/declarations/shape/426f78)\\<Missing\\> |",
            page.Split('\n').Single(line => line.StartsWith("| `Value` |", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BindingOrigin_CleanTransitionHeadSurvivesAnUnresolvedArgument(bool supplied)
    {
        var modules = new[] {
            "module Links.Types\nshape Ready { V: Integer }",
            "module Links.Library\nimport Links.Types\nunion Status<T>(Ready) { Closed }",
            "module Links.Use\nimport Links.Library\nshape Host { State: Status<Missing>\ntransitions on State { Make: init => Closed\nFinish: Ready => Closed } }"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(["TRULIC2001", "TRULIC2163", "TRULIC2021", "TRULIC2157", "TRULIC2157"], analysis.Diagnostics.Select(d => d.Code));
        var model = DocSystemBuilder.Build(modules, supplied ? analysis : null).System;
        Assert.Equal(["Links.Library.Status:Links.Use", "Links.Types.Ready:Links.Library,Links.Use"],
            model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
        Assert.Equal(["Links.Library", "Links.Use"], model.Modules[0].DeclarationLinks.Single().UsedBy);
    }

    public static IEnumerable<object[]> OriginReferenceRoutes()
    {
        foreach (var route in new[] { "qualified", "field", "return" })
        foreach (var reverse in new[] { false, true })
        foreach (var supplied in new[] { false, true })
            yield return [route, reverse, supplied];
    }

    [Theory]
    [MemberData(nameof(OriginReferenceRoutes))]
    public void BindingOrigin_ContestedUsesDoNotLeakAcrossModules(string route, bool reverse, bool supplied)
    {
        var imports = reverse ? "import Links.Right\nimport Links.Left as L" : "import Links.Left as L\nimport Links.Right";
        var body = route switch
        {
            "qualified" => "pure Read(): Integer { return L.Item { V: 1 }.V }",
            "field" => "shape Holder { Value: Item }",
            _ => "pure Make(): Item { return L.Item { V: 1 } }",
        };
        var sources = new List<string> {
            "module Links.Left\nshape Item { V: Integer }",
            "module Links.Right\nshape Item { V: String }",
            $"module Links.Conflict\n{imports}\n{body}"
        };
        if (route != "qualified") sources.Add("module Links.Use\nimport Links.Conflict\n" + (route == "field"
            ? "pure Read(h: Holder): Integer { return h.Value.V }"
            : "pure Read(): Integer { return Make().V }"));
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        var expectedDiagnostics = new List<string> { "TRULIC2082", "TRULIC3001" };
        if (route == "return") expectedDiagnostics.Add("TRULIC3001");
        if (reverse && route != "qualified") expectedDiagnostics.Add("TRULIC2115");
        if (reverse && route == "return") expectedDiagnostics.Add("TRULIC2147");
        Assert.Equal(expectedDiagnostics, analysis.Diagnostics.Select(d => d.Code));
        var model = DocSystemBuilder.Build(modules, supplied ? analysis : null).System;
        var expected = route switch
        {
            "qualified" => new[] { "Links.Left.Item:Links.Conflict" },
            "field" => ["Links.Conflict.Holder:Links.Use"],
            _ => ["Links.Conflict.Make:Links.Use", "Links.Left.Item:Links.Conflict"],
        };
        Assert.Equal(expected, model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
        Assert.Equal(expected, model.Modules.SelectMany(m => m.DeclarationLinks.Where(d => d.UsedBy.Count > 0)
            .Select(d => m.Name + "." + d.Target.Name + ":" + string.Join(',', d.UsedBy))).Order(StringComparer.Ordinal));
        if (route != "qualified")
        {
            var link = model.Modules[2].DeclarationLinks.Single();
            Assert.Equal([new DocTypePart("Item", null)], link.Types.Single(t => t.Text == "Item").Parts);
            var page = DocumentationMarkdownEmitter.Emit(model, model.Modules[2]);
            Assert.DoesNotContain("[Item]", page, StringComparison.Ordinal);
        }
        Assert.Equal(route == "return" ? new[] { "Read->Make" } : [], model.Modules.SelectMany(m => m.DeclarationLinks)
            .SelectMany(d => d.Calls.Select(t => d.Target.Name + "->" + t.Name)));
    }

    public static IEnumerable<object[]> TransitiveOriginRoutes()
    {
        foreach (var route in new[] { "field", "return", "generic-field", "generic-return", "variant", "type-case" })
        foreach (var reverse in new[] { false, true })
        foreach (var supplied in new[] { false, true })
            yield return [route, reverse, supplied];
    }

    [Theory]
    [MemberData(nameof(TransitiveOriginRoutes))]
    public void BindingOrigin_CleanTransitiveUsesKeepTheirEdges(string route, bool reverse, bool supplied)
    {
        var generic = route.StartsWith("generic", StringComparison.Ordinal);
        var returning = route.EndsWith("return", StringComparison.Ordinal);
        var valueType = generic ? "Box<Box<Item>>" : route == "variant" ? "Packet<Item>" : route == "type-case" ? "Choice" : "Item";
        var value = generic ? "Box<Box<Item>> { Value: Box<Item> { Value: Item { V: 1 } } }" : "Item { V: 1 }";
        var facade = returning
            ? $"pure Make(): {valueType} {{\n  return {value}\n\n  verify \"one\" {{ () == {value} }}\n}}"
            : $"shape Holder {{ Value: {valueType} }}";
        var expression = route switch
        {
            "variant" => "match h.Value { Added(item) => item.V }",
            "type-case" => "match h.Value { Item item => item.V\n_ => 0 }",
            _ => (returning ? "Make()" : "h.Value") + (generic ? ".Value.Value.V" : ".V"),
        };
        var imports = reverse ? "import Links.Noise\nimport Links.Facade" : "import Links.Facade\nimport Links.Noise";
        var modules = new[] {
            "module Links.Types\nshape Item { V: Integer }\nshape Box<T> { Value: T }\nunion Packet<T> { Added(Value: T) }\nunion Choice(Item) { Empty }",
            $"module Links.Facade\nimport Links.Types\n{facade}",
            "module Links.Noise\nshape Other { V: String }",
            $"module Links.Use\n{imports}\nprivate pure Read({(returning ? "" : "h: Holder")}): Integer {{ return {expression} }}"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var model = DocSystemBuilder.Build(modules, supplied ? analysis : null).System;
        var expected = new List<string> { "Links.Facade." + (returning ? "Make" : "Holder") + ":Links.Use" };
        if (generic) expected.Add("Links.Types.Box:Links.Facade,Links.Use");
        if (route == "type-case") expected.Add("Links.Types.Choice:Links.Facade,Links.Use");
        expected.Add(route == "type-case" ? "Links.Types.Item:Links.Use" : "Links.Types.Item:Links.Facade,Links.Use");
        if (route == "variant") expected.Add("Links.Types.Packet:Links.Facade,Links.Use");
        Assert.Equal(expected.Order(StringComparer.Ordinal), model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)).Order(StringComparer.Ordinal));
        Assert.All(model.ReferenceIndex, edge => Assert.Equal(edge.ReferencedBy, model.Modules.Single(m => m.Name == edge.Module)
            .DeclarationLinks.Single(d => d.Target.Name == edge.Name).UsedBy));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void BindingOrigin_RecoveredGenericArgumentsStayUnlinked(bool variant, bool reverse, bool supplied)
    {
        var imports = reverse ? "import Links.Right\nimport Links.Left" : "import Links.Left\nimport Links.Right";
        var modules = new[] {
            "module Links.Containers\nshape Box<T> { Value: T }\nunion Packet<T> { Added(Value: T) }",
            "module Links.Left\nshape Item { V: Integer }",
            "module Links.Right\nshape Item { V: Integer }",
            $"module Links.Facade\nimport Links.Containers\n{imports}\nshape Holder {{ Value: {(variant ? "Packet<Item>" : "Box<Box<Item>>")} }}",
            "module Links.Use\nimport Links.Facade\nprivate pure Read(h: Holder): Integer { return "
                + (variant ? "match h.Value { Added(item) => item.V }" : "h.Value.Value.Value.V") + "; }"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(["TRULIC2082"], analysis.Diagnostics.Select(d => d.Code));
        var model = DocSystemBuilder.Build(modules, supplied ? analysis : null).System;
        Assert.Equal(new[] { "Links.Containers." + (variant ? "Packet" : "Box") + ":Links.Facade,Links.Use", "Links.Facade.Holder:Links.Use" },
            model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
        Assert.All(model.Modules.Where(m => m.Name is "Links.Left" or "Links.Right").SelectMany(m => m.DeclarationLinks), d => Assert.Empty(d.UsedBy));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void BindingOrigin_ContestedTransitionCannotSupplyCases(bool eventHead, bool reverse, bool supplied)
    {
        var imports = reverse ? "import Links.Right\nimport Links.Left" : "import Links.Left\nimport Links.Right";
        var modules = new[] {
            "module Links.Types\nshape Ready { V: Integer }",
            "module Links.Left\nimport Links.Types\nunion Status(Ready) { Closed }",
            "module Links.Right\nunion Status { Ready, Closed }",
            $"module Links.Use\n{imports}\n" + (eventHead
                ? "shape Host { Total: Integer\ntransitions { init { Total: 0 }\nStatus { Ready: _ => unchanged\nClosed: _ => unchanged } } }"
                : "shape Host { State: Status\ntransitions on State { Make: init => Closed\nFinish: Ready => Closed } }")
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(eventHead ? new[] { "TRULIC2082" } : ["TRULIC2082", "TRULIC2163", "TRULIC2021"], analysis.Diagnostics.Select(d => d.Code));
        var model = DocSystemBuilder.Build(modules, supplied ? analysis : null).System;
        Assert.Equal(["Links.Types.Ready:Links.Left"], model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
        Assert.Equal(["Links.Left"], model.Modules[0].DeclarationLinks.Single().UsedBy);
        var host = model.Modules[3].DeclarationLinks.Single();
        if (!eventHead) Assert.Equal([new DocTypePart("Status", null)], host.Types.Single(t => t.Text == "Status").Parts);
        Assert.DoesNotContain("[Status]", DocumentationMarkdownEmitter.Emit(model, model.Modules[3]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("construction", "Item", "shape", "let item = Item { V: n }; return item.V;")]
    [InlineData("constant", "Flag", "enum", "let flag = Flag.On; return flag == Flag.On ? n : 0;")]
    public void BodyOnlyTypeReferences_CountUsers_WithoutCalls(string route, string name, string kind, string body)
    {
        var modules = new[] {
            "module Links.Library\nshape Item { V: Integer\nexample One { V: 1 } }\nenum Flag { On\nOff }",
            "module Links.Unused\nshape Spare { V: Integer }",
            $"module Links.Use\nimport Links.Library\nimport Links.Unused\npure Run(n: Integer): Integer {{\n  {body}\n\n  verify \"{route}\" {{ (1) == 1 }}\n}}"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var model = DocSystemBuilder.Build(modules, analysis).System;
        Assert.Equal([$"Links.Library:{kind}:{name}:Links.Use"], model.ReferenceIndex.Select(e =>
            $"{e.Module}:{e.Kind}:{e.Name}:{string.Join(',', e.ReferencedBy)}"));
        Assert.Equal([$"{name}:Links.Use"], model.Modules[0].DeclarationLinks.Where(d => d.UsedBy.Count > 0)
            .Select(d => d.Target.Name + ":" + string.Join(',', d.UsedBy)));
        Assert.All(model.Modules.SelectMany(m => m.DeclarationLinks), d => { Assert.Empty(d.Calls); Assert.Empty(d.CalledBy); });
        var page = DocumentationMarkdownEmitter.Emit(model, model.Modules[2]);
        Assert.Equal("**Imports:** [Links.Library](Links.Library.md), [Links.Unused](Links.Unused.md)",
            page.Split('\n').Single(line => line.StartsWith("**Imports:**", StringComparison.Ordinal)));
    }

    [Fact]
    public void BodyTypePattern_CountsItsDeclaredCaseIdentity()
    {
        var modules = new[] {
            "module Links.Library\ntype Count: Integer\nunion Numeric { Value(Amount: Count) }\npure Fetch(n: Integer): Numeric {\n  return Numeric.Value(n)\n\n  verify \"one\" { (1) == Numeric.Value(1) }\n}",
            "module Links.Use\nimport Links.Library\npure Run(n: Integer): Integer {\n  return match Fetch(n) { Numeric.Value(c) => c.Value }\n\n  verify \"one\" { (1) == 1 }\n}"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var model = DocSystemBuilder.Build(modules, analysis).System;
        Assert.Equal(["alias:Count", "function:Fetch", "union:Numeric"], model.ReferenceIndex.Select(e => e.Kind + ":" + e.Name));
        Assert.All(model.ReferenceIndex, edge => Assert.Equal(["Links.Use"], edge.ReferencedBy));
        Assert.Equal(["Run->Fetch"], model.Modules.SelectMany(m => m.DeclarationLinks).SelectMany(d => d.Calls.Select(t => d.Target.Name + "->" + t.Name)));
    }

    [Fact]
    public void LinkedGenericHead_PreservesArgument_InCommonMarkAndHtml()
    {
        var modules = new[] {
            "module Links.Library\nshape Box<T> { Value: T }",
            "module Links.Use\nimport Links.Library\nshape Holder { Value: Box<Integer> }"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var model = DocSystemBuilder.Build(modules, analysis).System;
        var page = DocumentationMarkdownEmitter.Emit(model, model.Modules[1]);
        var row = page.Split('\n').Single(line => line.StartsWith("| `Value` |", StringComparison.Ordinal));
        var fragment = row[12..^2].Trim();
        Assert.Equal("<p><a href=\"Links.Library.md#/declarations/shape/426f78\">Box</a>&lt;Integer&gt;</p>\n",
            CommonMark.CommonMarkConverter.Convert(fragment).ReplaceLineEndings("\n"));
        Assert.Equal("<a href=\"#m-Links.Library/declarations/shape/426f78\">Box</a>&lt;Integer&gt;",
            MarkdownHtml.Inline(fragment, new MarkdownHtml.Options(url => "#m-Links.Library/declarations/shape/426f78")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DuplicateIdentities_PartialBuild_StayPlain(bool duplicateModule, bool supplyAnalysis)
    {
        var sources = duplicateModule ? new[] {
            "module Links.Duplicate\nshape Item { V: Integer }",
            "module Links.Duplicate\nshape Other { V: Integer }",
            "module Links.Use\nimport Links.Duplicate\nshape Holder { Value: Item }"
        } : new[] {
            "module Links.Duplicate\nshape Item { V: Integer }\nshape Item { V: Integer }",
            "module Links.Use\nimport Links.Duplicate\nshape Holder { Value: Item }"
        };
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(duplicateModule ? new[] { "TRULIC2060", "TRULIC2060", "TRULIC2001" } : ["TRULIC2003"], analysis.Diagnostics.Select(d => d.Code));
        var model = DocSystemBuilder.Build(modules, supplyAnalysis ? analysis : null).System;
        Assert.Equal(modules.Count, model.Modules.Count);
        Assert.Empty(model.ReferenceIndex);
        var use = model.Modules.Single(m => m.Name == "Links.Use");
        Assert.Equal([new DocTypePart("Item", null)], use.DeclarationLinks.Single().Types.Single().Parts);
        Assert.All(model.Modules.Where(m => m.Name == "Links.Duplicate"), m => Assert.Empty(m.DeclarationLinks));
        Assert.Equal("| `Value` | `Item` |", DocumentationMarkdownEmitter.Emit(model, use).Split('\n').Single(line => line.StartsWith("| `Value` |", StringComparison.Ordinal)));
    }

    [Fact]
    public void ExternEffectiveRejects_UsesTheSameTargetAsItsReturnArgument()
    {
        var module = TrulicParser.Parse(File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "stdlib", "Encoding.trulic")));
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics);
        var model = DocSystemBuilder.Build([module], analysis).System;
        var function = model.Modules.Single().DeclarationLinks.Single(d => d.Target.Name == "FromHex");
        var rejection = function.Types.Single(t => t.Text == "EncodingError");
        Assert.Equal(function.Types.Single(t => t.Text == "Result<Bytes, EncodingError>").Parts.Single(p => p.Text == "EncodingError").Target,
            rejection.Parts.Single().Target);
        var page = DocumentationMarkdownEmitter.Emit(model, model.Modules.Single());
        var start = page.IndexOf("### `public extern FromHex`(", StringComparison.Ordinal);
        Assert.Equal("**Rejects:** [EncodingError](Standard.Encoding.md#/declarations/error/456e636f64696e674572726f72)",
            page[start..].Split('\n').First(line => line.StartsWith("**Rejects:**", StringComparison.Ordinal)));
    }

    [Fact]
    public void EveryRenderedTypePosition_HasOneProjectionEntry()
    {
        var root = Trulic.Compiler.Config.TrulicRoot.Find(GoldenFile.RepoRoot())!;
        // The repository is a workspace (ADR-0050): every member's modules.
        var modules = root.Members.SelectMany(member => member.Sources).Select(path => TrulicParser.Parse(File.ReadAllText(path))).ToList();
        var model = DocSystemBuilder.Build(modules).System;
        var positions = new List<(string Module, string Kind, string Name, string Type)>();
        foreach (var module in model.Modules)
        {
            void Add(string kind, string name, IEnumerable<string> spellings) => positions.AddRange(spellings.Select(type => (module.Name, kind, name, type)));
            foreach (var alias in module.Types) Add("alias", alias.Name, [alias.BaseType]);
            foreach (var trait in module.Traits) Add("trait", trait.Name, trait.Fields.Select(f => f.Type));
            foreach (var union in module.Unions) Add("union", union.Name, union.Cases.Where(c => c.Type is not null).Select(c => c.Type!)
                .Concat(union.Variants.SelectMany(v => v.Fields.Select(f => f.Type))));
            foreach (var error in module.Errors) Add("error", error.Name, error.Variants.SelectMany(v => v.Fields.Select(f => f.Type)));
            foreach (var shape in module.Shapes) Add("shape", shape.Name, shape.Fields.Select(f => f.Type).Concat(shape.Traits));
            foreach (var entity in module.Entities) Add("entity", entity.Name, entity.Fields.Select(f => f.Type).Concat(entity.Traits));
            foreach (var function in module.Functions) Add("function", function.Name, function.Params.Select(p => p.Type).Concat([function.Returns]).Concat(function.RejectsChannels));
        }
        Assert.NotEmpty(positions);
        foreach (var position in positions.Distinct())
        {
            var links = model.Modules.Single(m => m.Name == position.Module).DeclarationLinks.Single(d => d.Target.Kind == position.Kind && d.Target.Name == position.Name);
            Assert.Single(links.Types, t => t.Text == position.Type);
            var module = model.Modules.Single(m => m.Name == position.Module);
            var incomplete = module with { DeclarationLinks = module.DeclarationLinks.Select(d => d == links
                ? d with { Types = d.Types.Where(t => t.Text != position.Type).ToList() } : d).ToList() };
            Assert.Throws<InvalidOperationException>(() => DocumentationMarkdownEmitter.Emit(model, incomplete));
        }
        Assert.All(model.Modules, module => DocumentationMarkdownEmitter.Emit(model, module));
    }

    public static IEnumerable<object[]> TypeOwnershipScopes()
    {
        foreach (var reverse in new[] { false, true })
        foreach (var reverseModules in new[] { false, true })
        foreach (var imports in new[] { "full", "selective", "alias" })
        foreach (var alias in new[] { false, true })
        foreach (var variant in new[] { false, true })
            yield return [reverse, reverseModules, imports, alias, variant];
    }

    [Theory]
    [MemberData(nameof(TypeOwnershipScopes))]
    public void PrivateAndPublicType_AlwaysBindsPublicDeclaration(bool reverse, bool reverseModules, string form, bool alias, bool variant)
    {
        var left = form == "selective" ? "import Links.Left { Other }" : "import Links.Left" + (form == "alias" ? " as L" : "");
        var right = "import Links.Right" + (form == "selective" ? " { Item }" : form == "alias" ? " as R" : "");
        var imports = reverse ? right + "\n" + left : left + "\n" + right;
        var modules = new[] {
            "module Links.Left\n" + (alias ? "private type Item: Integer" : "private shape Item { V: Integer }") + "\nshape Other { V: Integer }",
            "module Links.Right\n" + (alias ? "type Item: String" : "shape Item { V: String }"),
            $"module Links.Use\n{imports}\n" + (variant ? "union Envelope { Added(Value: Item) }" : "shape Box { Value: Item }")
        }.Select(TrulicParser.Parse).ToList();
        if (reverseModules) modules.Reverse();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var use = modules.Single(m => m.Name == "Links.Use");
        var type = variant ? use.Declarations.OfType<UnionDeclarationSyntax>().Single().Variants.Single().Fields.Single().Type!
            : use.Declarations.OfType<ShapeDeclarationSyntax>().Single().Fields.Single().Type!;
        var owner = ModuleAnalysis.Build(use, modules);
        Assert.Equal(new BoundTypeIdentity.Declared("Links.Right", "Item"), owner.BindType(type)?.Identity);
        Assert.Equal(alias ? "String" : "Item", owner.BaseTypeName(type));
        if (alias) Assert.Equal(["String:Links.Right"], VariantDomains.AliasBaseChain("Item", use, ModuleVisibility.BuildModuleLookup(modules))
            .Select(hop => hop.Base.Format() + ":" + hop.Scope.Name));
        if (variant)
        {
            Assert.Equal(alias ? "String" : "Item", owner.MemberBaseTypeName("Added", "Value"));
            Assert.Equal("Item", owner.MemberDeclaredTypeRef("Added", "Value")?.Format());
        }
        if (!alias)
        {
            Assert.Equal("String", owner.MemberBaseTypeName("Item", "V"));
            Assert.Equal("String", owner.MemberDeclaredTypeRef("Item", "V")?.Format());
        }
        var model = DocSystemBuilder.Build(modules, analysis).System;
        Assert.Equal(["Links.Right.Item:Links.Use"], model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
        Assert.Equal(["Links.Right"], model.Modules.Single(m => m.Name == "Links.Use").DeclarationLinks.Single().Types.Single().Parts.Select(p => p.Target?.Module));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InaccessibleType_RecoversForDiagnostics_WithoutDocumentationEdges(bool supplyAnalysis)
    {
        var modules = new[] {
            "module Links.Left\nprivate shape Item { V: Integer }",
            "module Links.Use\nimport Links.Left\nshape Box { Value: Item }"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(["TRULIC2176"], analysis.Diagnostics.Select(d => d.Code));
        var use = modules[1];
        var type = use.Declarations.OfType<ShapeDeclarationSyntax>().Single().Fields.Single().Type!;
        var owner = ModuleAnalysis.Build(use, modules);
        Assert.Equal(new BoundTypeIdentity.Declared("Links.Left", "Item"), owner.BindType(type)?.Identity);
        Assert.Null(owner.VisibleTypeIdentity(type));
        var model = DocSystemBuilder.Build(modules, supplyAnalysis ? analysis : null).System;
        Assert.Empty(model.ReferenceIndex);
        Assert.Equal([new DocTypePart("Item", null)], model.Modules.Single(m => m.Name == "Links.Use").DeclarationLinks.Single().Types.Single().Parts);
    }

    [Fact]
    public void ContestedType_KeepsRecoveryWithoutADocIdentity()
    {
        var modules = new[] {
            "module Links.Left\nshape Item { V: Integer }",
            "module Links.Right\nshape Item { V: String }",
            "module Links.Use\nimport Links.Left\nimport Links.Right\nshape Box { Value: Item }"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(["TRULIC2082"], SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var type = modules[2].Declarations.OfType<ShapeDeclarationSyntax>().Single().Fields.Single().Type!;
        var owner = ModuleAnalysis.Build(modules[2], modules);
        Assert.True(VariantDomains.ResolveTypeOwnership(modules[2], "Item", ModuleVisibility.BuildModuleLookup(modules)).IsContested);
        Assert.Equal(new BoundTypeIdentity.Declared("Links.Left", "Item"), owner.BindType(type)?.Identity);
        Assert.Null(owner.VisibleTypeIdentity(type));
        var model = DocSystemBuilder.Build(modules).System;
        Assert.Empty(model.ReferenceIndex);
        Assert.All(model.Modules[2].DeclarationLinks.Single().Types.Single().Parts, part => Assert.Null(part.Target));
        Assert.Null(owner.MemberBaseTypeName("Item", "V"));
        Assert.Null(owner.MemberDeclaredTypeRef("Item", "V"));
        var scope = new Trulic.Compiler.Analysis.Binding.MemberTypeScope(ModuleVisibility.BuildModuleLookup(modules), "Links.Use");
        Assert.True(scope.MemberTypeMeansTheSame("Item", "String"));
        Assert.False(scope.MemberTypeMeansTheSame("Missing", "String"));
        Assert.True(scope.MemberTypeMeansTheSame("Integer", "String"));
    }

    [Fact]
    public void ReferenceIndex_SameShortName_UsesImportScope()
    {
        var modules = new[] {
            "module Links.Left\nshape Item { Value: Integer }",
            "module Links.Right\nshape Item { Value: String }",
            "module Links.Use\nimport Links.Left\nshape Box { Value: Item }"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
        var model = DocSystemBuilder.Build(modules).System;
        Assert.Equal(["Links.Left.Item:Links.Use"], model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(",", e.ReferencedBy)));
    }

    [Fact]
    public void ModulePage_ImportsAndDeclarationLinks_ArePresent()
    {
        var modules = new[] {
            "module Links.Shared\nshape Item { Value: Integer }",
            "module Links.Use\nimport Links.Shared\nshape Box { Value: Item }"
        }.Select(TrulicParser.Parse).ToList();
        var model = DocSystemBuilder.Build(modules).System;
        var page = DocumentationMarkdownEmitter.Emit(model, model.Modules.Single(m => m.Name == "Links.Use"));
        Assert.Contains("[Links.Shared](Links.Shared.md)", page);
        Assert.Contains("[Item](Links.Shared.md#", page);
    }

    [Fact]
    public void DeclarationRelationships_HaveExactForwardAndInverseSets()
    {
        var modules = new[] {
            "module Links.Shared\nshape Item { Value: Integer }\npure Item(n: Integer): Integer {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}\npure Leaf(n: Integer): Integer {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}",
            "module Links.Unused\nshape Spare { Value: Integer }",
            "module Links.Use\nimport Links.Shared\nimport Links.Unused\nshape Box { Value: List<Option<Item>> }\nunion Event { Added(Value: Item) }\ntype Local: Item\npure Run(n: Integer): Integer {\n  return Item(Leaf(n)) + Leaf(n)\n\n  verify \"one\" { (1) == 2 }\n}"
        }.Select(TrulicParser.Parse).ToList();
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var model = DocSystemBuilder.Build(modules).System;
        Assert.Equal(["Links.Shared:function:Item:Links.Use", "Links.Shared:function:Leaf:Links.Use", "Links.Shared:shape:Item:Links.Use"],
            model.ReferenceIndex.Select(e => $"{e.Module}:{e.Kind}:{e.Name}:{string.Join(',', e.ReferencedBy)}"));
        Assert.Equal(["Links.Shared:Links.Use", "Links.Unused:Links.Use", "Links.Use:"], model.Modules.Select(m => m.Name + ":" + string.Join(',', m.UsedBy)));
        var declarations = model.Modules.SelectMany(m => m.DeclarationLinks).ToList();
        Assert.Equal(["Links.Use.Run->Links.Shared.Item", "Links.Use.Run->Links.Shared.Leaf"],
            declarations.SelectMany(d => d.Calls.Select(t => $"{d.Target.Module}.{d.Target.Name}->{t.Module}.{t.Name}")));
        Assert.Equal(["Links.Shared.Item<-Links.Use.Run", "Links.Shared.Leaf<-Links.Use.Run"],
            declarations.SelectMany(d => d.CalledBy.Select(t => $"{d.Target.Module}.{d.Target.Name}<-{t.Module}.{t.Name}")));
        var reversed = DocSystemBuilder.Build(modules.AsEnumerable().Reverse().ToList()).System;
        Assert.Equal(DocumentationJsonEmitter.Emit(model with { Modules = model.Modules.OrderBy(m => m.Name, StringComparer.Ordinal).ToList() }),
            DocumentationJsonEmitter.Emit(reversed with { Modules = reversed.Modules.OrderBy(m => m.Name, StringComparer.Ordinal).ToList() }));
        var pages = model.Modules.Select(m => new HtmlDocPage("m-" + m.Name, m.Name,
            DocumentationMarkdownEmitter.Emit(model, m), m.Name)).ToList();
        var html = DocumentationHtmlEmitter.Emit(model, pages, "");
        Assert.Equal(new[] {
            "Links.Shared.md#/declarations/function/4974656d", "Links.Shared.md#/declarations/function/4c656166",
            "Links.Shared.md#/declarations/shape/4974656d", "Links.Shared.md#/declarations/shape/4974656d", "Links.Shared.md#/declarations/shape/4974656d",
            "Links.Use.md#/declarations/function/52756e", "Links.Use.md#/declarations/function/52756e"
        }, pages.SelectMany(p => System.Text.RegularExpressions.Regex.Matches(p.Markdown, @"\]\(([^)]+\.md#[^)]*)\)")
            .Select(m => m.Groups[1].Value)).Order(StringComparer.Ordinal));

        foreach (var page in pages)
        {
            foreach (System.Text.RegularExpressions.Match link in System.Text.RegularExpressions.Regex.Matches(page.Markdown, @"\]\(([^)]+\.md)(#[^)]*)?\)"))
            {
                var destination = Assert.Single(pages, p => p.Module + ".md" == link.Groups[1].Value);
                if (link.Groups[2].Success)
                {
                    var anchor = link.Groups[2].Value[1..];
                    Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(destination.Markdown,
                        System.Text.RegularExpressions.Regex.Escape($"<a id=\"{anchor}\"></a>")));
                    Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(html,
                        System.Text.RegularExpressions.Regex.Escape($"id=\"{destination.Id}{anchor}\"")));
                }
            }
        }

        foreach (var module in model.Modules)
        {
            var markdown = DocumentationMarkdownEmitter.Emit(model, module);
            foreach (var declaration in module.DeclarationLinks)
                Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(markdown,
                    System.Text.RegularExpressions.Regex.Escape($"<a id=\"{declaration.Target.Anchor}\"></a>")));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContestedPartialBuild_HasNoTypeTargetOrUser(bool supplyAnalysis)
    {
        var modules = new[] {
            "module Links.Left\nshape Item { V: Integer }",
            "module Links.Right\nshape Item { V: String }",
            "module Links.Use\nimport Links.Left\nimport Links.Right\nshape Box { Value: Item }"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(["TRULIC2082"], analysis.Diagnostics.Select(d => d.Code));
        var model = DocSystemBuilder.Build(modules, supplyAnalysis ? analysis : null).System;
        Assert.Empty(model.ReferenceIndex);
        var box = model.Modules.Single(m => m.Name == "Links.Use").DeclarationLinks.Single();
        Assert.Equal([new DocTypePart("Item", null)], box.Types.Single().Parts);
        Assert.All(model.Modules.SelectMany(m => m.DeclarationLinks), d => Assert.Empty(d.UsedBy));
    }

    [Theory]
    [InlineData("import Links.Left", "Links.Left")]
    [InlineData("import Links.Left { Item }", "Links.Left")]
    [InlineData("import Links.Left as L", "Links.Left")]
    [InlineData("import Links.Left { Other }", null)]
    [InlineData("import Links.Left\nimport Links.Left", "Links.Left")]
    public void TypeParts_FollowTheBareImportScope(string imports, string? expected)
    {
        var modules = new[] {
            "module Links.Left\nshape Item { V: Integer }\nshape Other { V: String }",
            $"module Links.Use\n{imports}\nshape Box {{ Value: Item }}"
        }.Select(TrulicParser.Parse).ToList();
        var model = DocSystemBuilder.Build(modules).System;
        var box = model.Modules.Single(m => m.Name == "Links.Use").DeclarationLinks.Single();
        Assert.Equal([expected], box.Types.Single().Parts.Select(p => p.Target?.Module));
        Assert.Equal(expected is null ? [] : ["Links.Left.Item:Links.Use"],
            model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("String")]
    public void ContestedAliases_KeepRecoveryForAliasConsumers(string rightBase)
    {
        var modules = new[] {
            "module Links.Left\ntype Item: Integer",
            $"module Links.Right\ntype Item: {rightBase}",
            "module Links.Use\nimport Links.Left\nimport Links.Right\nshape Box { Value: Item }"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(["TRULIC2082"], SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var owner = ModuleAnalysis.Build(modules[2], modules);
        Assert.Equal(["Integer"], VariantDomains.AliasBaseChain("Item", modules[2], ModuleVisibility.BuildModuleLookup(modules)).Select(hop => hop.Base.Head));
        Assert.True(owner.IsAliasName("Item"));
        Assert.True(owner.AliasChainContains("Item", "Integer"));
        Assert.Empty(owner.CollectInheritedChecks("Item"));
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("String")]
    public void ContestedAliasCandidate_KeepsRecovery(string rightBase)
    {
        var modules = new[] {
            "module Links.Left\ntype Item: Integer",
            $"module Links.Right\ntype Item: {rightBase}",
            "module Links.Use\nimport Links.Left\nimport Links.Right\ntype Wrapper: Item\nunion Envelope { Added(Value: Item) }"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(["TRULIC2082"], SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var owner = ModuleAnalysis.Build(modules[2], modules);
        Assert.Equal(new BoundTypeIdentity.Declared("Links.Left", "Item"), owner.BindType(modules[2].Declarations.OfType<TypeAliasDeclarationSyntax>().Single().BaseType!)?.Identity);
        Assert.True(owner.AliasChainContains("Wrapper", "Item"));
        Assert.Null(owner.MemberBaseTypeName("Added", "Value"));
        Assert.Null(owner.MemberDeclaredTypeRef("Added", "Value"));
        Assert.Null(owner.MemberDeclaredTypeName("Added", "Value"));
        Assert.Empty(owner.MemberAliasChecks("Added", "Value"));
    }

    [Fact]
    public void AliasChain_ContestedHopMustMatchTheDeclaringModule()
    {
        var modules = new[] {
            "module Links.Root\nunion State { Ready }",
            "module Links.Left\nimport Links.Root\ntype Hop: State",
            "module Links.Right\nimport Links.Root\ntype Hop: State\ntype Top: Hop",
            "module Links.Use\nimport Links.Left\nimport Links.Right\nimport Links.Root"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(["TRULIC2082"], SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var owner = ModuleAnalysis.Build(modules[3], modules);
        Assert.True(owner.AliasChainReadsAsDeclared("Hop"));
        Assert.False(owner.AliasChainReadsAsDeclared("Top"));
    }

    [Fact]
    public void ContestedBuiltInSpelling_DoesNotFallThroughOrLink()
    {
        var modules = new[] {
            "module Links.Left\nshape Integer { V: String }",
            "module Links.Right\nshape Integer { V: String }",
            "module Links.Use\nimport Links.Left\nimport Links.Right\nshape Box { Value: Integer }"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(["TRULIC2003", "TRULIC2003", "TRULIC2082"], analysis.Diagnostics.Select(d => d.Code));
        var type = modules[2].Declarations.OfType<ShapeDeclarationSyntax>().Single().Fields.Single().Type!;
        Assert.Equal(new BoundTypeIdentity.Declared("Links.Left", "Integer"), ModuleAnalysis.Build(modules[2], modules).BindType(type)?.Identity);
        var model = DocSystemBuilder.Build(modules, analysis).System;
        Assert.Empty(model.ReferenceIndex);
        Assert.Equal([new DocTypePart("Integer", null)], model.Modules.Single(m => m.Name == "Links.Use").DeclarationLinks.Single().Types.Single().Parts);
    }

    [Fact]
    public void DeclaredRejectionChannel_UsesItsResolvedTypeLink()
    {
        var modules = new[] {
            "module Links.Shared\nerror Fault { Bad }",
            """
            module Links.Use
            import Links.Shared
            pure Run(n: Integer): Integer rejects Fault
              check n >= 0 rejects Fault.Bad
            {
              return n

              verify "both" { (1) == 1
                (-1) rejects Fault.Bad }
            }
            """
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var model = DocSystemBuilder.Build(modules, analysis).System;
        var use = model.Modules.Single(m => m.Name == "Links.Use");
        var target = model.Modules.Single(m => m.Name == "Links.Shared").DeclarationLinks.Single().Target;
        Assert.Equal(new DocTypePart("Fault", target), use.DeclarationLinks.Single().Types.Single(t => t.Text == "Fault").Parts.Single());
        var page = DocumentationMarkdownEmitter.Emit(model, use);
        Assert.Equal("**Rejects:** [Fault](Links.Shared.md#/declarations/error/4661756c74)",
            page.Split('\n').Single(line => line.StartsWith("**Rejects:**", StringComparison.Ordinal)));
    }

    [Fact]
    public void DirectCalls_IncludeChecks_ExcludeRowsConstructionAndTransitiveReachability()
    {
        var modules = new[] { """
            module Links.Calls
            pure Positive(n: Integer): Boolean {
              return n > 0

              verify "positive" { (1) == true }
            }
            pure RowOnly(n: Integer): Integer {
              return n

              verify "one" { (1) == 1 }
            }
            pure Leaf(n: Integer): Integer {
              return n

              verify "one" { (1) == 1 }
            }
            pure Middle(n: Integer): Integer {
              return Leaf(n)

              verify "one" { (1) == 1 }
            }
            error Fault { Bad }
            shape Checked { Value: Integer
              check Value > 0 rejects Fault.Bad
            }
            pure Checked(n: Integer): Integer {
              return n

              verify "one" { (1) == 1 }
            }
            pure Run(n: Integer): Integer rejects Fault
              check Positive(n) rejects Fault.Bad
            {
              let value = Checked { Value: n }; return Middle(value.Value) + Middle(n)

              verify "row-only calls do not become body calls" { (RowOnly(1)) == 2
                (0) rejects Fault.Bad }
            }
            """ }.Select(TrulicParser.Parse).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
        var model = DocSystemBuilder.Build(modules).System;
        var declarations = model.Modules.Single().DeclarationLinks;
        Assert.Equal(["Middle->Leaf", "Run->Middle", "Run->Positive"], declarations.SelectMany(d => d.Calls.Select(t => d.Target.Name + "->" + t.Name)));
        Assert.Equal(["Leaf<-Middle", "Middle<-Run", "Positive<-Run"], declarations.SelectMany(d => d.CalledBy.Select(t => d.Target.Name + "<-" + t.Name)));
        Assert.Empty(model.ReferenceIndex);
    }

    [Fact]
    public void ExternDeclaration_IsAStaticCallSink()
    {
        // The host implementation is intentionally omitted: this fixture checks the declared interface only.
        var modules = new[] {
            "extern module Links.Host impl \"Host.impl.cs\"\npublic extern Read(n: Integer): Integer because \"the host returns its input\" verify \"one\" { (1) == 1 }",
            "module Links.Use\nimport Links.Host as H\npure Run(n: Integer): Integer rejects ExternFault {\n  return H.Read(n)\n\n  verify \"one\" { (1) == 1 }\n}"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
        var model = DocSystemBuilder.Build(modules).System;
        var declarations = model.Modules.SelectMany(m => m.DeclarationLinks).ToList();
        Assert.Equal(["Links.Use.Run->Links.Host.Read"], declarations.SelectMany(d => d.Calls.Select(t => d.Target.Module + "." + d.Target.Name + "->" + t.Module + "." + t.Name)));
        Assert.Equal(["Links.Host.Read<-Links.Use.Run"], declarations.SelectMany(d => d.CalledBy.Select(t => d.Target.Module + "." + d.Target.Name + "<-" + t.Module + "." + t.Name)));
        Assert.Equal(["Links.Host:Read:Links.Use"], model.ReferenceIndex.Select(e => e.Module + ":" + e.Name + ":" + string.Join(',', e.ReferencedBy)));
    }

    [Fact]
    public void PartialBuild_MissingImportedModel_ProducesNoDanglingTarget()
    {
        var module = TrulicParser.Parse("module Links.Use\nimport Links.Absent\nshape Box { Value: Item }");
        var model = DocSystemBuilder.Build([module]).System;
        Assert.Empty(model.ReferenceIndex);
        Assert.Equal([new DocTypePart("Item", null)], model.Modules.Single().DeclarationLinks.Single().Types.Single().Parts);
        var markdown = DocumentationMarkdownEmitter.Emit(model, model.Modules.Single());
        Assert.DoesNotContain("](Links.Absent.md", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void PartialSyntheticNames_HaveUniqueUtf8TargetsInBothFormats()
    {
        var source = TrulicParser.Parse("module Links.Names\nshape A { Value: Integer }\nshape B { Value: Integer }\nshape C { Value: Integer }\nshape Box { One: A, Two: B, Three: C }");
        var names = new Dictionary<string, string> { ["A"] = "a/b", ["B"] = "a-b", ["C"] = "Å" };
        // Punctuation names are a synthetic partial-model control, not source syntax.
        GreenElement Rewrite(GreenElement element) => element switch
        {
            GreenToken token when token.Kind == TokenKind.TypeIdentifier && names.TryGetValue(token.Value, out var renamed)
                => new GreenToken(token.Kind, renamed, renamed, token.Leading, token.Trailing),
            GreenNode node => new GreenNode(node.Kind, [.. node.Children.Select(Rewrite)]),
            _ => element,
        };
        var rewrittenGreen = (GreenNode)Rewrite(source.SyntaxTree.Green);
        var rewrittenText = new System.Text.StringBuilder();
        rewrittenGreen.WriteTo(rewrittenText, leading: true, trailing: true);
        var rewrittenTree = new SyntaxTree(rewrittenText.ToString(), rewrittenGreen, []);
        source = new ParsedModule(source.Name, rewrittenTree, source.Location, source.IsExtern);
        rewrittenTree.Module = source;
        var model = DocSystemBuilder.Build([source]).System;
        var module = model.Modules.Single();
        Assert.Equal(["/declarations/shape/426f78", "/declarations/shape/612d62", "/declarations/shape/612f62", "/declarations/shape/c385"], module.DeclarationLinks.Select(d => d.Target.Anchor));
        var markdown = DocumentationMarkdownEmitter.Emit(model, module);
        var html = DocumentationHtmlEmitter.Emit(model, [new HtmlDocPage("m-Links.Names", "Names", markdown, module.Name)], "");
        var blocks = System.Text.RegularExpressions.Regex.Matches(html, "<div class=\"decl\"[^>]*>[\\s\\S]*?</div>");
        foreach (var declaration in module.DeclarationLinks)
        {
            var block = Assert.Single(blocks.Cast<System.Text.RegularExpressions.Match>(), b =>
                b.Value.Contains($"data-name=\"{declaration.Target.Name.ToLowerInvariant()}\"", StringComparison.Ordinal));
            Assert.Equal(["m-Links.Names" + declaration.Target.Anchor],
                System.Text.RegularExpressions.Regex.Matches(block.Value, "<a id=\"([^\"]*/declarations/[^\"]+)\"").Select(m => m.Groups[1].Value));
        }
        foreach (var anchor in module.DeclarationLinks.Select(d => d.Target.Anchor))
        {
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(markdown, System.Text.RegularExpressions.Regex.Escape($"<a id=\"{anchor}\"></a>")));
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(html, System.Text.RegularExpressions.Regex.Escape($"id=\"m-Links.Names{anchor}\"")));
        }
        Assert.Equal(["Links.Names.md#/declarations/shape/612d62", "Links.Names.md#/declarations/shape/612f62", "Links.Names.md#/declarations/shape/c385"],
            System.Text.RegularExpressions.Regex.Matches(markdown, @"\]\(([^)]+\.md#[^)]*)\)").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void GenericParameter_ShadowingAnImportedType_RemainsPlainInEveryNestedPosition()
    {
        var modules = new[] {
            "module Links.Types\nshape T { V: Integer }",
            "module Links.Use\nimport Links.Types\nshape Box<T> { Value: Map<String, List<T>> }"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
        var model = DocSystemBuilder.Build(modules).System;
        Assert.Empty(model.ReferenceIndex);
        var type = model.Modules.Single(m => m.Name == "Links.Use").DeclarationLinks.Single().Types.Single();
        Assert.Equal("Map<String, List<T>>", type.Text);
        Assert.Equal(["Map", "<", "String", ", ", "List", "<", "T", ">", ">"], type.Parts.Select(p => p.Text));
        Assert.All(type.Parts, p => Assert.Null(p.Target));
    }

    [Fact]
    public void LocalPrivateAlias_LinksToItsOwnDeclaration()
    {
        var module = TrulicParser.Parse("module Links.Local\nprivate type Local: Integer\nprivate pure Echo(n: Local): Local {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}");
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
        var model = DocSystemBuilder.Build([module]).System;
        var declaration = model.Modules.Single().DeclarationLinks.Single(d => d.Target.Kind == "function");
        Assert.Equal([new DocTypePart("Local", new DocDeclarationTarget("Links.Local", "alias", "Local", "/declarations/alias/4c6f63616c"))], declaration.Types.Single().Parts);
        var markdown = DocumentationMarkdownEmitter.Emit(model, model.Modules.Single());
        Assert.Equal(["Links.Local.md#/declarations/alias/4c6f63616c", "Links.Local.md#/declarations/alias/4c6f63616c"],
            System.Text.RegularExpressions.Regex.Matches(markdown, @"\]\(([^)]+\.md#[^)]*)\)").Select(m => m.Groups[1].Value));
        Assert.Empty(model.ReferenceIndex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AliasBaseScope_IgnoresInaccessibleNamesInTheConsumer(bool reverse)
    {
        var imports = reverse ? "import Private.Library\nimport Alpha.Wide { Public }" : "import Alpha.Wide { Public }\nimport Private.Library";
        var modules = new[] {
            "module Alpha.Wide\ntype Base: Integer\ntype Public: Base",
            "module Private.Library\nprivate type Base: Decimal",
            $"module Beta.Narrow\n{imports}\nshape Box {{ Value: Public }}"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics);
        var owner = ModuleAnalysis.Build(modules[2], modules);
        Assert.True(owner.AliasChainReadsAsDeclared("Public"));
        Assert.Equal("Integer", owner.BaseTypeName("Public"));
        var model = DocSystemBuilder.Build(modules).System;
        Assert.Equal(["Alpha.Wide.Public:Beta.Narrow"], model.ReferenceIndex.Select(e => e.Module + "." + e.Name + ":" + string.Join(',', e.ReferencedBy)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InaccessibleFunctionPartialBuild_KeepsOnlyLocalPrivateCalls(bool supplyAnalysis)
    {
        var modules = new[] {
            "module Links.Host\nprivate pure Hidden(n: Integer): Integer { return n }\npure Wrapper(n: Integer): Integer {\n  return Hidden(n)\n\n  verify \"one\" { (1) == 1 }\n}",
            "module Links.Use\nimport Links.Host\npure Run(n: Integer): Integer {\n  return Hidden(n)\n\n  verify \"one\" { (1) == 1 }\n}"
        }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Equal(["TRULIC2176"], analysis.Diagnostics.Select(d => d.Code));
        var model = DocSystemBuilder.Build(modules, supplyAnalysis ? analysis : null).System;
        var declarations = model.Modules.SelectMany(m => m.DeclarationLinks).ToList();
        Assert.Equal(["Links.Host.Wrapper->Links.Host.Hidden"], declarations.SelectMany(d => d.Calls.Select(t => d.Target.Module + "." + d.Target.Name + "->" + t.Module + "." + t.Name)));
        Assert.Equal(["Links.Host.Hidden<-Links.Host.Wrapper"], declarations.SelectMany(d => d.CalledBy.Select(t => d.Target.Module + "." + d.Target.Name + "<-" + t.Module + "." + t.Name)));
        Assert.Empty(model.ReferenceIndex);
        var user = model.Modules.Single(m => m.Name == "Links.Use");
        Assert.DoesNotContain("Links.Host.md#/declarations/function/48696464656e", DocumentationMarkdownEmitter.Emit(model, user), StringComparison.Ordinal);
    }

    private static string EmitJson(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        return DocRender.Json([module], result);
    }

    private static string EmitJson(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var result = SemanticAnalyzer.Analyze(modules);
        return DocRender.Json(modules, result);
    }

    private static JsonDocument ParseJson(string json) =>
        JsonDocument.Parse(json);

    /// <summary>Find an error's variants array across all modules in the artifact.</summary>
    private static JsonElement FindErrorVariants(JsonDocument doc, string errorName)
    {
        foreach (var module in doc.RootElement.GetProperty("modules").EnumerateArray())
            foreach (var error in module.GetProperty("errors").EnumerateArray())
                if (error.GetProperty("name").GetString() == errorName)
                    return error.GetProperty("variants");
        throw new Xunit.Sdk.XunitException($"error '{errorName}' not found in artifact");
    }

    // =========================================================================
    // #380: codegen-injected error variants are surfaced in the artifact so the
    // documented error surface matches what a host must actually handle.
    // =========================================================================

    [Fact]
    public void ShapeTransitionGraph_OverAnImportedUnion_CarriesStartAndFinalStates()
    {
        // The governed union resolves through the module's imports, as the
        // generated IsTerminal resolves it.
        var json = EmitJson("""
            module Test.Shared

            union Status {
              Draft
              Shipped
            }
            """, """
            module Test.Orders

            import Test.Shared { Status }

            shape Order {
              State: Status
              transitions on State {
                Make: init => Draft
                Ship: Draft => Shipped
              }
            }
            """);
        using var doc = ParseJson(json);
        var order = doc.RootElement.GetProperty("modules").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == "Test.Orders")
            .GetProperty("shapes").EnumerateArray().Single();
        var graph = order.GetProperty("transitionGraph");

        Assert.Equal(["Draft"], graph.GetProperty("startStates").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["Shipped"], graph.GetProperty("finalStates").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void SharedErrorUnion_AcrossTwoExterns_SurfacesSingleInjectedUnexpected()
    {
        // UserError is rejected by two externs and also referenced by a
        // non-extern consumer in another module. Codegen injects exactly one
        // `Unexpected` variant; the artifact must show it (flagged injected),
        // and exactly once — not one per extern.
        using var doc = ParseJson(EmitJson(
            """
            extern module Ext.Users impl "U.impl.cs"

            error UserError {
              NotFound
            }

            public extern Get(id: String): Result<String, UserError>
            public extern Lookup(id: String): Result<String, UserError>
            """,
            """
            module App.Consumer
            import Ext.Users

            pure Check(id: String): String
              rejects UserError
              check id.Length > 0 rejects UserError.NotFound
            {
              return id
            }
            """));

        var variants = FindErrorVariants(doc, "UserError");
        var names = variants.EnumerateArray()
            .Select(v => v.GetProperty("name").GetString())
            .ToList();

        // Declared variant present and NOT flagged injected.
        Assert.Contains("NotFound", names);
        var declared = variants.EnumerateArray().Single(v => v.GetProperty("name").GetString() == "NotFound");
        Assert.False(declared.TryGetProperty("injected", out _));

        // Injected Unexpected present exactly once, flagged injected.
        Assert.Equal(1, names.Count(n => n == "Unexpected"));
        var unexpected = variants.EnumerateArray().Single(v => v.GetProperty("name").GetString() == "Unexpected");
        Assert.True(unexpected.GetProperty("injected").GetBoolean());
    }

    [Fact]
    public void ErrorNotRejectedByAnyExtern_HasNoInjectedVariant()
    {
        using var doc = ParseJson(EmitJson("""
            module Test.Doc
            error PlainError {
              Bad
            }
            pure Fail(n: Integer): Integer
              rejects PlainError
              check n > 0 rejects PlainError.Bad
            { return n }
            """));

        var variants = FindErrorVariants(doc, "PlainError");
        var names = variants.EnumerateArray().Select(v => v.GetProperty("name").GetString()).ToList();
        Assert.Equal(new[] { "Bad" }, names);
        Assert.DoesNotContain(variants.EnumerateArray(), v => v.TryGetProperty("injected", out _));
    }

    // =========================================================================
    // #306: emitNamespace on the module def
    // =========================================================================

    [Fact]
    public void AForallClaim_WritesItsResult_InEachStateOfTheRun()
    {
        // #407, #1392: every claim has a result. A build that runs no claims
        // writes `notRun`, a run with no row for the claim `noResult`, and a
        // proof carries its assumption evidence.
        var src = """
            module Test.Doc
            pure Id(n: Integer): Integer
            {
              return n

              verify "identity" forall (n) { (n) == n }
            }
            """;
        var module = TrulicParser.Parse(src);
        var result = SemanticAnalyzer.Analyze([module]);
        var proof = module.Declarations.OfType<FunctionDeclarationSyntax>().Single().ForallBlocks.Single();
        var key = DocVerificationStatus.KeyFor("Test.Doc.Id", DocVerificationStatus.Forall,
            proof.Location.Line, proof.Location.Column);

        string ResultOf(DocClaimRun? claims)
        {
            using var doc = ParseJson(DocRender.Json([module], result, claims: claims));
            return doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0]
                .GetProperty("forallClaims")[0].GetProperty("result").GetRawText();
        }

        Assert.Equal("""{"kind":"notRun"}""", Compact(ResultOf(null)));
        Assert.Equal("""{"kind":"noResult"}""", Compact(ResultOf(DocRender.Claims(new Dictionary<string, ClaimResult>()))));
        Assert.Equal("""{"kind":"proven","assumptions":"obligation at line 3: bounded input at line 2"}""", Compact(ResultOf(
            DocRender.Claims(new Dictionary<string, ClaimResult> { [key] = new ClaimResult.Proven("obligation at line 3: bounded input at line 2") }))));
        Assert.Equal("""{"kind":"proven"}""", Compact(ResultOf(
            DocRender.Claims(new Dictionary<string, ClaimResult> { [key] = new ClaimResult.Proven(null) }))));
        Assert.Equal("""{"kind":"sampled","cases":200}""", Compact(ResultOf(
            DocRender.Claims(new Dictionary<string, ClaimResult> { [key] = new ClaimResult.Sampled(200) }))));
    }

    private static string Compact(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.ToJsonString();

    [Fact]
    public void EmitNamespace_NoPrefix_Omitted()
    {
        var json = EmitJson("module Test.Plain");
        var module = ParseJson(json).RootElement.GetProperty("modules")[0];

        Assert.False(module.TryGetProperty("emitNamespace", out _),
            "emitNamespace must be absent when the resolved namespace equals the module name");
    }

    [Fact]
    public void EmitNamespace_ConfigPrefix_Surfaced()
    {
        var module = TrulicParser.Parse("module Test.Plain");
        var result = SemanticAnalyzer.Analyze([module]);
        var config = new Trulic.Compiler.Config.TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>(),
            NamespacePrefix: "Acme");

        var json = DocRender.Json([module], result, config: config);
        var moduleJson = ParseJson(json).RootElement.GetProperty("modules")[0];

        Assert.Equal("Acme.Test.Plain", moduleJson.GetProperty("emitNamespace").GetString());
        Assert.Equal("Test.Plain", moduleJson.GetProperty("name").GetString());
    }

    // =========================================================================
    // ADR-0005: extern visibility + impl binding in the doc artifact
    // =========================================================================

    [Fact]
    public void ExternModule_ImplPaths_AndPerFunctionVisibility_Surface()
    {
        var json = EmitJson("""
            extern module Standard.Security impl "Security.impl.cs"

            public extern Sha256(data: Bytes): Bytes
            extern Helper(x: Integer): Integer
            """);
        var module = ParseJson(json).RootElement.GetProperty("modules")[0];

        var implPaths = module.GetProperty("implPaths");
        Assert.Equal("Security.impl.cs", implPaths[0].GetString());

        var functions = module.GetProperty("functions");
        var byName = functions.EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal("public", byName["Sha256"].GetProperty("visibility").GetString());
        Assert.Equal("internal", byName["Helper"].GetProperty("visibility").GetString());
    }

    [Fact]
    public void ReachesExtern_SurfacesForExternReachingFunction_OmittedOtherwise()
    {
        var json = EmitJson("""
            extern module Lib.Crypto impl "Crypto.impl.cs"
            public extern Hash(data: Bytes): Bytes
            """, """
            module App.Core
            import Lib.Crypto
            pure Digest(d: Bytes): Bytes { return Hash(d) }
            pure Pure(x: Integer): Integer { return x + 1 }
            """);
        var modules = ParseJson(json).RootElement.GetProperty("modules");
        var app = modules.EnumerateArray().Single(m => m.GetProperty("name").GetString() == "App.Core");
        var byName = app.GetProperty("functions").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString()!);

        Assert.True(byName["Digest"].GetProperty("reachesExtern").GetBoolean());
        Assert.False(byName["Pure"].TryGetProperty("reachesExtern", out _));
    }

    [Fact]
    public void NonExternFunction_IsPublicByDefault_AndModuleOmitsImplPaths()
    {
        var json = EmitJson("""
            module Test.App
            pure Add(a: Integer, b: Integer): Integer { return a + b }
            """);
        var module = ParseJson(json).RootElement.GetProperty("modules")[0];

        Assert.False(module.TryGetProperty("implPaths", out _));
        var add = module.GetProperty("functions")[0];
        // Every function carries its visibility since 0.30 (#1247).
        Assert.Equal("public", add.GetProperty("visibility").GetString());
    }

    [Fact]
    public void ExternFunctions_SurfaceImplicitRejects()
    {
        var json = EmitJson("""
            extern module Standard.Encoding impl "Encoding.impl.cs"

            error EncodingError {
              InvalidHexCharacter
            }

            public extern ToHex(data: Bytes): String
            public extern FromHex(text: String): Result<Bytes, EncodingError>
            """);
        var functions = ParseJson(json).RootElement.GetProperty("modules")[0].GetProperty("functions");
        var byName = functions.EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);

        Assert.Equal("ExternFault", byName["ToHex"].GetProperty("rejects").GetString());
        Assert.Equal("EncodingError", byName["FromHex"].GetProperty("rejects").GetString());
    }

    // =========================================================================
    // Basic structure
    // =========================================================================

    [Fact]
    public void EmptyModule_ProducesMinimalJson()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        Assert.Equal(DocSystem.ArtifactVersion, doc.RootElement.GetProperty("version").GetString());
        Assert.True(doc.RootElement.TryGetProperty("modules", out var modules));
        Assert.Equal(1, modules.GetArrayLength());
        Assert.Equal("Test.Empty", modules[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Module_WithRationale_IncludesRationale()
    {
        var json = EmitJson("""
            module Test.Rationale

            rationale {
              This module demonstrates rationale blocks.
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        Assert.True(module.TryGetProperty("rationale", out var rationale));
        Assert.Contains("demonstrates rationale", rationale.GetString());
    }

    // =========================================================================
    // Types and shapes
    // =========================================================================

    [Fact]
    public void Shape_WithFields_IncludesFieldTypes()
    {
        var json = EmitJson("""
            module Test.Shapes

            shape Product {
              Name: String
              Price: Decimal
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        Assert.Equal(1, shapes.GetArrayLength());
        var product = shapes[0];
        Assert.Equal("Product", product.GetProperty("name").GetString());
        Assert.Equal(2, product.GetProperty("fields").GetArrayLength());
    }

    [Fact]
    public void Shape_WithTags_IncludesGovernanceMetadata()
    {
        var json = EmitJson("""
            module Test.Tags

            tag PII propagates

            shape User {
              @PII
              Email: String
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        var user = shapes[0];
        var fields = user.GetProperty("fields");
        var emailField = fields[0];
        Assert.True(emailField.TryGetProperty("tags", out var tags));
        Assert.True(tags.GetArrayLength() > 0);
    }

    // =========================================================================
    // Functions and verification
    // =========================================================================

    [Fact]
    public void Function_WithVerify_IncludesVerifications()
    {
        var json = EmitJson("""
            module Test.Verify

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "Doubles value" {
                (2) == 4
              }
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var functions = module.GetProperty("functions");
        Assert.Equal(1, functions.GetArrayLength());
        var func = functions[0];
        Assert.Equal("Double", func.GetProperty("name").GetString());
        Assert.True(func.TryGetProperty("verifications", out var verifications));
        Assert.True(verifications.GetArrayLength() > 0);
    }

    [Fact]
    public void Function_WithFulfills_IncludesRequirementLinks()
    {
        var json = EmitJson("""
            module Test.Fulfills

            pure Calculate(n: Integer): Integer
              fulfills("SPEC-101", "GH-42")
            {
              return n + n

              verify "Basic calc" {
                (5) == 10
              }
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var func = module.GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("fulfills", out var fulfills));
        Assert.Equal(2, fulfills.GetArrayLength());
        Assert.Equal("SPEC-101", fulfills[0].GetString());
    }

    // =========================================================================
    // Unions
    // =========================================================================

    [Fact]
    public void Union_WithVariants_IncludesAllVariants()
    {
        var json = EmitJson("""
            module Test.Unions

            union OrderStatus {
              Draft
              Active
              Shipped
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var unions = module.GetProperty("unions");
        Assert.Equal(1, unions.GetArrayLength());
        var orderStatus = unions[0];
        Assert.Equal(3, orderStatus.GetProperty("variants").GetArrayLength());
    }

    [Fact]
    public void Union_WithTypeCases_ListsEveryCaseByKind_InDeclarationOrder()
    {
        var json = EmitJson("""
            module Test.Unions

            shape Card {
              Number: Integer
            }

            union Tender(Card, List<Integer>) {
              Cash(Amount: Integer)
            }
            """);
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        var doc = ParseJson(json);
        var tender = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0];
        var cases = tender.GetProperty("cases").EnumerateArray()
            .Select(c => $"{c.GetProperty("name").GetString()}:{c.GetProperty("kind").GetString()}:"
                + (c.TryGetProperty("type", out var type) ? type.GetString() : "")
                + (c.TryGetProperty("fields", out var fields) ? fields.GetArrayLength().ToString(System.Globalization.CultureInfo.InvariantCulture) : ""))
            .ToList();
        Assert.Equal(["Card:type:Card", "List<Integer>:type:List<Integer>", "Cash:inline:1"], cases);
        Assert.Equal(1, tender.GetProperty("variants").GetArrayLength());
    }

    // =========================================================================
    // Transitions
    // =========================================================================

    [Fact]
    public void Transition_IncludesStateGraph()
    {
        var json = EmitJson("""
            module Test.Transitions

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapes = module.GetProperty("shapes");
        var order = shapes[0];
        Assert.True(order.TryGetProperty("transitionGraph", out var graph));
        Assert.True(graph.TryGetProperty("transitions", out var transitions));
        Assert.True(transitions.GetArrayLength() > 0);
    }

    [Fact]
    public void NeverClaims_AndFinalStates_AreInTheGraph()
    {
        var json = EmitJson("""
            module Test.Transitions

            union Status {
              Draft
              Active
              Shipped
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active
                Ship: Active => Shipped
                never Shipped => Draft because "No revert"
                never ever Shipped => Active
              }
            }
            """);
        var doc = ParseJson(json);
        var graph = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("transitionGraph");
        Assert.Equal(
            """{"finalStates":["Shipped"],"transitions":[{"from":"Draft","to":"Active","name":"Activate"},"""
            + """{"from":"Active","to":"Shipped","name":"Ship"}],"never":[{"from":["Shipped"],"to":"Draft","ever":false,"reason":"No revert"},"""
            + """{"from":["Shipped"],"to":"Active","ever":true}],"states":["Draft","Active","Shipped"],"stateCommands":["""
            + """{"name":"Activate","params":[]},{"name":"Ship","params":[]}]}""",
            JsonSerializer.Serialize(graph));
    }

    [Fact]
    public void UnionBlock_WritesItsGraph_WithTheEntry_AndUnchangedArrows()
    {
        var json = EmitJson("""
            module Test.Transitions

            union Door {
              Open
              Closed

              transitions {
                Build: init => Closed
                Toggle: Closed => Open
                Touch: Open => unchanged
              }
            }
            """);
        var doc = ParseJson(json);
        var union = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0];
        Assert.Equal(
            """{"startStates":["Closed"],"finalStates":["Open"],"transitions":[{"from":"init","to":"Closed","name":"Build"},"""
            + """{"from":"Closed","to":"Open","name":"Toggle"},{"from":"Open","to":"Open","unchanged":true,"name":"Touch"}],"never":[],"states":["Open","Closed"],"stateCommands":["""
            + """{"name":"Build","params":[]},{"name":"Toggle","params":[]},{"name":"Touch","params":[]}]}""",
            JsonSerializer.Serialize(union.GetProperty("transitionGraph")));
    }

    // =========================================================================
    // Tags
    // =========================================================================

    [Fact]
    public void Tag_WithPropagates_IncludesPropagationFlag()
    {
        var json = EmitJson("""
            module Test.Tags

            tag PII propagates
            tag Public
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var tags = module.GetProperty("tags");
        Assert.Equal(2, tags.GetArrayLength());
        // Find the PII tag
        var pii = tags.EnumerateArray().First(t => t.GetProperty("name").GetString() == "PII");
        Assert.True(pii.GetProperty("propagates").GetBoolean());
        var pub = tags.EnumerateArray().First(t => t.GetProperty("name").GetString() == "Public");
        Assert.False(pub.GetProperty("propagates").GetBoolean());
    }

    // =========================================================================
    // Examples
    // =========================================================================

    [Fact]
    public void Example_IncludedInJson()
    {
        var json = EmitJson("""
            module Test.Examples

            shape Product {
              Name: String
              Price: Decimal

              example Standard {
                Name: "Widget"
                Price: 9.99
              }
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.True(shape.TryGetProperty("examples", out var examples));
        Assert.True(examples.GetArrayLength() > 0);
    }

    [Fact]
    public void NestedBlockDocs_ArePresentAtEveryNamedOwner()
    {
        var json = EmitJson("""
            module Test.NestedDocs
            union State {
              A
              B
            }
            shape Sample {
              Status: State
              /// The standard fixture.
              example Standard { Status: State.A }
              transitions on Status {
                /// Advances the state.
                Go() { A => B }
                /// Checks the transition.
                verify "go" { Go(Sample.Standard) is { Status: State.B } }
              }
            }
            pure Identity(n: Integer): Integer
            {
              return n

              /// Checks the function.
              verify "identity" { (1) == 1 }
            }
            """);
        using var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shape = module.GetProperty("shapes")[0];

        var example = shape.GetProperty("examples")[0];
        Assert.Equal("The standard fixture.", example.GetProperty("docs").GetString());
        Assert.False(example.TryGetProperty("description", out _));
        var graph = shape.GetProperty("transitionGraph");
        Assert.Equal("Advances the state.", graph.GetProperty("transitions")[0].GetProperty("docs").GetString());
        Assert.Equal("Checks the transition.", graph.GetProperty("verifications")[0].GetProperty("docs").GetString());
        Assert.Equal("Checks the function.", module.GetProperty("functions")[0]
            .GetProperty("verifications")[0].GetProperty("docs").GetString());
    }

    // =========================================================================
    // #159/#160/#161 — doc comment coverage and trait emission
    // =========================================================================

    [Fact]
    public void Shape_FieldDocs_ArePresent()
    {
        var json = EmitJson("""
            module Test.FieldDocs

            /// A cart line item.
            shape LineItem {
              /// Stock keeping unit
              Sku: String
              /// Ordered quantity
              Quantity: Integer
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.Equal("A cart line item.", shape.GetProperty("docs").GetString());
        var fields = shape.GetProperty("fields");
        Assert.Equal("Stock keeping unit", fields[0].GetProperty("docs").GetString());
        Assert.Equal("Ordered quantity", fields[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void Union_VariantDocs_ArePresent()
    {
        var json = EmitJson("""
            module Test.VariantDocs

            /// All possible order statuses.
            union OrderStatus {
              /// Customer is still editing
              Draft
              /// Order has been confirmed
              Confirmed
            }
            """);
        var doc = ParseJson(json);
        var union = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0];
        Assert.Equal("All possible order statuses.", union.GetProperty("docs").GetString());
        var variants = union.GetProperty("variants");
        Assert.Equal("Customer is still editing", variants[0].GetProperty("docs").GetString());
        Assert.Equal("Order has been confirmed", variants[1].GetProperty("docs").GetString());
    }

    [Fact]
    public void Traits_AreEmittedWithDocsAndFields()
    {
        var json = EmitJson("""
            module Test.Traits

            /// Anything that can be priced.
            trait Billable {
              Total: Decimal
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        Assert.True(module.TryGetProperty("traits", out var traits));
        Assert.Equal(1, traits.GetArrayLength());
        var billable = traits[0];
        Assert.Equal("Billable", billable.GetProperty("name").GetString());
        Assert.Equal("Anything that can be priced.", billable.GetProperty("docs").GetString());
        Assert.Equal(1, billable.GetProperty("fields").GetArrayLength());
    }

    [Fact]
    public void Shape_ImplementingTrait_ListsTraitRef()
    {
        var json = EmitJson("""
            module Test.TraitImpl

            trait Billable {
              Total: Decimal
            }

            shape LineItem : Billable {
              Total: Decimal
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.True(shape.TryGetProperty("traits", out var traits));
        Assert.Equal("Billable", traits[0].GetString());
    }

    [Fact]
    public void Function_Docs_ArePresent()
    {
        var json = EmitJson("""
            module Test.FuncDocs

            /// Doubles its input.
            pure Double(n: Integer): Integer
            {
              return n + n

              verify "simple" { (2) == 4 }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("Doubles its input.", func.GetProperty("docs").GetString());
    }

    // =========================================================================
    // #175 — generic type arguments preserved in emitted JSON
    // =========================================================================

    [Fact]
    public void Field_WithGenericType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.Generics

            shape Audit {
              CreatedAt: Instant
              UpdatedAt: Option<Instant>
            }
            """);
        var doc = ParseJson(json);
        var fields = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("fields");
        Assert.Equal("Instant", fields[0].GetProperty("type").GetString());
        Assert.Equal("Option<Instant>", fields[1].GetProperty("type").GetString());
    }

    [Fact]
    public void Field_WithNestedGenerics_PreservesFullShape()
    {
        var json = EmitJson("""
            module Test.NestedGenerics

            shape Index {
              Buckets: List<Map<String, Integer>>
            }
            """);
        var doc = ParseJson(json);
        var field = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("fields")[0];
        Assert.Equal("List<Map<String, Integer>>", field.GetProperty("type").GetString());
    }

    [Fact]
    public void Function_WithGenericReturnType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.GenericReturn

            pure FindOne(id: Integer): Option<String>
            {
              return None

              verify "miss" { (0) == None }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("Option<String>", func.GetProperty("returns").GetString());
    }

    [Fact]
    public void VariantField_WithGenericType_PreservesTypeArguments()
    {
        var json = EmitJson("""
            module Test.VariantGenerics

            union Maybe {
              Present(Items: List<Integer>)
              Absent
            }
            """);
        var doc = ParseJson(json);
        var fields = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("unions")[0].GetProperty("variants")[0].GetProperty("fields");
        Assert.Equal("List<Integer>", fields[0].GetProperty("type").GetString());
    }

    // =========================================================================
    // Empty doc comments are not written as "docs": ""
    // =========================================================================

    [Fact]
    public void EmptyDocComment_DoesNotEmitDocsProperty()
    {
        // `///` followed by whitespace is parsed as a DocComment with empty/whitespace text.
        var json = EmitJson("""
            module Test.EmptyDoc

            ///
            shape Placeholder {
              Value: Integer
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.False(shape.TryGetProperty("docs", out _), "Empty doc comments must not produce an empty 'docs' string");
    }

    // =========================================================================
    // Deterministic emission for committed docs/generated/ artifacts
    // =========================================================================

    [Fact]
    public void Emit_NeverWritesATimestamp()
    {
        var module = TrulicParser.Parse("module Test.Stable");
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocRender.Json([module], result);

        var doc = ParseJson(json);
        Assert.False(doc.RootElement.TryGetProperty("generatedAt", out _));
        Assert.Equal(DocSystem.ArtifactVersion, doc.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public void Emit_ProducesByteIdenticalOutput()
    {
        var module = TrulicParser.Parse("module Test.Stable");
        var result = SemanticAnalyzer.Analyze([module]);
        var first = DocRender.Json([module], result);
        var second = DocRender.Json([module], result);
        Assert.Equal(first, second);
    }

    // =========================================================================
    // #180 — type alias check clauses + rejects target
    // =========================================================================

    [Fact]
    public void TypeAlias_WithCheck_EmitsFormattedConditionAndRejects()
    {
        var json = EmitJson("""
            module Test.TypeChecks

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """);
        var doc = ParseJson(json);
        var type = doc.RootElement.GetProperty("modules")[0].GetProperty("types")[0];
        Assert.Equal("Money", type.GetProperty("name").GetString());
        Assert.True(type.TryGetProperty("checks", out var checks));
        Assert.Equal(1, checks.GetArrayLength());
        var check = checks[0];
        Assert.Equal("value >= 0.0", check.GetProperty("condition").GetString());
        Assert.Contains("InvalidMoney", check.GetProperty("rejects").GetString());
    }

    // =========================================================================
    // #751 — an alias's rejection is scoped and carries a message; a rejects
    // clause of several channels lists each one.
    // =========================================================================

    [Fact]
    public void AliasCheck_CarriesItsScopedRejectionAndMessage()
    {
        var json = EmitJson("""
            module Test.AliasRejections

            error MathError {
              Overflow
            }

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")
              check value <= 100 rejects MathError.Overflow
            """);
        var doc = ParseJson(json);
        var checks = doc.RootElement.GetProperty("modules")[0].GetProperty("types")[0].GetProperty("checks");
        Assert.Equal("WireId.OutOfRange", checks[0].GetProperty("rejection").GetString());
        Assert.Equal("a wire id is not negative", checks[0].GetProperty("message").GetString());
        Assert.Equal("MathError.Overflow", checks[1].GetProperty("rejection").GetString());
        Assert.False(checks[1].TryGetProperty("message", out _));
    }

    [Fact]
    public void ShapeAndEntityChecks_CarryTheirScopedRejectionAndMessage()
    {
        // Since 0.29 a shape's and an entity's check name their rejection as an
        // alias's does: scoped to the record when the name is its own.
        var json = EmitJson("""
            module Test.RecordRejections

            error MathError {
              Overflow
            }

            shape Account {
              Balance: Integer

              check Balance >= 0 rejects Negative("a balance is never negative")
              check Balance <= 1000 rejects MathError.Overflow
            }

            entity Ledger {
              Id: String
              Total: Integer

              check Total >= 0 rejects Overdrawn
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapeChecks = module.GetProperty("shapes")[0].GetProperty("checks");
        Assert.Equal("Account.Negative", shapeChecks[0].GetProperty("rejection").GetString());
        Assert.Equal("a balance is never negative", shapeChecks[0].GetProperty("message").GetString());
        Assert.Equal("MathError.Overflow", shapeChecks[1].GetProperty("rejection").GetString());
        Assert.False(shapeChecks[1].TryGetProperty("message", out _));

        var entityCheck = module.GetProperty("entities")[0].GetProperty("checks")[0];
        Assert.Equal("Ledger.Overdrawn", entityCheck.GetProperty("rejection").GetString());
        Assert.False(entityCheck.TryGetProperty("message", out _));
    }

    [Fact]
    public void FunctionChecks_CarryNoAliasRejection()
    {
        var json = EmitJson("""
            module Test.FunctionChecks

            error E {
              Bad
            }

            pure F(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Bad
            {
              return n

              verify "rows" {
                (1) == 1
                (0) rejects E.Bad
              }
            }
            """);
        var doc = ParseJson(json);
        var check = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("checks")[0];
        Assert.False(check.TryGetProperty("rejection", out _));
    }

    [Fact]
    public void RejectsClause_OfSeveralChannels_ListsEachChannel()
    {
        var json = EmitJson("""
            module Test.Channels

            error MathError {
              DivideByZero
            }

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Both(i: Integer, d: Integer): WireId
              rejects MathError.DivideByZero | WireId.OutOfRange
            {
              if (d == 0) {
                reject MathError.DivideByZero
              }
              let w: WireId = i - d
              return w

              verify "both" {
                (4, 2) == 2
                (4, 0) rejects MathError.DivideByZero
                (-4, 2) rejects WireId.OutOfRange
              }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("MathError.DivideByZero | WireId.OutOfRange", func.GetProperty("rejects").GetString());
        Assert.Equal(
            new[] { "MathError.DivideByZero", "WireId.OutOfRange" },
            func.GetProperty("rejectsChannels").EnumerateArray().Select(c => c.GetString() ?? "").ToArray());
    }

    [Fact]
    public void TypeAlias_VerificationsEmitCompleteAssertions()
    {
        var json = EmitJson("""
            module Test.AliasDocs
            error Bad { Invalid }
            type Positive: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" {
                (0) rejects Bad.Invalid
                (1) == 1
              }
            """);
        var type = ParseJson(json).RootElement
            .GetProperty("modules")[0].GetProperty("types")[0];
        var verification = Assert.Single(type.GetProperty("verifications").EnumerateArray());
        Assert.Equal("boundary", verification.GetProperty("name").GetString());
        var assertions = verification.GetProperty("assertions");
        Assert.Equal(2, assertions.GetArrayLength());
        Assert.Equal("rejects", assertions[0].GetProperty("expected").GetProperty("kind").GetString());
        Assert.Equal("compares", assertions[1].GetProperty("expected").GetProperty("kind").GetString());
    }

    // =========================================================================
    // #176 — example block field assignments
    // =========================================================================

    [Fact]
    public void ExampleBlock_EmitsAssignmentsWithPathAndValue()
    {
        var json = EmitJson("""
            module Test.Examples

            shape LineItem {
              Sku: String
              Quantity: Integer

              example Standard {
                Sku: "WIDGET-001"
                Quantity: 2
              }
            }
            """);
        var doc = ParseJson(json);
        var example = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0];
        Assert.Equal("Standard", example.GetProperty("name").GetString());
        Assert.True(example.TryGetProperty("assignments", out var assignments));
        Assert.Equal(2, assignments.GetArrayLength());
        Assert.Equal("Sku", assignments[0].GetProperty("path").GetString());
        Assert.Equal("\"WIDGET-001\"", assignments[0].GetProperty("value").GetProperty("text").GetString());
        Assert.Equal("Quantity", assignments[1].GetProperty("path").GetString());
        Assert.Equal("2", assignments[1].GetProperty("value").GetProperty("text").GetString());
    }

    /// <summary>#700: a written example type is carried as written; an example
    /// without one carries no <c>type</c>.</summary>
    [Fact]
    public void ExampleBlock_EmitsItsWrittenTypeOnlyWhenWritten()
    {
        var json = EmitJson("""
            module Test.Examples

            shape Box<T> {
              Payload: T

              example One: Box<Integer> {
                Payload: 1
              }
            }

            shape Point {
              X: Integer

              example Origin {
                X: 0
              }
            }
            """);
        var shapes = ParseJson(json).RootElement.GetProperty("modules")[0].GetProperty("shapes");
        var spelled = shapes[0].GetProperty("examples")[0];
        var bare = shapes[1].GetProperty("examples")[0];
        Assert.Equal(["name", "type", "assignments"], spelled.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Box<Integer>", spelled.GetProperty("type").GetString());
        Assert.Equal(["name", "assignments"], bare.EnumerateObject().Select(p => p.Name));
    }

    // =========================================================================
    // #179 — function params, rejects, capabilities
    // =========================================================================

    [Fact]
    public void Function_EmitsParamsWithTypes()
    {
        var json = EmitJson("""
            module Test.FuncParams

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer
            {
              return value

              verify "identity" { (5, 0, 10) == 5 }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        var parameters = func.GetProperty("params");
        Assert.Equal(3, parameters.GetArrayLength());
        Assert.Equal("value", parameters[0].GetProperty("name").GetString());
        Assert.Equal("Integer", parameters[0].GetProperty("type").GetString());
        Assert.Equal("max", parameters[2].GetProperty("name").GetString());
    }

    [Fact]
    public void Function_WithRejectsAndCapabilities_EmitsBoth()
    {
        var json = EmitJson("""
            module Test.FuncRejects

            error OrderError {
              Invalid(Reason: String)
            }

            shape Order {
              Id: Uuid
            }

            contextual SubmitOrder(order: Order): Order
              rejects OrderError
              using [Moment]
            {
              return order

              verify "placeholder" { (Order.Sample) == Order.Sample }
            }

            shape OrderSample {
              Id: Uuid
              example Sample {
                Id: "00000000-0000-0000-0000-000000000000"
              }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("SubmitOrder", func.GetProperty("name").GetString());
        Assert.Equal("contextual", func.GetProperty("kind").GetString());
        Assert.Equal("OrderError", func.GetProperty("rejects").GetString());
        var capabilities = func.GetProperty("capabilities");
        Assert.Equal(1, capabilities.GetArrayLength());
        Assert.Equal("Moment", capabilities[0].GetString());
    }

    // =========================================================================
    // #178 — read models (re-expressed from projections, #744, D5)
    // =========================================================================
    //
    // A read model is its shape's `transitions` block, so the artifact carries
    // it in that shape's `transitionGraph`: its `handles` groups, its seed and
    // its rows. Retired with the `projections` array (schema 0.27):
    // ProjectionHandler_SingleReturnStatement_ReportsSizeOne, a handler's
    // statement count, which a fact (an arrow) does not have.

    [Fact]
    public void ReadModel_EmitsItsHandlesGroup()
    {
        var json = EmitJson("""
            module Test.Projection

            union OrderEvent {
              Submitted(Id: Uuid)
              Paid(Id: Uuid, Amount: Decimal)
            }

            shape Dashboard {
              Count: Integer
              Total: Decimal

              transitions {
                init {
                  Count: 0,
                  Total: 0.00
                }

                OrderEvent {
                  Submitted evt: _ => with { Count: Count + 1 }
                  Paid evt: _ => with { Total: Total + evt.Amount }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var graph = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("transitionGraph");
        var handles = graph.GetProperty("handles");
        Assert.Equal(1, handles.GetArrayLength());
        var group = handles[0];
        Assert.Equal("OrderEvent", group.GetProperty("union").GetString());
        Assert.Equal(["Submitted", "Paid"], group.GetProperty("facts").EnumerateArray().Select(e => e.GetString()));
        // #370: a total group declares no error channel, so the key is absent
        // rather than null — consumers distinguish "total" from "rejects null".
        Assert.False(group.TryGetProperty("rejects", out _));
    }

    // #370: the declared error channel surfaces in the artifact.
    [Fact]
    public void ReadModel_RejectsContract_EmitsRejectsKey()
    {
        var json = EmitJson("""
            module Test.Projection

            error LedgerError {
              Overdrawn(Attempted: Integer)
            }

            union LedgerEvent {
              Withdrawn(Amount: Integer)
            }

            shape Ledger {
              Balance: Integer

              transitions {
                init { Balance: 0 }

                LedgerEvent {
                  Withdrawn evt: _ => with { Balance: Balance - evt.Amount }
                    check evt.Amount <= Balance rejects LedgerError.Overdrawn(evt.Amount)
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var group = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("handles")[0];
        Assert.Equal("LedgerEvent", group.GetProperty("union").GetString());
        Assert.Equal("LedgerError", group.GetProperty("rejects").GetString());
    }

    // A read model's facts are its members, as the Markdown page lists them
    // (Codex P1 on #1269): each with its binding and its arrows, and each
    // arrow with the states it is taken from, its target or none, its guard,
    // its `with` updates and its checks. The variant names alone told a
    // whole-record read model's reader nothing about what a fact does.
    [Fact]
    public void ReadModel_Members_CarryTheirArrows_AsTheMarkdownRowsDo()
    {
        var json = EmitJson("""
            module Test.Members

            error LedgerError {
              Overdrawn(Attempted: Integer)
            }

            union LedgerEvent {
              Deposited(Amount: Integer)
              Withdrawn(Amount: Integer)
              Audited
            }

            shape Ledger {
              Balance: Integer
              Audits: Integer

              transitions {
                init { Balance: 0, Audits: 0 }

                LedgerEvent {
                  Deposited evt: _ => with { Balance: Balance + evt.Amount }
                  Withdrawn evt: _ => with { Balance: Balance - evt.Amount } when evt.Amount > 0
                    check evt.Amount <= Balance rejects LedgerError.Overdrawn(evt.Amount)
                  Withdrawn: _ => unchanged
                  Audited: _ => with { Audits: Audits + 1 }
                }
              }
            }

            union LockResult {
              Locked
              LockFailed
            }

            union Booking {
              AwaitingLock
              Locked
              Failed

              transitions {
                init AwaitingLock
                Cancel: [AwaitingLock, Locked] => Failed
                LockResult {
                  Locked: AwaitingLock => Locked
                  Locked: _ => unchanged
                  LockFailed: AwaitingLock => Failed
                  LockFailed: _ => unchanged
                }
              }
            }
            """);
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];

        static string Render(JsonElement member) =>
            (member.TryGetProperty("binding", out var binding) ? $"{member.GetProperty("name").GetString()}({binding.GetString()})" : member.GetProperty("name").GetString())
            + ": " + string.Join(" | ", member.GetProperty("arrows").EnumerateArray().Select(arrow =>
                "[" + string.Join(", ", arrow.GetProperty("from").EnumerateArray().Select(from => from.GetString())) + "]"
                + (arrow.TryGetProperty("any", out var any) && any.GetBoolean() ? " any" : "")
                + (arrow.TryGetProperty("to", out var to) ? " => " + to.GetString() : "")
                + (arrow.TryGetProperty("unchanged", out var unchanged) && unchanged.GetBoolean() ? " => unchanged" : "")
                + (arrow.TryGetProperty("with", out var with)
                    ? " with { " + string.Join(", ", with.EnumerateArray().Select(u => $"{u.GetProperty("path").GetString()}: {u.GetProperty("value").GetString()}")) + " }"
                    : "")
                + (arrow.TryGetProperty("when", out var when) ? " when " + when.GetString() : "")
                + (arrow.TryGetProperty("checks", out var checks)
                    ? string.Concat(checks.EnumerateArray().Select(c => $" check {c.GetProperty("condition").GetString()} rejects {c.GetProperty("rejects").GetString()}"))
                    : "")));

        var ledger = module.GetProperty("shapes").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Ledger")
            .GetProperty("transitionGraph").GetProperty("handles")[0];
        Assert.Equal(
            [
                "Deposited(evt): [_] any with { Balance: Balance + evt.Amount }",
                "Withdrawn(evt): [_] any with { Balance: Balance - evt.Amount } when evt.Amount > 0 check evt.Amount <= Balance rejects LedgerError.Overdrawn(evt.Amount)",
                "Withdrawn: [_] any => unchanged",
                "Audited: [_] any with { Audits: Audits + 1 }",
            ],
            ledger.GetProperty("members").EnumerateArray().Select(Render));
        // The variant names stay where 0.26 put them.
        Assert.Equal(["Deposited", "Withdrawn", "Audited"], ledger.GetProperty("facts").EnumerateArray().Select(e => e.GetString()));

        // On a block with states, an arrow lists the states it is taken
        // from: a `_` after `AwaitingLock => …` is taken from the others.
        var booking = module.GetProperty("unions").EnumerateArray().Single(u => u.GetProperty("name").GetString() == "Booking")
            .GetProperty("transitionGraph").GetProperty("handles")[0];
        Assert.Equal(
            [
                "Locked: [AwaitingLock] => Locked",
                "Locked: [Locked, Failed] any => unchanged",
                "LockFailed: [AwaitingLock] => Failed",
                "LockFailed: [Locked, Failed] any => unchanged",
            ],
            booking.GetProperty("members").EnumerateArray().Select(Render));
    }

    [Fact]
    public void ReadModel_Rows_EmitTheVerificationsArray()
    {
        var json = EmitJson("""
            module Test.ProjectionVerify

            union OrderEvent {
              Submitted(Id: Uuid)
            }

            shape Dashboard {
              Count: Integer

              transitions {
                init { Count: 0 }

                OrderEvent {
                  Submitted evt: _ => with { Count: Count + 1 }
                }

                verify "counts submissions" {
                  [ OrderEvent.Submitted { Id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" } ] is { Count: 1 }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var verifications = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("verifications");
        Assert.Equal(1, verifications.GetArrayLength());
        var v = verifications[0];
        Assert.Equal("counts submissions", v.GetProperty("name").GetString());
        var assertions = v.GetProperty("assertions");
        Assert.Equal(1, assertions.GetArrayLength());
        var assertion = assertions[0];
        Assert.Equal("matches", assertion.GetProperty("expected").GetProperty("kind").GetString());
    }

    [Fact]
    public void ReadModel_NoRows_OmitsTheVerificationsArray()
    {
        var json = EmitJson("""
            module Test.NoVerify

            union Evt { A }

            shape State {
              Count: Integer

              transitions {
                init { Count: 0 }

                Evt {
                  A: _ => unchanged
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var graph = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph");
        // A `transitions` block carries `verifications` only when it has rows,
        // so a read model with none carries no empty array.
        Assert.False(graph.TryGetProperty("verifications", out _));
    }

    [Fact]
    public void ReadModel_InitRecord_EmitsItsAssignments()
    {
        // The record a block's `init { ... }` seeds is the read model's first
        // state, which the artifact carries as a projection's `init` did.
        var json = EmitJson("""
            module Test.InitFields

            union Evt { A(Id: Uuid) }

            shape State {
              Count: Integer
              Total: Decimal

              transitions {
                init {
                  Count: 0,
                  Total: 0.00
                }

                Evt {
                  A evt: _ => with { Count: Count + 1 }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var init = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("init");
        Assert.Equal(2, init.GetArrayLength());
        Assert.Equal("Count", init[0].GetProperty("path").GetString());
        Assert.Equal("0", init[0].GetProperty("value").GetString());
        Assert.Equal("Total", init[1].GetProperty("path").GetString());
        Assert.Equal("0.00", init[1].GetProperty("value").GetString());
    }

    // =========================================================================
    // #181 — typed tag parameters
    // =========================================================================

    [Fact]
    public void TagDecl_WithFields_EmitsTypedParameters()
    {
        var json = EmitJson("""
            module Test.TypedTag

            tag Owner {
              Name: String
              Team: String
            }
            """);
        var doc = ParseJson(json);
        var tag = doc.RootElement.GetProperty("modules")[0].GetProperty("tags")[0];
        Assert.Equal("Owner", tag.GetProperty("name").GetString());
        var fields = tag.GetProperty("fields");
        Assert.Equal(2, fields.GetArrayLength());
        Assert.Equal("Name", fields[0].GetProperty("name").GetString());
        Assert.Equal("String", fields[0].GetProperty("type").GetString());
        Assert.Equal("Team", fields[1].GetProperty("name").GetString());
    }

    // =========================================================================
    // TrulicExpressionFormatter — operator precedence preservation
    // The parser discards parentheses; the formatter must reconstruct them
    // from the AST shape to avoid silently changing semantics.
    // =========================================================================

    private static string CheckCondition(string source)
    {
        var json = EmitJson(source);
        var doc = ParseJson(json);
        return doc.RootElement.GetProperty("modules")[0]
            .GetProperty("types")[0]
            .GetProperty("checks")[0]
            .GetProperty("condition").GetString() ?? "";
    }

    [Fact]
    public void Precedence_LowerInsideHigher_LeftChild_Wraps()
    {
        // (value + 1) * 2 must NOT render as `value + 1 * 2`
        var condition = CheckCondition("""
            module Test.Prec1

            type Thing: Integer
              check (value + 1) * 2 > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("(value + 1) * 2 > 0", condition);
    }

    [Fact]
    public void Precedence_LowerInsideHigher_RightChild_Wraps()
    {
        // value * (value + 1) must NOT render as `value * value + 1`
        var condition = CheckCondition("""
            module Test.Prec2

            type Thing: Integer
              check value * (value + 1) > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("value * (value + 1) > 0", condition);
    }

    [Fact]
    public void Precedence_SamePrecedence_RightChild_WrapsForLeftAssociativity()
    {
        // value - (value - 1) must NOT render as `value - value - 1`
        var condition = CheckCondition("""
            module Test.Prec3

            type Thing: Integer
              check value - (value - 1) > 0 rejects InvalidThing("nope")
            """);
        Assert.Equal("value - (value - 1) > 0", condition);
    }

    [Fact]
    public void Precedence_HigherInsideLower_NoParensAdded()
    {
        // `value >= 0 && value <= 10` should stay unparenthesized — the `&&`
        // has lower precedence than the relational operators on both sides.
        var condition = CheckCondition("""
            module Test.Prec4

            type Thing: Integer
              check value >= 0 && value <= 10 rejects InvalidThing("nope")
            """);
        Assert.Equal("value >= 0 && value <= 10", condition);
    }

    [Fact]
    public void Precedence_UnaryOverBinary_WrapsOperand()
    {
        // !(value > 10) must NOT collapse to !value > 10
        var condition = CheckCondition("""
            module Test.Prec5

            type Thing: Integer
              check !(value > 10) rejects InvalidThing("nope")
            """);
        Assert.Equal("!(value > 10)", condition);
    }

    // =========================================================================
    // TrulicExpressionFormatter — string literal escaping
    // =========================================================================

    [Fact]
    public void StringLiteral_WithEmbeddedQuote_IsReEscapedInOutput()
    {
        // The lexer stores the string token value unescaped ("a\"b" becomes
        // the 3-char sequence a " b). The formatter must escape it back
        // before re-wrapping, otherwise the output is unbalanced.
        var json = EmitJson("""
            module Test.StringEscape

            shape Note {
              Msg: String
              example Quoted {
                Msg: "a\"b"
              }
            }
            """);
        var doc = ParseJson(json);
        var example = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0];
        var value = example.GetProperty("assignments")[0].GetProperty("value").GetProperty("text").GetString();
        // Parser unescaped the source `"a\"b"` into the three-character value `a"b`;
        // the formatter must re-escape the inner quote so the output stays
        // valid Trulic source.
        Assert.Equal("\"a\\\"b\"", value);
    }

    [Fact]
    public void StringLiteral_WithEmbeddedBackslash_IsReEscapedInOutput()
    {
        var json = EmitJson("""
            module Test.BackslashEscape

            shape Note {
              Msg: String
              example Slash {
                Msg: "a\\b"
              }
            }
            """);
        var doc = ParseJson(json);
        var value = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("shapes")[0].GetProperty("examples")[0]
            .GetProperty("assignments")[0].GetProperty("value").GetProperty("text").GetString();
        // Source `"a\\b"` → parser value `a\b` → formatter value `"a\\b"`.
        Assert.Equal("\"a\\\\b\"", value);
    }

    // =========================================================================
    // #173 — parameterized variant targets resolve to their constructor name
    // =========================================================================

    [Fact]
    public void Transition_ParameterizedVariantTarget_ResolvesName()
    {
        var json = EmitJson("""
            module Test.ParamVariant

            union Status {
              Active
              Cancelled(Reason: String)
            }

            shape Task {
              Status: Status
              transitions on Status {
                Cancel(reason: String) {
                  Active => Cancelled("abandoned")
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        var graph = shape.GetProperty("transitionGraph");
        var transitions = graph.GetProperty("transitions");
        Assert.Equal(1, transitions.GetArrayLength());
        var transition = transitions[0];
        Assert.Equal("Active", transition.GetProperty("from").GetString());
        Assert.Equal("Cancelled", transition.GetProperty("to").GetString());
    }

    // =========================================================================
    // #172 — rationale raw-text preservation
    // =========================================================================

    [Fact]
    public void Rationale_WithPunctuation_RoundTripsVerbatim()
    {
        // Regression: the previous parser space-joined tokens, producing
        // " , " around commas and spaces before hyphens / colons. The lexer
        // now captures the block body verbatim so punctuation spacing is
        // preserved exactly.
        var json = EmitJson("""
            module Test.RationaleRaw

            rationale {
              Shared aliases used across examples, avoiding repetition —
              end-to-end documentation of data/flow relationships.
            }
            """);
        var doc = ParseJson(json);
        var rationale = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("rationale").GetString();
        Assert.NotNull(rationale);
        Assert.Contains("examples, avoiding repetition", rationale);
        Assert.Contains("end-to-end", rationale);
        Assert.Contains("data/flow", rationale);
        Assert.DoesNotContain(" , ", rationale);
        Assert.DoesNotContain(" - ", rationale);
    }

    [Fact]
    public void Rationale_MultiLine_PreservesCommonDedent()
    {
        // Indented source text should render with its common leading-
        // whitespace prefix stripped (so the rendered rationale is left-
        // justified) but internal relative indentation preserved if any
        // line is deeper than the common prefix.
        var json = EmitJson("""
            module Test.RationaleDedent

            rationale {
              Line one.
              Line two.
            }
            """);
        var doc = ParseJson(json);
        var rationale = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("rationale").GetString();
        Assert.Equal("Line one.\nLine two.", rationale);
    }

    // =========================================================================
    // #163 — shape/entity top-level checks + transition arrow checks
    // =========================================================================

    [Fact]
    public void ShapeInvariant_WithBecause_AppearsInChecksArray()
    {
        var json = EmitJson("""
            module Test.ShapeInvariant

            shape Order {
              Total: Decimal
              check Total >= 0.0 rejects InvalidOrder("negative") because "orders can't be negative"
            }
            """);
        var doc = ParseJson(json);
        var shape = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0];
        Assert.True(shape.TryGetProperty("checks", out var checks));
        Assert.Equal(1, checks.GetArrayLength());
        var check = checks[0];
        Assert.Contains(">= 0.0", check.GetProperty("condition").GetString());
        Assert.Contains("InvalidOrder", check.GetProperty("rejects").GetString());
        Assert.Equal("orders can't be negative", check.GetProperty("because").GetString());
    }

    // =========================================================================
    // #162 — full verification content
    // =========================================================================

    [Fact]
    public void Verifications_EqualityAssertion_EmitsFullContent()
    {
        var json = EmitJson("""
            module Test.VerifyEq

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "positive path" {
                (2) == 4
                (3) == 6
              }
            }
            """);
        var doc = ParseJson(json);
        var assertions = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions");
        Assert.Equal(2, assertions.GetArrayLength());

        var first = assertions[0];
        var firstInputs = first.GetProperty("inputs");
        Assert.Equal(1, firstInputs.GetArrayLength());
        Assert.Equal("2", firstInputs[0].GetProperty("value").GetProperty("text").GetString());
        Assert.False(firstInputs[0].TryGetProperty("path", out _));
        Assert.Equal("compares", first.GetProperty("expected").GetProperty("kind").GetString());
        Assert.Equal("==", first.GetProperty("expected").GetProperty("op").GetString());
        Assert.Equal("4", first.GetProperty("expected").GetProperty("value").GetProperty("text").GetString());
    }

    [Fact]
    public void Verifications_PatternAssertion_EmitsPatternFields()
    {
        // The `is { ... }` shape-match expectation is used across the
        // examples (e.g. `Order.Draft is { Flags.Priority: true }`). Ensure
        // the pattern fields round-trip as `{ path, value }` pairs.
        var json = EmitJson("""
            module Test.VerifyPattern

            shape State {
              Count: Integer
              Name: String

              example Zero {
                Count: 0
                Name: ""
              }
            }

            pure Identity(s: State): State
            {
              return s

              verify "is match" {
                (State.Zero) is { Count: 0, Name: "" }
              }
            }
            """);
        var doc = ParseJson(json);
        var expected = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");
        Assert.Equal("matches", expected.GetProperty("kind").GetString());
        var fields = expected.GetProperty("items");
        Assert.Equal(2, fields.GetArrayLength());
        Assert.Equal("field", fields[0].GetProperty("kind").GetString());
        Assert.Equal("Count", fields[0].GetProperty("path").GetString());
        Assert.Equal("0", fields[0].GetProperty("value").GetProperty("text").GetString());
        Assert.Equal("Name", fields[1].GetProperty("path").GetString());
    }

    [Fact]
    public void Verifications_PatternAssertion_EmitsPredicateItems()
    {
        // A Boolean predicate inside `is { ... }` round-trips as a single
        // `{ predicate }` object, mixing freely with `{ path, value }` items.
        var json = EmitJson("""
            module Test.VerifyPredicate

            shape State {
              Count: Integer

              example Zero {
                Count: 0
              }
            }

            pure Identity(s: State): State
            {
              return s

              verify "is match" {
                (State.Zero) is { Count >= 0, Count: 0 }
              }
            }
            """);
        var doc = ParseJson(json);
        var fields = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected")
            .GetProperty("items");
        Assert.Equal(2, fields.GetArrayLength());
        Assert.Equal("predicate", fields[0].GetProperty("kind").GetString());
        Assert.Equal("Count >= 0", fields[0].GetProperty("condition").GetProperty("text").GetString());
        Assert.False(fields[0].TryGetProperty("path", out _));
        Assert.Equal("Count", fields[1].GetProperty("path").GetString());
    }

    [Fact]
    public void Verifications_RejectsAssertion_EmitsRejectsValue()
    {
        var json = EmitJson("""
            module Test.VerifyRejects

            error BadInput {
              Invalid(Reason: String)
            }

            pure Check(n: Integer): Integer
              rejects BadInput
            {
              return n

              verify "rejects path" {
                (-1) rejects BadInput.Invalid("negative")
              }
            }
            """);
        var doc = ParseJson(json);
        var expected = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");
        Assert.Equal("rejects", expected.GetProperty("kind").GetString());
        Assert.Contains("BadInput.Invalid", expected.GetProperty("value").GetProperty("text").GetString());
    }

    [Fact]
    public void Verifications_NoBlocks_EmitsEmptyArray()
    {
        // Covers the function-without-verify branch in the XML doc emitter
        // and the JSON path that skips the verifications loop body.
        var json = EmitJson("""
            module Test.NoVerify

            pure Plain(n: Integer): Integer {
              return n
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("verifications", out var verifications));
        Assert.Equal(0, verifications.GetArrayLength());
    }

    // =========================================================================
    // Verify expectation sidecars — emits / taggedWith
    // Regression coverage for the `expected.kind` primary + sidecar design:
    // compound forms like `== value emits [...]` and `is value tagged with
    // @Tag` must surface both halves in the JSON artifact instead of
    // dropping the sidecar.
    // =========================================================================

    [Fact]
    public void Verifications_EmitsSidecar_IsPreservedAlongsideEqualityKind()
    {
        // `== value emits [...]` sets both EqualityValue and EmitsValues on
        // the same VerifyExpectation. The emitter must pick equality as
        // the primary `kind` and still emit the `emits` sidecar so consumers
        // see the event list the verify block declares.
        var json = EmitJson("""
            module Test.EmitsSidecar

            union Evt {
              Ticked(Count: Integer)
            }

            shape State {
              Count: Integer
              example Zero {
                Count: 0
              }
            }

            contextual Tick(state: State): State
            {
              return state

              verify "emits" {
                (State.Zero)
                  == State.Zero with { Count: 1 }
                  emits [Evt.Ticked(1)]
              }
            }
            """);
        var doc = ParseJson(json);

        var expectation = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");

        Assert.Equal("compares", expectation.GetProperty("kind").GetString());
        Assert.False(expectation.TryGetProperty("spelledIs", out _));
        Assert.True(expectation.TryGetProperty("emits", out var emits),
            "expected equality assertion to carry an `emits` sidecar for `== x emits [...]`");
        Assert.Equal(1, emits.GetArrayLength());
        Assert.Contains("Ticked", emits[0].GetString());
    }

    [Fact]
    public void Verifications_TaggedWithSidecar_AppearsOnIsValueTaggedForm()
    {
        // `is value tagged [@Tag]` parses as EqualityValue + TaggedWith.
        // The sidecar must round-trip even though the primary kind is
        // equality. Uses the shared TagApplication formatter so a plain tag
        // serializes as `@Name`.
        var json = EmitJson("""
            module Test.TaggedSidecar

            tag Owner propagates

            shape Doc {
              Body: String
              example Sample {
                Body: "hi"
              }
            }

            pure Classify(d: Doc): Doc
            {
              return d

              verify "tag propagates" {
                (Doc.Sample) is Doc.Sample tagged [@Owner]
              }
            }
            """);
        var doc = ParseJson(json);
        var expectation = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");

        Assert.Equal("compares", expectation.GetProperty("kind").GetString());
        Assert.True(expectation.GetProperty("spelledIs").GetBoolean());
        Assert.True(expectation.TryGetProperty("tagged", out var tagged));
        var taggedWith = tagged.GetProperty("tags");
        Assert.Equal(1, taggedWith.GetArrayLength());
        Assert.Equal("@Owner", taggedWith[0].GetString());
        // Positive `tagged [...]` keeps the artifact unchanged: no notTagged key.
        Assert.False(tagged.TryGetProperty("not", out _));
    }

    [Fact]
    public void Function_ReturnTags_EmittedInArtifact()
    {
        var json = EmitJson("""
            module Test.ReturnTags

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED"
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];

        Assert.True(func.TryGetProperty("returnTags", out var returnTags));
        Assert.Equal(1, returnTags.GetArrayLength());
        Assert.Equal("Public", returnTags[0].GetProperty("name").GetString());
        Assert.Equal("@Public", returnTags[0].GetProperty("text").GetString());
    }

    [Fact]
    public void Function_NoReturnTags_OmitsReturnTagsKey()
    {
        var json = EmitJson("""
            module Test.NoReturnTags

            pure Identity(x: String): String
            {
              return x
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];

        Assert.False(func.TryGetProperty("returnTags", out _));
    }

    [Fact]
    public void TagGovernance_ReturnTagApplicationSite_Appears()
    {
        var json = EmitJson("""
            module Test.GovReturn

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED"
            }
            """);
        var doc = ParseJson(json);
        var governance = doc.RootElement.GetProperty("tagGovernance");

        JsonElement? publicEntry = null;
        for (var i = 0; i < governance.GetArrayLength(); i++)
        {
            if (governance[i].GetProperty("name").GetString() == "Public")
                publicEntry = governance[i];
        }
        Assert.NotNull(publicEntry);

        var sites = publicEntry.Value.GetProperty("appliedTo");
        var foundReturnSite = false;
        for (var i = 0; i < sites.GetArrayLength(); i++)
        {
            if (sites[i].GetProperty("target").GetString() == "return" &&
                sites[i].GetProperty("owner").GetString() == "Anonymize")
                foundReturnSite = true;
        }
        Assert.True(foundReturnSite, "expected a 'return' application site owned by 'Anonymize'");
    }

    [Fact]
    public void TagGovernance_VariantFieldSite_HasVariantFieldKind()
    {
        var json = EmitJson("""
            module Test.GovVariant

            tag PII propagates

            union AuditEvent {
              UserSeen(OrderId: String, @PII Email: String)
            }
            """);
        var doc = ParseJson(json);
        var governance = doc.RootElement.GetProperty("tagGovernance");

        JsonElement? piiEntry = null;
        for (var i = 0; i < governance.GetArrayLength(); i++)
        {
            if (governance[i].GetProperty("name").GetString() == "PII")
                piiEntry = governance[i];
        }
        Assert.NotNull(piiEntry);

        var sites = piiEntry.Value.GetProperty("appliedTo");
        var foundVariantFieldSite = false;
        for (var i = 0; i < sites.GetArrayLength(); i++)
        {
            // Variant fields get their own target kind (distinct from shape/
            // entity `field` sites) with the field located as Variant.Field.
            if (sites[i].GetProperty("target").GetString() == "variantField" &&
                sites[i].GetProperty("owner").GetString() == "AuditEvent" &&
                sites[i].GetProperty("field").GetString() == "UserSeen.Email")
                foundVariantFieldSite = true;
        }
        Assert.True(foundVariantFieldSite, "expected a 'variantField' application site for AuditEvent UserSeen.Email");
    }

    [Fact]
    public void Verifications_NotTaggedExpectation_EmitsNotTaggedFlag()
    {
        // `is value not tagged [@Tag]` asserts the absence of a tag. The JSON
        // artifact must distinguish it from the positive form or consumers
        // would read a declassification assertion as a propagation assertion.
        var json = EmitJson("""
            module Test.NotTagged

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED"

              verify "Declassification" {
                ("sensitive") is "REDACTED" not tagged [@PII]
              }
            }
            """);
        var doc = ParseJson(json);
        var expectation = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected");

        Assert.True(expectation.TryGetProperty("tagged", out var tagged));
        var taggedWith = tagged.GetProperty("tags");
        Assert.Equal(1, taggedWith.GetArrayLength());
        Assert.Equal("@PII", taggedWith[0].GetString());
        Assert.True(tagged.GetProperty("not").GetBoolean());
    }

    [Fact]
    public void Verifications_TaggedWithSidecar_PreservesTagArguments()
    {
        // `@Owner(Team: "Platform")` on a verify-tagged expectation must
        // round-trip with the argument list
        // intact. The shared TrulicExpressionFormatter.FormatTag helper
        // renders the full `@Name(Field: value, ...)` form.
        var json = EmitJson("""
            module Test.TaggedArgs

            tag Owner {
              Team: String
            }

            shape Doc {
              Body: String
              example Sample {
                Body: "hi"
              }
            }

            pure Classify(d: Doc): Doc
            {
              return d

              verify "parameterized tag" {
                (Doc.Sample) is Doc.Sample tagged [@Owner(Team: "Platform")]
              }
            }
            """);
        var doc = ParseJson(json);
        var taggedWith = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("verifications")[0]
            .GetProperty("assertions")[0]
            .GetProperty("expected")
            .GetProperty("tagged")
            .GetProperty("tags");

        Assert.Equal(1, taggedWith.GetArrayLength());
        // Full `@Name(arg)` rendering — args must not be dropped.
        Assert.Equal("@Owner(Team: \"Platform\")", taggedWith[0].GetString());
    }

    // =========================================================================
    // Rationale lexing — comments between `rationale` and `{` must be skipped
    // so users can annotate the block in-source.
    // =========================================================================

    [Fact]
    public void Rationale_WithInterveningBlockComment_StillParses()
    {
        // The main lexer treats `/* */` as whitespace. The rationale
        // pre-`{` scan must do the same so `rationale /* note */ { ... }`
        // still reaches the raw-text capture instead of falling back to
        // normal tokenization.
        var json = EmitJson("""
            module Test.RationaleComment

            rationale /* aside */ {
              Body text with punctuation.
            }
            """);
        var doc = ParseJson(json);
        var rationale = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("rationale").GetString();
        Assert.Equal("Body text with punctuation.", rationale);
    }

    [Fact]
    public void Rationale_WithInterveningLineComment_StillParses()
    {
        var json = EmitJson("""
            module Test.RationaleLineComment

            rationale
              // explanatory aside
              {
                Body text.
              }
            """);
        var doc = ParseJson(json);
        var rationale = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("rationale").GetString();
        Assert.Equal("Body text.", rationale);
    }

    // =========================================================================
    // XML escaping in C# remarks — regression for doc comments that contain
    // characters XML treats as markup (`<`, `>`, `&`).
    // =========================================================================

    [Fact]
    public void XmlSummary_EscapesAngleBracketsAndAmpersandsInDocText()
    {
        // Covers the EmitFunctionXmlDoc summary-escape path. The doc text
        // carries `List<T>` which, if emitted verbatim, would break the
        // host C# compile. After escaping, the host XML parser accepts the
        // output.
        const string source = """
            module Test.XmlEscape

            /// Returns a List<T> of all even numbers &amp; shared state.
            pure Evens(xs: List<Integer>): List<Integer>
            {
              return xs

              verify "empty" { (List.Empty) == List.Empty }
            }
            """;

        var module = TrulicParser.Parse(source);
        // Use CommonEmitter directly so we test the XML-doc path without
        // depending on the full C# code-gen pipeline.
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var xml = Trulic.Compiler.CodeGen.CommonEmitter.EmitFunctionXmlDoc(
            func.Doc, indent: "    ");

        Assert.DoesNotContain("List<T>", xml);
        Assert.Contains("List&lt;T&gt;", xml);
        // `&amp;` is already an escape sequence in the source, but it still
        // contains a `&` that must re-escape to `&amp;amp;` in the output
        // (XML escaping is not idempotent on purpose — we always escape).
        Assert.Contains("&amp;amp;", xml);
    }

    // =========================================================================
    // Cross-module graph — issue #166
    // =========================================================================

    [Fact]
    public void Imports_EmittedPerModule_WithAliasAndSymbols()
    {
        var json = EmitJson("""
            module Examples.Core
            import Examples.Shared
            import Other.Utils as U
            import Foo.Bar { Alpha, Beta }
            """);
        var doc = ParseJson(json);
        var imports = doc.RootElement.GetProperty("modules")[0].GetProperty("imports");

        Assert.Equal(3, imports.GetArrayLength());

        Assert.Equal("Examples.Shared", imports[0].GetProperty("module").GetString());
        Assert.False(imports[0].TryGetProperty("alias", out _));
        Assert.False(imports[0].TryGetProperty("symbols", out _));

        Assert.Equal("Other.Utils", imports[1].GetProperty("module").GetString());
        Assert.Equal("U", imports[1].GetProperty("alias").GetString());

        Assert.Equal("Foo.Bar", imports[2].GetProperty("module").GetString());
        var symbols = imports[2].GetProperty("symbols");
        Assert.Equal(2, symbols.GetArrayLength());
        Assert.Equal("Alpha", symbols[0].GetString());
        Assert.Equal("Beta", symbols[1].GetString());
    }

    [Fact]
    public void Imports_EmptyArray_WhenModuleHasNoImports()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        var imports = doc.RootElement.GetProperty("modules")[0].GetProperty("imports");
        Assert.Equal(0, imports.GetArrayLength());
    }

    [Fact]
    public void ReferenceIndex_EmittedAsTopLevelArray_EvenWhenEmpty()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(0, index.GetArrayLength());
    }

    [Fact]
    public void ReferenceIndex_ResolvesCrossModuleTypeReferences()
    {
        // Two-module chain: Core references a type defined in Shared.
        // The index should surface one edge:
        // Shared.Tier → referenced by Core.
        var json = EmitJson(
            """
            module Demo.Shared
            union Tier {
              Free
              Pro
            }
            """,
            """
            module Demo.Core
            import Demo.Shared

            shape Customer {
              Level: Tier
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var edge = index[0];
        Assert.Equal("Demo.Shared", edge.GetProperty("module").GetString());
        Assert.Equal("Tier", edge.GetProperty("name").GetString());
        var referrers = edge.GetProperty("referencedBy");
        Assert.Equal(1, referrers.GetArrayLength());
        Assert.Equal("Demo.Core", referrers[0].GetString());
    }

    [Fact]
    public void ReferenceIndex_ResolvesTheUnionAReadModelHandles()
    {
        // A read model's `handles` group names the event union it folds
        // (#744). That is the reference a retired `projection` carried, so
        // the shape that folds another module's events is its referrer.
        var json = EmitJson(
            """
            module Demo.Events
            union OrderEvent {
              Placed(Amount: Integer)
            }
            """,
            """
            module Demo.Views
            import Demo.Events

            shape Dashboard {
              Total: Integer
              transitions {
                init { Total: 0 }
                OrderEvent {
                  Placed evt: _ => with { Total: Total + evt.Amount }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var edge = index[0];
        Assert.Equal("Demo.Events", edge.GetProperty("module").GetString());
        Assert.Equal("OrderEvent", edge.GetProperty("name").GetString());
        Assert.Equal("Demo.Views", edge.GetProperty("referencedBy")[0].GetString());
    }

    [Fact]
    public void ReferenceIndex_FollowsEveryRejectsChannel_AndAnAliasCheckThatNamesADeclaredMember()
    {
        // A second channel of a `rejects` clause and a check that rejects with
        // another module's error member are references to that error (#751).
        var json = EmitJson(
            """
            module Demo.Errors
            error MathError {
              Negative
            }
            error LookupError {
              Missing
            }
            """,
            """
            module Demo.Money
            import Demo.Errors

            type Money: Decimal
              check value >= 0.0 rejects MathError.Negative
            """,
            """
            module Demo.Find
            import Demo.Errors

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Find(i: Integer): Integer
              rejects WireId.OutOfRange | LookupError
            {
              let w: WireId = i
              return w.Value

              verify "finds" {
                (1) == 1
              }
            }
            """);
        var doc = ParseJson(json);
        var edges = doc.RootElement.GetProperty("referenceIndex").EnumerateArray()
            .Select(e => $"{e.GetProperty("module").GetString()}.{e.GetProperty("name").GetString()} <- "
                + string.Join(",", e.GetProperty("referencedBy").EnumerateArray().Select(r => r.GetString())))
            .ToList();
        Assert.Equal(
            ["Demo.Errors.LookupError <- Demo.Find", "Demo.Errors.MathError <- Demo.Money"],
            edges);
    }

    [Fact]
    public void ReferenceIndex_IntraModuleReferences_NotSurfaced()
    {
        // A field referencing a type defined in the same module is not a
        // cross-module edge and should not appear in the index — the
        // feature's whole point is navigating *between* modules.
        var json = EmitJson("""
            module Demo.Solo

            union Tier {
              Free
              Pro
            }

            shape Customer {
              Level: Tier
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(0, index.GetArrayLength());
    }

    [Fact]
    public void ReferenceIndex_EdgesDoNotDependOnModuleOrder()
    {
        // Regression: `SemanticAnalyzer.Analyze` returns only the first
        // module's symbol table, so a reference-index implementation
        // that relied on `result.SymbolTable` would silently drop every
        // edge whose defining module is not transitively imported by
        // the first module in input order. Here Demo.Alpha (first) is a
        // leaf with no imports — the *only* cross-module edges in the
        // repo live downstream of it (Gamma → Beta). If ordering leaks
        // into the graph, those edges disappear.
        var json = EmitJson(
            """
            module Demo.Alpha
            shape Root {
              Value: Integer
            }
            """,
            """
            module Demo.Beta
            union Tier { Free }
            """,
            """
            module Demo.Gamma
            import Demo.Beta
            shape Customer {
              Level: Tier
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var edge = index[0];
        Assert.Equal("Demo.Beta", edge.GetProperty("module").GetString());
        Assert.Equal("Tier", edge.GetProperty("name").GetString());
        Assert.Equal("Demo.Gamma", edge.GetProperty("referencedBy")[0].GetString());
    }

    [Fact]
    public void ReferenceIndex_ResolvesTraitsViaImplementBlocks()
    {
        // `implement Trait { ... }` blocks name the trait as a bare
        // identifier that isn't captured by a TypeRef, so the graph
        // needs its own path to collect them. Regression test for the
        // case where a shape satisfies a cross-module trait only via
        // the long-form implement block.
        var json = EmitJson(
            """
            module Demo.Shared
            trait Taxable {
              Total: Decimal
            }
            """,
            """
            module Demo.Core
            import Demo.Shared
            shape Order {
              Amount: Decimal
              implement Taxable {
                Total = Amount
              }
            }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var edge = index[0];
        Assert.Equal("Demo.Shared", edge.GetProperty("module").GetString());
        Assert.Equal("Taxable", edge.GetProperty("name").GetString());
        Assert.Equal("Demo.Core", edge.GetProperty("referencedBy")[0].GetString());
    }

    [Fact]
    public void ReferenceIndex_DeduplicatesAndSortsReferrers()
    {
        // If one module refers to the same imported type from multiple
        // declarations, it should appear in `referencedBy` only once.
        // Across modules, the referrer list must be sorted so the
        // artifact is byte-stable for the committed docs.
        var json = EmitJson(
            """
            module Demo.Shared
            union Tier {
              Free
            }
            """,
            """
            module Demo.Zeta
            import Demo.Shared
            shape A { Lvl: Tier }
            shape B { Lvl: Tier }
            """,
            """
            module Demo.Alpha
            import Demo.Shared
            shape C { Lvl: Tier }
            """);
        var doc = ParseJson(json);
        var index = doc.RootElement.GetProperty("referenceIndex");
        Assert.Equal(1, index.GetArrayLength());

        var referrers = index[0].GetProperty("referencedBy");
        Assert.Equal(2, referrers.GetArrayLength());
        // Ordinal-sorted: Alpha before Zeta, each module appearing once
        // even though Zeta references Tier twice.
        Assert.Equal("Demo.Alpha", referrers[0].GetString());
        Assert.Equal("Demo.Zeta", referrers[1].GetString());
    }

    // =========================================================================
    // Requirements + Tag Governance — issue #167
    // =========================================================================

    [Fact]
    public void Requirements_EmittedAsEmptyArray_WhenNoFulfils()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        Assert.Equal(0, doc.RootElement.GetProperty("requirements").GetArrayLength());
    }

    [Fact]
    public void TagGovernance_EmittedAsEmptyArray_WhenNoTags()
    {
        var json = EmitJson("module Test.Empty");
        var doc = ParseJson(json);
        Assert.Equal(0, doc.RootElement.GetProperty("tagGovernance").GetArrayLength());
    }

    [Fact]
    public void Requirements_AggregatesFulfilsFromForallClaims()
    {
        // REQ-501 is fulfilled by a forall claim on a function in module A
        // and by another on a function in module B. Both surface in
        // requirements[] as `verification` anchors that name the block,
        // the kind a `verify` block without `forall` already uses (#922).
        var json = EmitJson(
            """
            module Demo.A

            pure Encode(data: Integer): Integer
            {
              return data

              verify "roundtrip" fulfills("REQ-501") forall (raw: Integer) {
                (raw) == raw
              }
            }
            """,
            """
            module Demo.B

            pure Decode(data: Integer): Integer
            {
              return data

              verify "inverse" fulfills("REQ-501") forall (raw: Integer) {
                (raw) == raw
              }
            }
            """);
        var doc = ParseJson(json);
        var reqs = doc.RootElement.GetProperty("requirements");
        Assert.Equal(1, reqs.GetArrayLength());

        var req = reqs[0];
        Assert.Equal("REQ-501", req.GetProperty("id").GetString());
        var sites = req.GetProperty("fulfilledBy");
        Assert.Equal(2, sites.GetArrayLength());

        Assert.Equal("Demo.A", sites[0].GetProperty("module").GetString());
        Assert.Equal("verification", sites[0].GetProperty("kind").GetString());
        Assert.Equal("Encode", sites[0].GetProperty("function").GetString());
        Assert.Equal("roundtrip", sites[0].GetProperty("verification").GetString());

        Assert.Equal("Demo.B", sites[1].GetProperty("module").GetString());
        Assert.Equal("verification", sites[1].GetProperty("kind").GetString());
        Assert.Equal("Decode", sites[1].GetProperty("function").GetString());
        Assert.Equal("inverse", sites[1].GetProperty("verification").GetString());
    }

    [Fact]
    public void Requirements_NameATypeAliasOwnerAndTheBlockOutcome()
    {
        // A type alias's verify block links a requirement as a verification
        // anchor that names the alias in `typeAlias`, and only there. Its
        // `status` is the block's own outcome, absent when the build ran
        // no claims.
        var module = TrulicParser.Parse("""
            module Demo.Alias

            error PositiveError { NotPositive }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "bounds" fulfills("REQ-9") {
                (1) == 1
              }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var block = module.Declarations.OfType<TypeAliasDeclarationSyntax>().Single().VerifyBlocks.Single();
        var key = DocVerificationStatus.KeyFor(CheckOwners.CheckTarget("Demo.Alias", "Positive"),
            DocVerificationStatus.Verify, block.Location.Line, block.Location.Column);

        using (var plain = ParseJson(DocRender.Json([module], result)))
        {
            var site = Assert.Single(plain.RootElement.GetProperty("requirements")[0].GetProperty("fulfilledBy").EnumerateArray());
            Assert.Equal("verification", site.GetProperty("kind").GetString());
            Assert.Equal("bounds", site.GetProperty("verification").GetString());
            Assert.Equal("Positive", site.GetProperty("typeAlias").GetString());
            Assert.False(site.TryGetProperty("function", out _));
            Assert.False(site.TryGetProperty("shape", out _));
            Assert.Equal("notRun", site.GetProperty("result").GetProperty("kind").GetString());
        }

        using var doc = ParseJson(DocRender.Json([module], result,
            claims: DocRender.Claims(new Dictionary<string, ClaimResult> { [key] = new ClaimResult.Verified() })));
        var anchor = doc.RootElement.GetProperty("requirements")[0].GetProperty("fulfilledBy")[0];
        Assert.Equal("verified", anchor.GetProperty("result").GetProperty("kind").GetString());
    }

    [Fact]
    public void Requirements_AggregatesFulfilsAcrossModulesAndKinds()
    {
        // REQ-7 is fulfilled by a function and its verify block in module
        // A, and by a transition arrow, a transitions-block verify and a
        // read model's row block in module B (a projection's verify until
        // #744 retired it, D5). The view surfaces one entry that
        // lists every site, sorted by (module, kind, owner).
        var json = EmitJson(
            """
            module Demo.A

            pure Double(n: Integer): Integer
              fulfills("REQ-7")
            {
              return n + n

              verify "Basic" fulfills("REQ-7") {
                (2) == 4
              }
            }
            """,
            """
            module Demo.B

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active fulfills("REQ-7")
                }

                verify "activates" fulfills("REQ-7") {
                  Activate(Order.Draft) == Order.Draft with { Status: Status.Active }
                }
              }
            }

            union OrderEvent {
              Placed(Id: Integer)
            }

            shape Count {
              Total: Integer

              transitions {
                init {
                  Total: 0
                }

                OrderEvent {
                  Placed evt: _ => with { Total: Total + 1 }
                }

                verify "counts" fulfills("REQ-7") {
                  [OrderEvent.Placed { Id: 1 }] is { Total: 1 }
                }
              }
            }
            """);
        var doc = ParseJson(json);
        var reqs = doc.RootElement.GetProperty("requirements");
        Assert.Equal(1, reqs.GetArrayLength());

        var req = reqs[0];
        Assert.Equal("REQ-7", req.GetProperty("id").GetString());
        var sites = req.GetProperty("fulfilledBy");
        Assert.Equal(5, sites.GetArrayLength());

        Assert.Equal("Demo.A", sites[0].GetProperty("module").GetString());
        Assert.Equal("function", sites[0].GetProperty("kind").GetString());
        Assert.Equal("Double", sites[0].GetProperty("function").GetString());

        Assert.Equal("Demo.A", sites[1].GetProperty("module").GetString());
        Assert.Equal("verification", sites[1].GetProperty("kind").GetString());
        Assert.Equal("Double", sites[1].GetProperty("function").GetString());
        Assert.Equal("Basic", sites[1].GetProperty("verification").GetString());

        Assert.Equal("Demo.B", sites[2].GetProperty("module").GetString());
        Assert.Equal("transition", sites[2].GetProperty("kind").GetString());
        Assert.Equal("Order", sites[2].GetProperty("shape").GetString());
        Assert.Equal("Activate: Draft -> Active", sites[2].GetProperty("transition").GetString());

        // The two owner-less verifications sort by block name; each names
        // exactly one owner.
        Assert.Equal("Demo.B", sites[3].GetProperty("module").GetString());
        Assert.Equal("verification", sites[3].GetProperty("kind").GetString());
        Assert.Equal("activates", sites[3].GetProperty("verification").GetString());
        Assert.Equal("Order", sites[3].GetProperty("shape").GetString());
        Assert.False(sites[3].TryGetProperty("function", out _));
        Assert.False(sites[3].TryGetProperty("projection", out _));

        Assert.Equal("Demo.B", sites[4].GetProperty("module").GetString());
        Assert.Equal("verification", sites[4].GetProperty("kind").GetString());
        Assert.Equal("counts", sites[4].GetProperty("verification").GetString());
        Assert.Equal("Count", sites[4].GetProperty("shape").GetString());
        Assert.False(sites[4].TryGetProperty("function", out _));
        Assert.False(sites[4].TryGetProperty("projection", out _));
    }

    [Fact]
    public void VerifyHeaderFulfills_AppearsOnEveryVerificationSite()
    {
        var json = EmitJson("""
            module Test.VerifyFulfills

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate {
                  Draft => Active
                }

                verify "activates" fulfills("JIRA-42") {
                  Activate(Order.Draft) == Order.Draft with { Status: Status.Active }
                }
              }
            }

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "Basic" fulfills("SPEC-104-B", "GH-123") {
                (2) == 4
              }
            }

            union OrderEvent {
              Placed(Id: Integer)
            }

            shape Count {
              Total: Integer

              transitions {
                init {
                  Total: 0
                }

                OrderEvent {
                  Placed evt: _ => with { Total: Total + 1 }
                }

                verify "counts" fulfills("REQ-9") {
                  [OrderEvent.Placed { Id: 1 }] is { Total: 1 }
                }
              }
            }
            """);
        var module = ParseJson(json).RootElement.GetProperty("modules")[0];

        var function = module.GetProperty("functions")[0].GetProperty("verifications")[0];
        Assert.Equal(["SPEC-104-B", "GH-123"], function.GetProperty("fulfills").EnumerateArray().Select(e => e.GetString()));

        var shape = module.GetProperty("shapes")[0].GetProperty("transitionGraph").GetProperty("verifications")[0];
        Assert.Equal(["JIRA-42"], shape.GetProperty("fulfills").EnumerateArray().Select(e => e.GetString()));

        // A read model's row block (a projection's verify until #744, D5).
        var readModel = module.GetProperty("shapes")[1].GetProperty("transitionGraph").GetProperty("verifications")[0];
        Assert.Equal(["REQ-9"], readModel.GetProperty("fulfills").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void TagGovernance_RecordsDeclarationApplicationAndPropagation()
    {
        // A propagating tag declared in one module, applied to a field
        // in another module, and flowing through a function parameter
        // in a third should be fully represented: the declaration
        // captured with its `propagates` flag, the field application
        // captured with target=field, and the function captured in
        // propagatesThrough.
        var json = EmitJson(
            """
            module Demo.Gov

            tag PII propagates
            """,
            """
            module Demo.Shapes

            shape Customer {
              @PII
              Name: String
            }
            """,
            """
            module Demo.Fns

            pure Scrub(x: @PII String): String {
              return x
            }
            """);
        var doc = ParseJson(json);
        var tags = doc.RootElement.GetProperty("tagGovernance");
        Assert.Equal(1, tags.GetArrayLength());

        var tag = tags[0];
        Assert.Equal("PII", tag.GetProperty("name").GetString());

        var decls = tag.GetProperty("declaredIn");
        Assert.Equal(1, decls.GetArrayLength());
        Assert.Equal("Demo.Gov", decls[0].GetProperty("module").GetString());
        Assert.True(decls[0].GetProperty("propagates").GetBoolean());

        var applied = tag.GetProperty("appliedTo");
        // Field application + param application = 2 sites.
        Assert.Equal(2, applied.GetArrayLength());
        // Ordinally sorted: Demo.Fns (param) before Demo.Shapes (field).
        Assert.Equal("Demo.Fns", applied[0].GetProperty("module").GetString());
        Assert.Equal("param", applied[0].GetProperty("target").GetString());
        Assert.Equal("Scrub", applied[0].GetProperty("owner").GetString());
        Assert.Equal("x", applied[0].GetProperty("field").GetString());

        Assert.Equal("Demo.Shapes", applied[1].GetProperty("module").GetString());
        Assert.Equal("field", applied[1].GetProperty("target").GetString());
        Assert.Equal("Customer", applied[1].GetProperty("owner").GetString());
        Assert.Equal("Name", applied[1].GetProperty("field").GetString());

        var propagates = tag.GetProperty("propagatesThrough");
        Assert.Equal(1, propagates.GetArrayLength());
        Assert.Equal("Demo.Fns.Scrub", propagates[0].GetString());
    }

    [Fact]
    public void TagGovernance_ReportsTheDeclaredModifiers()
    {
        using var doc = ParseJson(EmitJson("""
            module Demo.Gov
            tag Secret
            tag Vault redacts
            tag Owner propagates
            tag Pin propagates redacts
            """));
        static (bool, bool) Flags(JsonElement tag) =>
            (tag.GetProperty("propagates").GetBoolean(), tag.GetProperty("redacts").GetBoolean());
        var tags = doc.RootElement.GetProperty("modules")[0].GetProperty("tags").EnumerateArray()
            .ToDictionary(t => t.GetProperty("name").GetString()!, Flags);
        Assert.Equal(new Dictionary<string, (bool, bool)>
        {
            ["Secret"] = (false, false), ["Vault"] = (false, true),
            ["Owner"] = (true, false), ["Pin"] = (true, true),
        }, tags);
        Assert.Equal(tags, doc.RootElement.GetProperty("tagGovernance").EnumerateArray()
            .ToDictionary(t => t.GetProperty("name").GetString()!, t => Flags(Assert.Single(t.GetProperty("declaredIn").EnumerateArray()))));
    }

    // =========================================================================
    // #200 / #303 / #922 — forall claims surface in the artifact
    // =========================================================================

    [Fact]
    public void Function_WithForallClaims_EmitsForallClaimsArrayWithBindingsAndAssertions()
    {
        var json = EmitJson("""
            module Test.ForallClaims

            pure ApplyDiscount(item: Decimal, rate: Decimal): Decimal
            {
              return item * (1.0 - rate)

              verify "zero rate is identity" forall (item) {
                (item, 0.0) == item
              }
              verify "discount never exceeds the input" forall (item, rate) where rate >= 0.0 {
                (item, rate) <= item
              }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("forallClaims", out var proofs));
        Assert.Equal(2, proofs.GetArrayLength());

        var identity = proofs[0];
        Assert.Equal("zero rate is identity", identity.GetProperty("name").GetString());
        var bindings = identity.GetProperty("bindings");
        Assert.Equal(1, bindings.GetArrayLength());
        Assert.Equal("item", bindings[0].GetProperty("name").GetString());
        // Bindings that inherit the enclosing parameter's type omit `type`.
        Assert.False(bindings[0].TryGetProperty("type", out _));
        // The first proof has no `where` clause, so the field is absent.
        Assert.False(identity.TryGetProperty("where", out _));
        var firstAssertion = identity.GetProperty("assertions")[0];
        Assert.Equal("compares", firstAssertion.GetProperty("expected").GetProperty("kind").GetString());
        Assert.Equal("item", firstAssertion.GetProperty("expected").GetProperty("value").GetProperty("text").GetString());
        // Default `==` operator is omitted so artifacts stay byte-identical
        // for verify-only callers.
        Assert.Equal("==", firstAssertion.GetProperty("expected").GetProperty("op").GetString());

        var bounded = proofs[1];
        Assert.Equal("discount never exceeds the input", bounded.GetProperty("name").GetString());
        Assert.Equal(2, bounded.GetProperty("bindings").GetArrayLength());
        Assert.Contains(">= 0.0", bounded.GetProperty("where").GetString());
        var boundedExpected = bounded.GetProperty("assertions")[0].GetProperty("expected");
        Assert.Equal("compares", boundedExpected.GetProperty("kind").GetString());
        // Ordering operators on forall rows surface via `comparisonOp`.
        Assert.Equal("<=", boundedExpected.GetProperty("op").GetString());
        Assert.Equal("item", boundedExpected.GetProperty("value").GetProperty("text").GetString());
    }

    [Fact]
    public void Function_WithAnOrderingForallClaim_SurfacesTheComparisonOperator()
    {
        var json = EmitJson("""
            module Test.OrderingClaim

            pure Square(n: Integer): Integer
            {
              return n * n

              verify "always non-negative" forall (n) {
                (n) >= 0
              }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.True(func.TryGetProperty("forallClaims", out var conjectures));
        Assert.Equal(1, conjectures.GetArrayLength());

        var c = conjectures[0];
        Assert.Equal("always non-negative", c.GetProperty("name").GetString());
        var expected = c.GetProperty("assertions")[0].GetProperty("expected");
        Assert.Equal(">=", expected.GetProperty("op").GetString());
        Assert.Equal("0", expected.GetProperty("value").GetProperty("text").GetString());
    }

    [Fact]
    public void Function_WithoutForallClaims_OmitsTheArray()
    {
        // Existing verify-only functions must not gain new fields — the
        // 0.6 byte-stable contract guarantees additive optional fields
        // appear only when the source uses them.
        var json = EmitJson("""
            module Test.PlainVerify

            pure Identity(n: Integer): Integer
            {
              return n

              verify "trivial" { (1) == 1 }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.False(func.TryGetProperty("forallClaims", out _));
        Assert.False(func.TryGetProperty("proofs", out _));
        Assert.False(func.TryGetProperty("conjectures", out _));
    }

    [Fact]
    public void Function_FunctionLevelFulfills_AppearAlongsideProof()
    {
        // A `fulfills(...)` clause at the function level still surfaces
        // even when the function also declares `verify … forall`
        // blocks, so governance views keep working under the new shape.
        var json = EmitJson("""
            module Test.ProofFulfills

            pure Doubler(n: Integer): Integer
              fulfills("REQ-501")
            {
              return n + n

              verify "is double" forall (n) {
                (n) == n + n
              }
            }
            """);
        var doc = ParseJson(json);
        var func = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        var fulfills = func.GetProperty("fulfills");
        Assert.Equal(1, fulfills.GetArrayLength());
        Assert.Equal("REQ-501", fulfills[0].GetString());

        // The governance view should pick the claim up via `requirements[]`.
        var requirements = doc.RootElement.GetProperty("requirements");
        Assert.Equal(1, requirements.GetArrayLength());
        Assert.Equal("REQ-501", requirements[0].GetProperty("id").GetString());
    }

    [Fact]
    public void Function_TypedForallBinding_EmitsTypeField()
    {
        // Fresh `forall (x: T)` bindings (not matching an enclosing
        // parameter) must serialize their explicit type annotation.
        var json = EmitJson("""
            module Test.TypedBinding

            pure Constant(): Integer
            {
              return 0

              verify "any integer round-trips" forall (x: Integer) {
                () == 0
              }
            }
            """);
        var doc = ParseJson(json);
        var binding = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0]
            .GetProperty("forallClaims")[0]
            .GetProperty("bindings")[0];
        Assert.Equal("x", binding.GetProperty("name").GetString());
        Assert.Equal("Integer", binding.GetProperty("type").GetString());
    }

    [Fact]
    public void TagGovernance_SurfacesAppliedTagsEvenWhenUndeclared()
    {
        // Tags applied without a matching declaration are a governance
        // smell — possibly a typo, possibly drift between a governance
        // module and downstream code. The view must surface them (with
        // empty `declaredIn`) rather than silently dropping them.
        var json = EmitJson("""
            module Demo.Shapes

            shape Customer {
              @PII
              Ssn: String
            }
            """);
        var doc = ParseJson(json);
        var tags = doc.RootElement.GetProperty("tagGovernance");
        Assert.Equal(1, tags.GetArrayLength());

        var tag = tags[0];
        Assert.Equal("PII", tag.GetProperty("name").GetString());
        Assert.Equal(0, tag.GetProperty("declaredIn").GetArrayLength());
        Assert.Equal(1, tag.GetProperty("appliedTo").GetArrayLength());
    }

    // =========================================================================
    // #210 — check labels and stable anchors
    // =========================================================================

    [Fact]
    public void LabelledCheck_EmitsLabelAndLabelAnchor()
    {
        var json = EmitJson("""
            module Demo.Labels

            type Age: Integer
              check "at-least-18" value >= 18 rejects InvalidAge
            """);
        var doc = ParseJson(json);
        var check = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("types")[0].GetProperty("checks")[0];

        Assert.Equal("at-least-18", check.GetProperty("label").GetString());
        Assert.Equal("#/types/Age/check/at-least-18", check.GetProperty("anchor").GetString());
    }

    [Fact]
    public void UnlabelledCheck_OmitsLabel_AndAnchorsPositionally()
    {
        var json = EmitJson("""
            module Demo.Labels

            type Age: Integer
              check value >= 18 rejects InvalidAge
              check value <= 130 rejects InvalidAge
            """);
        var doc = ParseJson(json);
        var checks = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("types")[0].GetProperty("checks");

        Assert.False(checks[0].TryGetProperty("label", out _));
        Assert.Equal("#/types/Age/check/0", checks[0].GetProperty("anchor").GetString());
        Assert.Equal("#/types/Age/check/1", checks[1].GetProperty("anchor").GetString());
    }

    [Fact]
    public void CheckAnchor_UsesSurfaceSpecificBase_PerDeclarationKind()
    {
        var json = EmitJson("""
            module Demo.Labels

            shape Order {
              Items: List
              check "non-empty" Items.Length > 0 rejects EmptyOrder
            }

            pure AddItem(order: String): String
              rejects OrderError
              check "within-cap" order.Length < 10 rejects OrderError.TooMany
            {
              return order
            }
            """);
        var doc = ParseJson(json);
        var module = doc.RootElement.GetProperty("modules")[0];
        var shapeCheck = module.GetProperty("shapes")[0].GetProperty("checks")[0];
        var funcCheck = module.GetProperty("functions")[0].GetProperty("checks")[0];

        Assert.Equal("#/shapes/Order/check/non-empty", shapeCheck.GetProperty("anchor").GetString());
        Assert.Equal("#/functions/AddItem/check/within-cap", funcCheck.GetProperty("anchor").GetString());
    }
}
