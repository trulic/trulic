using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>The declaration emitters called on their own: each lowers the declaration it writes and writes it as the
/// module emitter does.</summary>
public sealed class DeclarationEmitterTests
{
    private const string Source = """
        module Test.Declarations

        /// A thing with a name.
        trait Named {
          /// What it is called.
          Name: String
        }

        tag Secret propagates blocks [Logging]

        tag Owner {
          Team: String
        }

        enum Channel {
          /// Placed in the web shop.
          Web
          Store = 5
          Phone as "call_center"
        }

        type Code: String
          check value.Length > 0 rejects Empty

        pure Lookup(code: Code, count: Integer): Integer
          verify "one" {
            ("a", 1) == 1
          }
        {
          return count;
        }
        """;

    private static readonly ParsedModule Module = TrulicParser.Parse(Source);
    private static readonly CodeGenSession Session = CodeGenSession.ForModule(Module);

    private static T Declaration<T>() where T : BoundDecl => Session.Core!.Source.DeclarationsOf<T>().Single();

    private static string Normalized(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>The file the module emitter writes for <paramref name="hint"/>, without its namespace wrapper.</summary>
    private static string ModuleFile(string hint)
    {
        var (_, text) = CSharpEmitter.Emit(Module).Single(file => file.HintName == hint);
        var wrapped = CommonEmitter.WrapInNamespace(EmitNamespaceResolver.Resolve(Module, null), "\u0000");
        var at = wrapped.IndexOf('\u0000', StringComparison.Ordinal);
        Assert.StartsWith(wrapped[..at], text, StringComparison.Ordinal);
        return text[at..^(wrapped.Length - at - 1)];
    }

    [Fact]
    public void Trait_WritesAnInterfaceOfItsFields_AsTheModuleEmitterDoes()
    {
        var emitted = TraitEmitter.Emit(Declaration<BoundTraitDecl>(), docCrefs: null, Session);

        Assert.Equal(
            Normalized("""
            /// <summary>
            /// A thing with a name.
            /// </summary>
            [global::Trulic.Runtime.Internal.TrulicGeneratedAttribute]
            public interface INamed
            {
                /// <summary>
                /// What it is called.
                /// </summary>
                string Name { get; }
            }

            """),
            Normalized(emitted));
        Assert.Equal(ModuleFile("INamed.g.cs"), emitted);
    }

    [Fact]
    public void Tags_WriteAttributeClasses_AsTheModuleEmitterDoes()
    {
        var tags = Session.Core!.Source.DeclarationsOf<BoundTagDecl>().ToList();
        var emitted = tags.Select(tag => TagEmitter.Emit(tag, Session)).ToList();

        Assert.Equal(
            [
                Normalized("""
                [global::System.AttributeUsageAttribute(global::System.AttributeTargets.Property | global::System.AttributeTargets.Parameter | global::System.AttributeTargets.Class, AllowMultiple = false)]
                [global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
                [global::Trulic.Runtime.Internal.TrulicGeneratedAttribute]
                public sealed class SecretAttribute : global::System.Attribute
                {
                    public bool Propagates => true;
                    public string[] Blocks => new[] { "Logging" };
                }

                """),
                Normalized("""
                [global::System.AttributeUsageAttribute(global::System.AttributeTargets.Property | global::System.AttributeTargets.Parameter | global::System.AttributeTargets.Class, AllowMultiple = false)]
                [global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
                [global::Trulic.Runtime.Internal.TrulicGeneratedAttribute]
                public sealed class OwnerAttribute(string team) : global::System.Attribute
                {
                    public string Team { get; } = team;
                }

                """),
            ],
            emitted.Select(Normalized));
        Assert.Equal(tags.Select(tag => ModuleFile($"{EmittedTypeNames.ForTag(tag.Name)}.g.cs")), emitted);
    }

    [Fact]
    public void Enum_WritesItsMembersInOrder_WithTheirAliasesAndDiscriminants()
    {
        var emitted = EnumEmitter.Emit(Declaration<BoundEnumDecl>(), parserRegistry: null, docCrefs: null, Session);

        Assert.Equal(
            Normalized("""
            [global::Trulic.Runtime.Internal.TrulicGeneratedAttribute]
            public enum Channel
            {
                /// <summary>
                /// Placed in the web shop.
                /// </summary>
                Web,
                Store = 5,
                [global::Trulic.Runtime.Internal.TrulicEnumAliasAttribute("call_center")]
                Phone,
            }

            /// <summary>
            /// Boundary parsers and text conversions for <see cref="Channel"/>. A C# enum
            /// holds no members, so they live beside it.
            /// </summary>
            [global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
            [global::Trulic.Runtime.Internal.TrulicGeneratedAttribute]
            public static class ChannelBoundary
            {
                /// <summary>The wire string of <paramref name="value"/>: its declared alias, else its member name.</summary>
                public static string Format(Channel value) => value switch
                {
                    Channel.Web => "Web",
                    Channel.Store => "Store",
                    Channel.Phone => "call_center",
                    _ => throw new global::System.InvalidOperationException(
                        $"Value {(long)value} is not a declared member of Channel."),
                };

                /// <summary>The member whose name or alias is <paramref name="text"/>, or <c>None</c>.</summary>
                public static global::Trulic.Runtime.Option<Channel> TryParse(string text) => text switch
                {
                    "Web" => global::Trulic.Runtime.Option.Some<Channel>(Channel.Web),
                    "Store" => global::Trulic.Runtime.Option.Some<Channel>(Channel.Store),
                    "Phone" => global::Trulic.Runtime.Option.Some<Channel>(Channel.Phone),
                    "call_center" => global::Trulic.Runtime.Option.Some<Channel>(Channel.Phone),
                    _ => global::Trulic.Runtime.Option.None<Channel>(),
                };
            }

            """),
            Normalized(emitted));
    }

    [Fact]
    public void Facade_TakesTheAliasesBaseValue_ChecksIt_AndCallsTheFunction()
    {
        var emitted = FacadeEmitter.Emit(
            [Declaration<BoundFunctionDecl>()], [Declaration<BoundTypeAliasDecl>()],
            functionsClassName: "DeclarationsFunctions", context: null, inferredEmits: null, emittedNamespace: null, Session);

        Assert.Equal(
            Normalized("""
            /// <summary>
            /// Input binding facades — accept host primitives, validate, and call Trulic functions.
            /// </summary>
            [global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
            [global::Trulic.Runtime.Internal.TrulicGeneratedAttribute]
            public static class DeclarationsFunctionsFacade
            {
                public static global::Trulic.Runtime.Result<long, string> Lookup(string code, long count)
                {
                    if (!Code.Validate(code))
                        return global::Trulic.Runtime.Result.Error<long, string>("Invalid Code for parameter 'code'");
                    return global::Trulic.Runtime.Result.Ok<long, string>(DeclarationsFunctions.Lookup(new Code(code), count));
                }

            }

            """),
            Normalized(emitted!));
    }

    [Fact]
    public void Union_WithNestedMembersWithoutTrailingNewline_EmitsBothAbstractAndTypeCaseUnions()
    {
        var module = TrulicParser.Parse("""
            module Test.UnionNested

            shape Card { Number: String }

            union Choice {
              Empty
              Named(Label: String)
            }

            union Payment {
              Card
              Cash(Amount: Integer)
            }
            """);

        var session = CodeGenSession.ForModule(module);
        var abstractUnion = session.Declared<BoundUnionDecl>("Choice");
        var typeCaseUnion = session.Declared<BoundUnionDecl>("Payment");

        const string member = "    public int Count => 1;";
        var emittedAbstract = Normalized(UnionEmitter.EmitUnion(
            abstractUnion, isDomainEvent: false, parserRegistry: null, docCrefs: null, isTrait: null, statusColumn: false,
            nestedMembers: member, session));
        var emittedTypeCase = Normalized(UnionEmitter.EmitUnion(
            typeCaseUnion, isDomainEvent: false, parserRegistry: null, docCrefs: null, isTrait: null, statusColumn: false,
            nestedMembers: member, session));

        Assert.Contains(member + "\n}\n", emittedAbstract, StringComparison.Ordinal);
        Assert.Contains(member + "\n}\n", emittedTypeCase, StringComparison.Ordinal);
    }
}
