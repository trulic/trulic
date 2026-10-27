using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The C# host decides one word of a union with inline cases (#1241, D7): a
/// <c>closed</c> record on C# 15 and later, the abstract record before it. A
/// union with type cases is a C# <c>union</c> declaration on C# 15, a trait
/// case included, and the wrapper struct otherwise. The emitted code
/// carries <c>IsClosedTypeAttribute</c> only where a closed record needs it,
/// and <c>UnionAttribute</c> and <c>IUnion</c> only where a union with type
/// cases may need them, and the runtime does not declare them.
/// </summary>
public class CSharpHostEmissionTests
{
    private const string Status = """
        module Test.Hosts

        union Status {
          Pending
          Done(At: Integer)
        }
        """;

    private const string Refusal = """
        module Test.Hosts

        error Refusal {
          TooLate
          TooBig(Limit: Integer)
        }
        """;

    private const string Tender = """
        module Test.Hosts

        shape Card {
          Number: Integer
        }

        union Tender(Card) {
          Cash(Amount: Integer)
        }
        """;

    private const string Pay = """
        module Test.Hosts

        trait Totalled {
          Number: Integer
        }

        shape Card : Totalled {
          Number: Integer
        }

        shape Invoice {
          Total: Integer
        }

        union Pay(Totalled, Invoice)
        """;

    private static T Single<T>(string source) where T : AstNode =>
        TrulicParser.Parse(source).Declarations.OfType<T>().Single();

    [Fact]
    public void AnInlineUnion_OnCSharp15_IsAClosedRecord_ThatDiffersFromTheAbstractOneByOneWord()
    {
        var before = UnionEmitter.EmitUnion(Single<UnionDecl>(Status), host: CSharpHost.CSharp14);
        var closed = UnionEmitter.EmitUnion(Single<UnionDecl>(Status), host: CSharpHost.CSharp15);

        Assert.Contains("public abstract record Status", before, StringComparison.Ordinal);
        Assert.Contains("public closed record Status", closed, StringComparison.Ordinal);
        Assert.Equal(before.Replace("public abstract record Status", "public closed record Status", StringComparison.Ordinal), closed);
    }

    [Fact]
    public void AnError_OnCSharp15_IsAClosedRecord_TooAndOnlyThere()
    {
        var before = UnionEmitter.EmitError(Single<ErrorDecl>(Refusal), host: CSharpHost.CSharp14);
        var closed = UnionEmitter.EmitError(Single<ErrorDecl>(Refusal), host: CSharpHost.CSharp15WithoutTheAttribute);

        Assert.DoesNotContain("closed record", before, StringComparison.Ordinal);
        Assert.Equal(before.Replace("public abstract record Refusal", "public closed record Refusal", StringComparison.Ordinal), closed);
    }

    [Fact]
    public void AUnionWithTypeCases_OnCSharp15_IsAUnionDeclaration_AndTheWrapperBeforeIt()
    {
        var before = UnionEmitter.EmitUnion(Single<UnionDecl>(Tender), host: CSharpHost.CSharp14);
        var on15 = UnionEmitter.EmitUnion(Single<UnionDecl>(Tender), host: CSharpHost.CSharp15);

        Assert.Contains("public readonly struct Tender", before, StringComparison.Ordinal);
        Assert.Contains("public union Tender(Card, Tender.Variants.Cash)", on15, StringComparison.Ordinal);
        // A union declaration holds no field: the compiler holds the value.
        Assert.DoesNotContain("private readonly", on15, StringComparison.Ordinal);
        Assert.DoesNotContain("closed", before, StringComparison.Ordinal);
        Assert.Equal(
            UnionEmitter.EmitUnion(Single<UnionDecl>(Tender), host: CSharpHost.CSharp15WithoutTheAttribute), on15);
    }

