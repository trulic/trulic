using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Project-wide work must not be written where per-item work goes (#602 review
/// round 22).
/// <para>
/// <c>TraceCoverageChecker.Check</c>'s one <c>Select</c> has now produced two
/// defects of exactly this kind: round 9's <c>allModules: modules</c> read the
/// pre-dedupe list, and round 21's <c>BuildCalleeEmits(canonical)</c> ran a
/// whole-project inference once per module — measured at 90 ms versus 8 ms for a
/// 32-module project. Both are the same mistake, because a lambda makes
/// per-item and per-project work look identical at the call site, and both were
/// found by a reviewer rather than by anything in the suite.
/// </para>
/// <para>
/// So the property is derived rather than trusted: the build-once helpers are
/// enumerated from <see cref="UfcsRewriter"/> itself, and no compiler-generated
/// closure in any orchestrator may call one. A closure body is exactly "code
/// that runs per item", so a call to a whole-project builder inside one is the
/// defect by construction — no judgement, and no third instance.
/// </para>
/// <para>
/// Round 28 produced the N+1th instance in an ORDINARY METHOD BODY, which that
/// rule cannot reach: <c>CSharpEmitter.Emit</c> computed the lookup, then passed
/// <c>moduleLookup: null</c> to the visibility walk, and the walk rebuilt it —
/// so the helper call is not in the offending method at all. Widening the type
/// filter would not have found it either; it would have named the callee's own
/// fallback. <see cref="NoCallSiteDeclinesTheLookupWhilePassingTheModuleSet"/>
/// therefore asks the caller-side question — who hands over the module set and
/// declines a lookup over it — which is the defect's cause rather than its
/// location.
/// </para>
/// <para>
/// WHAT THE PAIR CAN SEE: any method body in the two scanned assemblies —
/// ordinary, lambda, iterator/async state machine, local function — that passes
/// a literal null for the lookup, whether spelled <c>moduleLookup: null</c> or
/// left to an omitted optional argument (both lower to <c>ldnull</c>), while
/// passing a module set that is not a literal null.
/// </para>
/// <para>
/// WHAT IT CANNOT SEE, and why. (1) A null that arrives in a local, field or
/// parameter rather than as <c>ldnull</c>: the walk tracks the literal only, so
/// such a slot reads Unknown and is never reported — determine positively, or
/// decline. (2) An argument computed across a join: the abstract stack resets at
/// every branch target, so a lookup chosen by an <c>if</c> reads Unknown.
/// (3) A rebuild that does not route through the derived helpers — a method
/// building the dictionary inline is invisible to both facts. (4) Callers
/// outside <c>Trulic.Compiler</c> and <c>Trulic.Verification</c>. (5) Most
/// importantly, HOW OFTEN a method runs: per-item-ness is not in the IL, so no
/// rule here can say "this body executes once per module". The pair asserts the
/// cause instead, which is decidable — and a rebuild in a genuinely
/// once-per-project method would be reported the same way, with the same fix.
/// </para>
/// </summary>
public class ProjectWideWorkPlacementTests
{
    /// <summary>
    /// The helpers whose contract is "call once per project, pass the result
    /// in". Read off <see cref="UfcsRewriter"/> rather than listed, so a new
    /// build-once helper is covered the moment it exists: a public static method
    /// named <c>Build*</c> taking the whole module set.
    /// </summary>
    /// <summary>
    /// A method's identity ACROSS assemblies. <see cref="MemberInfo.MetadataToken"/>
    /// is unique only within one metadata module — both assemblies here number
    /// their methods from <c>0x06000001</c> — so comparing tokens alone lets a
    /// <c>Trulic.Verification</c> method be mistaken for a compiler API that
    /// happens to share its number. That produced two failure modes in the gate
    /// below: a phantom call-graph edge, and an argument array indexed at a
    /// position taken from the WRONG signature (#602 review round 29).
    /// </summary>
    private static (Module Module, int Token) Id(MethodBase m) => (m.Module, m.MetadataToken);

    private static List<MethodInfo> BuildOnceHelpers() =>
        typeof(UfcsRewriter)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name.StartsWith("Build", StringComparison.Ordinal))
            .Where(m => m.GetParameters().Length == 1
                && m.GetParameters()[0].ParameterType.IsGenericType)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void TheBuildOnceHelpers_AreTheOnesWeThinkTheyAre()
    {
        // Non-vacuity: if the derivation ever finds nothing, the gate below
        // passes over an empty set instead of failing.
        Assert.Equal(
            new[] { "BuildCalleeEmits", "BuildModuleLookup" },
            BuildOnceHelpers().Select(m => m.Name).ToArray());
    }

    [Fact]
    public void NoClosureCallsAWholeProjectBuilder()
    {
        var helpers = BuildOnceHelpers().Select(Id).ToHashSet();
        Assert.NotEmpty(helpers);

        var offenders = new List<string>();
        foreach (var assembly in new[] { typeof(UfcsRewriter).Assembly, typeof(TraceCoverageChecker).Assembly })
        {
            foreach (var type in assembly.GetTypes())
            {
                // Compiler-generated closures: `<>c` (no captures) and
                // `<>c__DisplayClass…` (captures). Their methods are lambda
                // bodies, i.e. code that runs once per item.
                if (!type.Name.StartsWith("<>c", StringComparison.Ordinal)) continue;

                foreach (var method in type.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (!Calls(method, helpers)) continue;
                    var owner = type.DeclaringType?.Name ?? type.Name;
                    offenders.Add($"{assembly.GetName().Name}: {owner}.{type.Name}.{method.Name}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "A lambda calls a whole-project builder, so it runs once per item instead of once per "
            + "project. Hoist the call above the loop and pass the instance in — this is the third "
            + "time this shape has been written in one method (#602 review rounds 9, 21, 22):\n  "
            + string.Join("\n  ", offenders.OrderBy(o => o, StringComparer.Ordinal)));
    }

    // =========================================================================
    // Round 28: the same rule, one indirection away from the helper call.
    // =========================================================================

    /// <summary>
    /// The APIs that REBUILD a build-once result when handed a null lookup: a
    /// method taking both the whole module set and a lookup over it, which can
    /// reach a build-once helper. Derived by a fixed point over the assembly's
    /// call graph (a method's iterator/async state machine counts as a callee),
    /// so a new one is covered the moment it exists.
    /// </summary>
    private static List<MethodInfo> RebuildingApis()
    {
        var assembly = typeof(UfcsRewriter).Assembly;
        var methods = assembly.GetTypes()
            .SelectMany(t => t.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .ToList();
        var byId = methods.ToDictionary(Id, m => m);

        // callee sets, with a lowered state machine treated as a callee of the
        // method that lowers to it (an iterator's body lives in MoveNext).
        var callees = new Dictionary<(Module Module, int Token), HashSet<(Module Module, int Token)>>();
        foreach (var m in methods)
        {
            var set = CalleeIds(m).Where(byId.ContainsKey).ToHashSet();
            var machine = m.GetCustomAttribute<StateMachineAttribute>()?.StateMachineType;
            var moveNext = machine?.GetMethod("MoveNext",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (moveNext is not null) set.Add(Id(moveNext));
            callees[Id(m)] = set;
        }

        var rebuilding = BuildOnceHelpers().Select(Id).ToHashSet();
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var m in methods)
            {
                if (rebuilding.Contains(Id(m))) continue;
                if (!callees[Id(m)].Any(rebuilding.Contains)) continue;
                rebuilding.Add(Id(m));
                changed = true;
            }
        }

        return methods
            .Where(m => rebuilding.Contains(Id(m)))
            .Where(m => ArtifactParameters(m).Count > 0 && ModuleSetParameter(m) >= 0)
            .OrderBy(m => m.DeclaringType!.Name + "." + m.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The parameter slots of <paramref name="m"/> that carry a PRECOMPUTED
    /// project-wide artifact — DERIVED as "any parameter whose type is the
    /// return type of a build-once helper", so a new <c>Build*</c> helper's
    /// artifact is tracked the moment a rebuilding API grows a parameter for
    /// it. The first extension past the module lookup was <c>calleeEmits</c>:
    /// <c>CSharpEmitter.Emit</c> passed the lookup but declined the emits map,
    /// and <c>RewriteModuleCore</c>'s fallback ran <c>BuildCalleeEmits</c> —
    /// itself a per-module <c>InferEmits</c> over the whole project — once per
    /// emitted module, which a lookup-only gate could not see.
    /// </summary>
    private static List<int> ArtifactParameters(MethodBase m)
    {
        var artifactTypes = BuildOnceHelpers().Select(h => h.ReturnType).ToHashSet();
        var slots = new List<int>();
        var parameters = m.GetParameters();
        for (var i = 0; i < parameters.Length; i++)
            if (artifactTypes.Contains(parameters[i].ParameterType))
                slots.Add(i);
        return slots;
    }

    private static int ModuleSetParameter(MethodBase m) => Array.FindIndex(
        m.GetParameters(),
        p => p.ParameterType == typeof(IReadOnlyList<ModuleDecl>));

    /// <summary>The derivation's non-vacuity pin: the artifact types must be
    /// exactly the build-once helpers' return shapes, and the one API at the
    /// centre of the rule must expose a slot for each.</summary>
    [Fact]
    public void TheArtifactParameterTypes_AreTheOnesWeThinkTheyAre()
    {
        var artifactTypes = BuildOnceHelpers().Select(h => h.ReturnType).ToHashSet();
        Assert.Equal(2, artifactTypes.Count);
        Assert.Contains(typeof(IReadOnlyDictionary<string, ModuleDecl>), artifactTypes);
        Assert.Contains(
            typeof(IReadOnlyDictionary<(string Module, string Function), bool>), artifactTypes);

        var rewriteModule = typeof(UfcsRewriter).GetMethod(
            nameof(UfcsRewriter.RewriteModule), BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(rewriteModule);
        Assert.Equal(2, ArtifactParameters(rewriteModule!).Count);
    }

    /// <summary>
    /// The keying itself, pinned — because a token COLLISION cannot be forced
    /// deterministically (the compiler assigns tokens in metadata order, so a
    /// mutation cannot manufacture one), and an instrument that is only
    /// accidentally right today is the failure this PR has now hit three times.
    /// <para>
    /// Non-vacuous by construction: it first asserts that the two scanned
    /// assemblies DO share method tokens — they both number from
    /// <c>0x06000001</c>, so the collision the old code could not survive is
    /// present, not hypothetical — and then that <see cref="Id"/> separates
    /// every colliding pair.
    /// </para>
    /// </summary>
    [Fact]
    public void MethodIdentity_SeparatesEqualTokensInDifferentAssemblies()
    {
        static List<MethodBase> Methods(Assembly a) => a.GetTypes()
            .SelectMany(t => t.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Cast<MethodBase>()
            .ToList();

        var compiler = Methods(typeof(UfcsRewriter).Assembly);
        var verification = Methods(typeof(TraceCoverageChecker).Assembly);
        var verificationTokens = verification.Select(m => m.MetadataToken).ToHashSet();

        var colliding = compiler.Where(m => verificationTokens.Contains(m.MetadataToken)).ToList();

        Assert.True(colliding.Count > 0,
            "Non-vacuity: the two assemblies share no method token at all, so this test "
            + "proves nothing about the keying. Both number methods from 0x06000001, so "
            + "an empty set means the derivation above is wrong, not that the risk is gone.");

        // Every collision is separated by the module half of the identity, and
        // a token comparison alone would have merged all of them.
        foreach (var c in colliding)
        {
            var twins = verification.Where(v => v.MetadataToken == c.MetadataToken).ToList();
            Assert.NotEmpty(twins);
            foreach (var twin in twins)
            {
                Assert.NotEqual(Id(c), Id(twin));
                Assert.NotEqual(c.Module, twin.Module);
            }
        }
    }

    [Fact]
    public void TheRebuildingApis_AreTheOnesWeThinkTheyAre()
    {
        // Non-vacuity, and the list a reader can check: every API below rebuilds
        // the module lookup when its own is null, so passing null at a per-item
        // call site is the round-21 defect one indirection removed.
        Assert.Equal(
            new[]
            {
                "CSharpEmitter.BuildCrossModuleFunctionContext",
                "CSharpEmitter.Emit",
                // Resolves each callee's error channel in ITS module's domain
                // index (#634), so it takes the lookup for the same reason the
                // others do: one per owner module, never one per callee.
                "ExpressionEmitter.BuildCalleeParams",
                "IntentInferrer.InferEmits",
                "ManifestEmitter.Emit",
                "UfcsRewriter.BuildVisibleAliasIndex",
                "UfcsRewriter.RewriteModule",
                "UfcsRewriter.RewriteModuleCore",
                "UfcsRewriter.VisibleDeclarations",
                "VariantDomains.BuildIndex",
            },
            RebuildingApis().Select(m => m.DeclaringType!.Name + "." + m.Name).ToArray());
    }

    /// <summary>
    /// Round 22's rule reached a site of a different shape: an ordinary method
    /// body (<c>CSharpEmitter.Emit</c>) that had already computed the lookup and
    /// then passed <c>moduleLookup: null</c> to the visibility walk, which
    /// rebuilt it — once per module over the module set (#602 review round 28).
    /// The closure gate above cannot see that: the helper call is not in the
    /// caller at all, it is inside the callee's own fallback.
    /// <para>
    /// So this asks the caller-side question instead — who DECLINES a lookup
    /// while handing over a module set — by abstract-interpreting each method's
    /// IL stack and reading the two arguments at every call to a rebuilding API.
    /// A null module set is proof no rebuild happens, so those sites pass.
    /// </para>
    /// </summary>
    [Fact]
    public void NoCallSiteDeclinesTheLookupWhilePassingTheModuleSet()
    {
        var apis = RebuildingApis().ToDictionary(Id, m => m);
        Assert.NotEmpty(apis);

        var offenders = new List<string>();
        foreach (var assembly in new[] { typeof(UfcsRewriter).Assembly, typeof(TraceCoverageChecker).Assembly })
        {
            foreach (var type in assembly.GetTypes())
            {
                foreach (var method in type.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    // A caller that holds no module set of its own can only be
                    // passing a set it constructed, which is by definition
                    // everything it knows — the single-module convenience
                    // overloads. It has no better artifact to hand over, so
                    // there is nothing to decline.
                    if (!HoldsAModuleSet(method, type)) continue;

                    foreach (var (target, args) in CallSiteArguments(method, apis))
                    {
                        // Skip the API's own fallback and its recursion.
                        if (Id(method) == Id(target)) continue;
                        var set = ModuleSetParameter(target);
                        if (args[set] == Arg.NullLiteral) continue;
                        // EVERY precomputed-artifact slot must be filled once
                        // the module set is handed over — declining any one of
                        // them makes the callee rebuild that artifact from the
                        // set (the lookup was round 28's instance; calleeEmits
                        // was the next, one parameter over).
                        var declined = ArtifactParameters(target)
                            .Where(p => args[p] == Arg.NullLiteral)
                            .Select(p => target.GetParameters()[p].Name)
                            .ToList();
                        if (declined.Count == 0) continue;
                        var owner = type.DeclaringType is null ? "" : type.DeclaringType.Name + ".";
                        offenders.Add(
                            $"{owner}{type.Name}.{method.Name}"
                            + $" -> {target.DeclaringType!.Name}.{target.Name}"
                            + $" (declines {string.Join(", ", declined)})");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "A call site passes the whole module set but declines the lookup over it, so the callee "
            + "rebuilds one — project-wide work placed where per-item work goes. Pass the lookup the "
            + "caller already holds, or hoist one above the loop (#602 review rounds 9, 21, 22, 28):\n  "
            + string.Join("\n  ", offenders.OrderBy(o => o, StringComparer.Ordinal)));
    }

    /// <summary>
    /// The COST rule above cannot see the worse failure of the same shape: a
    /// caller that HOLDS an import closure and passes <c>null</c> for the module
    /// set entirely. Its guard — "a null module set is proof no rebuild happens"
    /// — is true about cost and false about correctness, because the callee then
    /// falls back to <em>this module alone</em>. That is not cheaper work, it is
    /// a DIFFERENT, STARVED ANSWER: <c>ManifestEmitter.Emit</c> received
    /// <c>importedModules</c>, built every other index from it, and called
    /// <c>RewriteModule(module)</c> — so every emitted verify row was lowered
    /// against a scope with no imports in it. A row matching an imported Boolean
    /// alias got the fallback #602 exists to remove, and a row matching an
    /// imported union emitted bare patterns (#638 review G1).
    /// <para>
    /// DERIVED, not enumerated, on both sides: the callers are every method in
    /// the two scanned assemblies that takes a module set of its own, and the
    /// callees are the same <see cref="RebuildingApis"/> fixed point. The rule
    /// is then mechanical — if you hold a closure, hand it over.
    /// </para>
    /// <para>
    /// WHAT IT CANNOT SEE, same limits as its sibling: a null arriving in a
    /// local rather than as <c>ldnull</c>, an argument computed across a branch
    /// join, and — deliberately — a caller that holds no module set at all,
    /// which has nothing to hand over and is the honest single-module entry
    /// point (snapshot tests, the convenience overloads).
    /// </para>
    /// </summary>
    /// <summary>
    /// Edges where handing over the module set is DELIBERATELY declined, each
    /// with the reason. A narrowing is a design decision the gate cannot read,
    /// so it is written here rather than silently tolerated — and per AGENTS.md
    /// every reason expires when the callee's contract moves.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> DeliberateNarrowings =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RewriteModuleCore -> VariantDomains.BuildIndex"] =
                "the ANALYSIS path (symbols is not null) deliberately builds the module's own "
                + "variant domains only. SemanticAnalyzer began passing the module set for the "
                + "ALIAS scope's sake (#602 review round 6), and the narrowing that used to fall "
                + "out of an absent allModules is made explicit at that call rather than riding in "
                + "on an unrelated parameter becoming populated; widening it is a separate change "
                + "with its own measurement burden. The code-gen branch beside it DOES pass the set",
        };

    [Fact]
    public void DeliberateNarrowings_AreStillReachable()
    {
        // Non-vacuity in the other direction: an exception whose edge no longer
        // exists is a stale claim, and would hide the next instance behind a
        // name nobody re-reads. Asserted by re-running the scan with the
        // allow-list OFF and requiring every entry to appear.
        var apis = RebuildingApis().ToDictionary(Id, m => m);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assembly in new[] { typeof(UfcsRewriter).Assembly, typeof(TraceCoverageChecker).Assembly })
        {
            foreach (var type in assembly.GetTypes())
            {
                foreach (var method in type.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (!HoldsAModuleSet(method, type)) continue;
                    foreach (var (target, args) in CallSiteArguments(method, apis))
                    {
                        if (Id(method) == Id(target)) continue;
                        if (args[ModuleSetParameter(target)] != Arg.NullLiteral) continue;
                        seen.Add($"{method.Name} -> {target.DeclaringType!.Name}.{target.Name}");
                    }
                }
            }
        }

        var stale = DeliberateNarrowings.Keys.Where(k => !seen.Contains(k)).ToList();
        Assert.True(stale.Count == 0,
            "A deliberate-narrowing exception names an edge that no longer exists — delete it:\n  "
            + string.Join("\n  ", stale.OrderBy(s => s, StringComparer.Ordinal)));
    }

    [Fact]
    public void NoModuleSetHolder_CallsARebuildingApiWithoutTheModuleSet()
    {
        var apis = RebuildingApis().ToDictionary(Id, m => m);
        Assert.NotEmpty(apis);

        var offenders = new List<string>();
        foreach (var assembly in new[] { typeof(UfcsRewriter).Assembly, typeof(TraceCoverageChecker).Assembly })
        {
            foreach (var type in assembly.GetTypes())
            {
                foreach (var method in type.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    // Only a caller that HOLDS a closure can hand one over. A
                    // lowered iterator/async body holds its parameters as
                    // fields, so ask the method it lowers from as well.
                    if (!HoldsAModuleSet(method, type)) continue;

                    foreach (var (target, args) in CallSiteArguments(method, apis))
                    {
                        if (Id(method) == Id(target)) continue;
                        if (args[ModuleSetParameter(target)] != Arg.NullLiteral) continue;
                        var edge = $"{method.Name} -> {target.DeclaringType!.Name}.{target.Name}";
                        if (DeliberateNarrowings.ContainsKey(edge)) continue;
                        var owner = type.DeclaringType is null ? "" : type.DeclaringType.Name + ".";
                        offenders.Add(
                            $"{owner}{type.Name}.{method.Name}"
                            + $" -> {target.DeclaringType!.Name}.{target.Name}");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "A method that HOLDS a module set calls a closure-consuming API with no module set, so "
            + "the callee falls back to the single module — not cheaper work, a starved answer "
            + "(#638 review G1). Pass the closure the caller already holds:\n  "
            + string.Join("\n  ", offenders.OrderBy(o => o, StringComparer.Ordinal)));
    }

    /// <summary>
    /// Whether <paramref name="method"/> can reach a module set: its own
    /// parameters, or — for a compiler-generated iterator/async body — the
    /// parameters of the method that lowers to it, which it holds as fields.
    /// </summary>
    private static bool HoldsAModuleSet(MethodBase method, Type declaring)
    {
        if (ModuleSetParameter(method) >= 0) return true;
        if (!declaring.Name.StartsWith('<')) return false;
        return declaring
            .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Any(f => f.FieldType == typeof(IReadOnlyList<ModuleDecl>));
    }

    /// <summary>What an argument slot is known to hold at a call site.</summary>
    private enum Arg { Unknown, NullLiteral, NotNullLiteral }

    /// <summary>
    /// Every call in <paramref name="method"/> to one of <paramref name="targets"/>,
    /// with what each argument slot provably is. Straight-line abstract
    /// interpretation of the IL stack: <c>ldnull</c> is the only value tracked,
    /// and any join point (a branch target) resets the stack, so a slot the walk
    /// cannot follow reads <see cref="Arg.Unknown"/> and is never reported.
    /// Determine positively, or decline.
    /// </summary>
    private static IEnumerable<(MethodInfo Target, Arg[] Args)> CallSiteArguments(
        MethodBase method, Dictionary<(Module Module, int Token), MethodInfo> targets)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { yield break; }

        var joins = BranchTargets(il);
        var module = method.Module;
        var stack = new List<Arg>();
        foreach (var (offset, op, token) in WalkIl(il))
        {
            if (joins.Contains(offset)) stack.Clear();

            MethodBase? callee = null;
            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            {
                try { callee = module.ResolveMethod(token); }
                catch (ArgumentException) { stack.Clear(); continue; }
            }

            var pop = PopCount(op, callee);
            var push = PushCount(op, callee);
            if (pop < 0 || push < 0) { stack.Clear(); continue; }

            var popped = new Arg[pop];
            for (var i = pop - 1; i >= 0; i--)
            {
                popped[i] = stack.Count > 0 ? stack[^1] : Arg.Unknown;
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
            }

            if (callee is MethodInfo hit && targets.TryGetValue(Id(hit), out var api)
                && hit.IsStatic && op != OpCodes.Newobj)
            {
                yield return (api, popped);
            }

            for (var i = 0; i < push; i++)
                stack.Add(op == OpCodes.Ldnull ? Arg.NullLiteral : Arg.NotNullLiteral);
        }
    }

    private static int PopCount(OpCode op, MethodBase? callee) => op.StackBehaviourPop switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi
            or StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8
            or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi
            or StackBehaviour.Popref_popi_popi8 or StackBehaviour.Popref_popi_popr4
            or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref => 3,
        StackBehaviour.Varpop when callee is not null =>
            callee.GetParameters().Length
            + (op != OpCodes.Newobj && !callee.IsStatic ? 1 : 0),
        _ => -1, // ret / calli / anything unmodelled: the walk declines
    };

    private static int PushCount(OpCode op, MethodBase? callee) => op.StackBehaviourPush switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8
            or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
        StackBehaviour.Push1_push1 => 2,
        StackBehaviour.Varpush when op == OpCodes.Newobj => 1,
        StackBehaviour.Varpush when callee is MethodInfo m => m.ReturnType == typeof(void) ? 0 : 1,
        StackBehaviour.Varpush when callee is ConstructorInfo => 0,
        _ => -1,
    };

    /// <summary>Offsets any branch lands on — the joins the walk resets at.</summary>
    private static HashSet<int> BranchTargets(byte[] il)
    {
        var targets = new HashSet<int>();
        var pos = 0;
        while (pos < il.Length)
        {
            var start = pos;
            var first = il[pos++];
            var op = first == 0xFE ? TwoByteOps[il[pos++]] : OneByteOps[first];
            var size = OperandSize(op.OperandType, il, pos);
            var next = pos + size;
            switch (op.OperandType)
            {
                case OperandType.ShortInlineBrTarget:
                    targets.Add(next + (sbyte)il[pos]);
                    break;
                case OperandType.InlineBrTarget:
                    targets.Add(next + BitConverter.ToInt32(il, pos));
                    break;
                case OperandType.InlineSwitch:
                    var count = BitConverter.ToInt32(il, pos);
                    for (var i = 0; i < count; i++)
                        targets.Add(next + BitConverter.ToInt32(il, pos + 4 + (4 * i)));
                    break;
                default:
                    break;
            }
            _ = start;
            pos = next;
        }
        return targets;
    }

    private static bool Calls(MethodBase method, HashSet<(Module Module, int Token)> targets)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { return false; }

        var module = method.Module;
        foreach (var (_, op, token) in WalkIl(il))
        {
            if (op != OpCodes.Call && op != OpCodes.Callvirt) continue;
            MethodBase? target;
            try { target = module.ResolveMethod(token); }
            catch (ArgumentException) { continue; }
            if (target is not null && targets.Contains(Id(target))) return true;
        }
        return false;
    }

    private static IEnumerable<(Module Module, int Token)> CalleeIds(MethodBase method)
    {
        byte[] il;
        try { il = method.GetMethodBody()?.GetILAsByteArray() ?? []; }
        catch (InvalidOperationException) { yield break; }

        var module = method.Module;
        foreach (var (_, op, token) in WalkIl(il))
        {
            if (op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Newobj
                && op != OpCodes.Ldftn) continue;
            MethodBase? target;
            try { target = module.ResolveMethod(token); }
            catch (ArgumentException) { continue; }
            if (target is not null) yield return Id(target);
        }
    }

    private static IEnumerable<(int Offset, OpCode Op, int Token)> WalkIl(byte[] il)
    {
        var pos = 0;
        while (pos < il.Length)
        {
            var offset = pos;
            var first = il[pos++];
            var op = first == 0xFE ? TwoByteOps[il[pos++]] : OneByteOps[first];
            var token = 0;
            var size = OperandSize(op.OperandType, il, pos);
            if (size == 4 && Emits4ByteToken(op.OperandType))
                token = BitConverter.ToInt32(il, pos);
            pos += size;
            yield return (offset, op, token);
        }
    }

    private static bool Emits4ByteToken(OperandType t) => t is
        OperandType.InlineType or OperandType.InlineField or OperandType.InlineMethod
        or OperandType.InlineTok or OperandType.InlineString or OperandType.InlineSig;

    private static int OperandSize(OperandType type, byte[] il, int pos) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI
            or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString
            or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, pos)),
        _ => throw new NotSupportedException($"Unhandled operand type {type}."),
    };

    private static readonly Dictionary<byte, OpCode> OneByteOps = BuildOpcodeMap(twoByte: false);
    private static readonly Dictionary<byte, OpCode> TwoByteOps = BuildOpcodeMap(twoByte: true);

    private static Dictionary<byte, OpCode> BuildOpcodeMap(bool twoByte)
    {
        var map = new Dictionary<byte, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            var value = (ushort)op.Value;
            if (((value & 0xFF00) == 0xFE00) != twoByte) continue;
            map[(byte)(value & 0xFF)] = op;
        }
        return map;
    }
}
