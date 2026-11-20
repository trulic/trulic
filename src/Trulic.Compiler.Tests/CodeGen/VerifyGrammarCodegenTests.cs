using System.Reflection;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Codegen behaviour for the verify-surface grammar (ADR-0013): named-record
/// variant construction lowering, its disambiguation from a same-named shape,
/// and the ThreadStatic registry lifecycle.
/// </summary>
public class VerifyGrammarCodegenTests
{
    private static readonly Dictionary<string, string> CodeGenThreadStaticPopulationExceptions =
        new(StringComparer.Ordinal)
        {
            ["BranchTableCollector._tables"] = "CSharpEmitter.Emit does not own project branch-table collection.",
            ["BranchTableCollector._current"] = "A branch-table function is closed before an emitted file is yielded.",
            ["DocRejections._errorOf"] = "Only the documentation model builder populates this registry.",
            ["DocTaggedFields._current"] = "Only the documentation emitters populate this registry.",
            ["ExpressionEmitter.SpelledConversions"] = "Only conversion lowering populates this per-thread cache.",
            ["ExpressionEmitter._armMemberTests"] = "An arm-member test scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._branchSlot"] = "A branch slot scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._calleeCapabilities"] = "A function capability scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._callerChannels"] = "A rejection channel scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._enclosingCapabilities"] = "A capability scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._handlingSubject"] = "A handling-match scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._hoisted"] = "A hoist scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._liftableAliases"] = "The fixture has no liftable collection alias.",
            ["ExpressionEmitter._openAliasWalks"] = "Only recursive alias entry checks populate this registry.",
            ["ExpressionEmitter._ownEmits"] = "The fixture has no emitted event.",
            ["ExpressionEmitter._rejectsSourceName"] = "A rejecting-function scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._returnExitOpen"] = "A return-exit scope closes before an emitted file is yielded.",
            ["ExpressionEmitter._sourceFile"] = "The context-free CSharpEmitter overload has no source file.",
            ["ExpressionEmitter._successReturnType"] = "A handling-match scope closes before an emitted file is yielded.",
            ["ManifestEmitter._aliases"] = "Only verification-manifest emission populates this registry.",
            ["ManifestEmitter._authoredPredicates"] = "Only verification-manifest emission populates this registry.",
            ["ManifestEmitter._emittedCases"] = "Only verification-manifest emission populates this registry.",
            ["TransitionEmitter._entryChecks"] = "A transition scope closes before an emitted file is yielded.",
            ["TransitionEmitter._coverageOwner"] = "A transition scope closes before an emitted file is yielded.",
            ["TransitionEmitter._projectedArrow"] = "A transition scope closes before an emitted file is yielded.",
            ["TransitionEmitter._otherwiseLocation"] = "The fixture has no otherwise arrow, and transition scopes close before yield.",
            ["TransitionEmitter._outcomeIds"] = "A transition scope closes before an emitted file is yielded.",
            ["TransitionEmitter._conditions"] = "A transition scope closes before an emitted file is yielded.",
        };

    private const string Collision = """
        module M
        shape Rect {
          W: Integer
          H: Integer
        }
        union Shape {
          Rect(W: Integer, H: Integer)
          Dot
        }
        pure MakeRect(a: Integer, b: Integer): Rect {
          return Rect { W: a, H: b };
        }
        """;

    [Fact]
    public void BareConstruction_PrefersShape_OverSameNamedVariant()
    {
        var module = TrulicParser.Parse(Collision);
        var emitted = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        // The bare `Rect { … }` builds the shape record, not the union factory.
        // The case is a record named `Rect` in `Shape.Variants`, so the shape is
        // spelled from global::.
        Assert.Contains("new global::M.Rect(W: a, H: b)", emitted);
        Assert.DoesNotContain("Shape.Rect(a, b)", emitted);
    }

    [Fact]
    public void QualifiedConstruction_StillUsesVariantFactory()
    {
        var module = TrulicParser.Parse("""
            module M
            union Shape {
              Rect(W: Integer, H: Integer)
              Dot
            }
            pure MakeRect(a: Integer, b: Integer): Shape {
              return Shape.Rect { W: a, H: b };
            }
            """);
        var emitted = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        // Qualified `Shape.Rect { … }` lowers to the factory call.
        Assert.Contains("Shape.Rect(a, b)", emitted);
    }

    [Fact]
    public void EmitProject_ClearsConstructAndVariantRegistries_AfterEmit()
    {
        var module = TrulicParser.Parse("""
            module M
            error E {
              Big(A: Integer, B: Integer)
            }
            shape Order {
              Total: Decimal
            }
            pure F(o: Order): Order {
              return o;
            }
            """);

        _ = CodeGenPipeline.EmitProject(new[] { module }, new[] { "M.trulic" }, config: null);

        // The pipeline owns the ThreadStatic construct/variant registries and
        // releases the module AST they hold once emission finishes.
        Assert.True(ExpressionEmitter.RegistriesCleared);
        Assert.True(CommonEmitter.EmissionContextCleared);
    }

    [Fact]
    public void CSharpEmitter_ReleasesEveryCodeGenThreadStaticReference_AfterCompletionAndEarlyDisposal()
    {
        var module = TrulicParser.Parse("""
            module M
            error OrderError { Bad }
            type Positive: Integer
              check value > 0 rejects OrderError.Bad
            union State {
              Open
              Closed
            }
            shape Ticket {
              Status: State
              transitions on Status {
                Close(amount: Integer) {
                  Open => Closed
                    check amount > 0 rejects OrderError.Bad
                }
              }
            }
            pure Shadow(n: Integer): Integer {
              let n = match n { _ => n + 1 };
              let landed: Positive = n;
              return landed.Value;
            }
            """);

        _ = CSharpEmitter.Emit(module).ToList();
        AssertCodeGenThreadStaticReferencesReleased();

        using (var emitted = CSharpEmitter.Emit(module).GetEnumerator())
        {
            Assert.True(emitted.MoveNext());
            var fields = CodeGenThreadStaticReferenceFields();
            Assert.All(CodeGenThreadStaticPopulationExceptions, exception =>
            {
                Assert.Contains(fields, field => FieldKey(field) == exception.Key);
                Assert.False(string.IsNullOrWhiteSpace(exception.Value));
            });
            var unpopulated = fields
                .Where(field => field.GetValue(null) is null
                    && !CodeGenThreadStaticPopulationExceptions.ContainsKey(FieldKey(field)))
                .Select(FieldKey)
                .ToList();
            Assert.True(unpopulated.Count == 0,
                "Reference registries not populated by the lifecycle fixture: " + string.Join(", ", unpopulated));
            var populated = fields
                .Where(field => field.GetValue(null) is not null)
                .Select(FieldKey)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("ExpressionEmitter._sourceBindingNames", populated);
            Assert.Contains("CommonEmitter._typeAnalysis", populated);
        }
        AssertCodeGenThreadStaticReferencesReleased();
    }

    /// <summary>
    /// An alias entry check once left an empty alias-walk registry on the
    /// thread, so a later lifecycle check on that thread saw a live reference.
    /// </summary>
    [Theory]
    [InlineData("type Accounts: List<Account>", "Accounts", "Account.__Verify(")]
    [InlineData("type Pile: Map<Account, Pile>", "Pile", "__walk0(")]
    public void CSharpEmitter_ReleasesTheAliasWalkRegistry_AfterAnAliasEntryCheck(
        string alias, string aliasName, string walkMarker)
    {
        var module = TrulicParser.Parse($$"""
            module M
            error AccountError { Frozen }
            shape Account {
              Limit: Integer
              check Limit <= 1000 rejects AccountError.Frozen
            }
            {{alias}}
            pure Read(a: {{aliasName}}): Integer {
              return 0;
            }
            """);

        var emitted = string.Concat(CSharpEmitter.Emit(module).Select(output => output.SourceText));

        Assert.Contains(walkMarker, emitted, StringComparison.Ordinal);
        var registry = typeof(ExpressionEmitter).GetField("_openAliasWalks", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Null(registry.GetValue(null));
    }

    private static void AssertCodeGenThreadStaticReferencesReleased()
    {
        Assert.All(CodeGenThreadStaticReferenceFields(), field => Assert.Null(field.GetValue(null)));
    }

    private static List<FieldInfo> CodeGenThreadStaticReferenceFields() =>
        typeof(ExpressionEmitter).Assembly.GetTypes()
            .Where(type => string.Equals(type.Namespace, typeof(ExpressionEmitter).Namespace, StringComparison.Ordinal))
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Where(field => field.IsDefined(typeof(ThreadStaticAttribute), inherit: false)
                            && !field.FieldType.IsValueType)
            .OrderBy(FieldKey, StringComparer.Ordinal)
            .ToList();

    private static string FieldKey(FieldInfo field) => $"{field.DeclaringType!.Name}.{field.Name}";

    /// <summary>
    /// A stale built-in head registry makes a later context-free emit on the
    /// same thread miss its site and write the constructor verbatim.
    /// </summary>
    [Fact]
    public void CSharpEmitter_ClearsTheBuiltInHeadRegistry_AfterEmit()
    {
        var module = TrulicParser.Parse("""
            module M
            pure F(): Bytes {
              return Bytes.FromHex("00");
            }
            """);

        _ = CSharpEmitter.Emit(module, [module]).ToList();
        ExpressionEmitter.ClearRegistries();

        Assert.True(ExpressionEmitter.RegistriesCleared);
        Assert.Equal(
            "global::Trulic.Runtime.TrulicBytes.FromUtf8(\"ff\")",
            ExpressionEmitter.Emit(TrulicParser.ParseExpression("Bytes.FromString(\"ff\")")));
    }
}