    /// <summary>
    /// A union with a trait case is a union declaration on C# 15 too (#1241,
    /// D7, D8b): no case's type is a subtype of another's (TRULIC2166), so
    /// the held value's type names its case, and the wrapper before C# 15.
    /// </summary>
    [Fact]
    public void AUnionWithATraitCase_IsAUnionDeclaration_OnCSharp15()
    {
        var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse(Pay)]).Modules;

        var on15 = CodeGenPipeline.EmitProject(modules, ["Hosts.trulic"], config: null, host: CSharpHost.CSharp15).ToList();
        var before = CodeGenPipeline.EmitProject(modules, ["Hosts.trulic"], config: null, host: CSharpHost.CSharp14).ToList();

        var pay = on15.Single(f => f.HintName == "Pay.g.cs").SourceText;
        Assert.Contains("public union Pay(", pay, StringComparison.Ordinal);
        Assert.DoesNotContain("public readonly struct Pay", pay, StringComparison.Ordinal);
        Assert.Contains("public readonly struct Pay", before.Single(f => f.HintName == "Pay.g.cs").SourceText, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, bool> UnionSupport() => new()
    {
        { "C# 14", Tender, false },
        { "C# 15", Tender, false },
        { "C# 15 without the attribute", Tender, true },
        { "C# 15 without the attribute", Pay, true },
        { "C# 15 without the attribute", Status, false },
        { "C# 15 without the attribute", Refusal, false },
    };

    [Theory]
    [MemberData(nameof(UnionSupport))]
    public void TheUnionSupport_IsEmitted_WhereAUnionWithTypeCasesNeedsIt_AndTheRuntimeLacksIt(
        string host, string source, bool carries)
    {
        var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Modules;

        var files = CodeGenPipeline.EmitProject(modules, ["Hosts.trulic"], config: null, host: HostNamed(host)).ToList();

        var support = files.Where(f => f.HintName == CSharpHost.UnionSupportHintName).ToList();
        Assert.Equal(carries ? 1 : 0, support.Count);
        if (carries)
        {
            Assert.Contains("internal sealed class UnionAttribute", support[0].SourceText, StringComparison.Ordinal);
            Assert.Contains("internal interface IUnion", support[0].SourceText, StringComparison.Ordinal);
        }
    }

    /// <summary>A project that reaches one of the two types gets only the
    /// other (review P2 on #1268): two copies of one type are CS0101.</summary>
    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, true, false, false)]
    public void EachUnionSupportType_IsEmittedOnItsOwn(bool hasAttribute, bool hasInterface, bool carriesAttribute, bool carriesInterface)
    {
        var host = CSharpHost.CSharp15WithoutTheAttribute with { HasUnionAttribute = hasAttribute, HasUnionInterface = hasInterface };
        var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse(Tender)]).Modules;

        var files = CodeGenPipeline.EmitProject(modules, ["Hosts.trulic"], config: null, host: host).ToList();

        var support = files.Where(f => f.HintName == CSharpHost.UnionSupportHintName).Select(f => f.SourceText).ToList();
        Assert.Equal(carriesAttribute || carriesInterface ? 1 : 0, support.Count);
        Assert.Equal(carriesAttribute, support.Any(text => text.Contains("internal sealed class UnionAttribute", StringComparison.Ordinal)));
        Assert.Equal(carriesInterface, support.Any(text => text.Contains("internal interface IUnion", StringComparison.Ordinal)));
    }

    private static CSharpHost HostNamed(string host) => host switch
    {
        "C# 14" => CSharpHost.CSharp14,
        "C# 15" => CSharpHost.CSharp15,
        _ => CSharpHost.CSharp15WithoutTheAttribute,
    };

    public static TheoryData<string, string, bool> Hosts() => new()
    {
        { "C# 14", Status, false },
        { "C# 15", Status, false },
        { "C# 15 without the attribute", Status, true },
        { "C# 15 without the attribute", Refusal, true },
        { "C# 15 without the attribute", Tender.Replace(" {\n  Cash(Amount: Integer)\n}", "", StringComparison.Ordinal), false },
    };

    [Theory]
    [MemberData(nameof(Hosts))]
    public void TheAttribute_IsEmitted_WhereAClosedRecordNeedsIt_AndTheRuntimeLacksIt(string host, string source, bool carries)
    {
        var chosen = HostNamed(host);
        var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Modules;

        var files = CodeGenPipeline.EmitProject(modules, ["Hosts.trulic"], config: null, host: chosen).ToList();

        var attribute = files.Where(f => f.HintName == CSharpHost.ClosedTypeAttributeHintName).ToList();
        Assert.Equal(carries ? 1 : 0, attribute.Count);
        if (carries)
            Assert.Contains("internal sealed class IsClosedTypeAttribute", attribute[0].SourceText, StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoHostNamed_TheEmitterWritesTheCSharp14Form()
    {
        var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse(Status)]).Modules;

        var files = CodeGenPipeline.EmitProject(modules, ["Hosts.trulic"]).ToList();

        Assert.Contains(files, f => f.SourceText.Contains("public abstract record Status", StringComparison.Ordinal));
        Assert.DoesNotContain(files, f => f.HintName == CSharpHost.ClosedTypeAttributeHintName);
        Assert.DoesNotContain(files, f => f.HintName == CSharpHost.UnionSupportHintName);
    }
}
