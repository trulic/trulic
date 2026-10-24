using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The C# host decides one word of a union with inline cases (#1241, D7): a
/// <c>closed</c> record on C# 15 and later, the abstract record before it. A
/// union with type cases is the same wrapper on every host, and the emitted
/// code carries <c>IsClosedTypeAttribute</c> only where a closed record needs
/// it and the runtime does not declare it.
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
    public void AUnionWithTypeCases_IsTheSameWrapper_OnEveryHost()
    {
        var before = UnionEmitter.EmitUnion(Single<UnionDecl>(Tender), host: CSharpHost.CSharp14);

        Assert.Equal(before, UnionEmitter.EmitUnion(Single<UnionDecl>(Tender), host: CSharpHost.CSharp15));
        Assert.DoesNotContain("closed", before, StringComparison.Ordinal);
    }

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
        var chosen = host switch
        {
            "C# 14" => CSharpHost.CSharp14,
            "C# 15" => CSharpHost.CSharp15,
            _ => CSharpHost.CSharp15WithoutTheAttribute,
        };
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
    }
}
