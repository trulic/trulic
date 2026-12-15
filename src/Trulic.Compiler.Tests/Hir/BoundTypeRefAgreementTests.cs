using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Hir;

/// <summary>A reader that spells or checks a written type from its <see cref="BoundTypeRef.Type"/> gets the type a
/// fresh bind of the written node gives, so moving it off the written node keeps its output. The head of a record or
/// map construction and of a record pattern is out: the typing gives it the type its context makes, such as the union
/// of a case or the type arguments of a bare <c>Map</c>, where a fresh bind of the written name gives none.</summary>
public sealed class BoundTypeRefAgreementTests
{
    [Fact]
    public void Every_bound_type_reference_of_the_corpus_has_the_type_a_fresh_bind_gives()
    {
        var failures = new SortedSet<string>(StringComparer.Ordinal);
        var compared = 0;
        foreach (var group in SyntaxTreeTests.Corpus()
                     .GroupBy(entry => entry.Name.Contains('#') ? entry.Name : Path.GetDirectoryName(entry.Name) ?? ""))
        {
            var parsed = group.Select(entry => TrulicParser.TryParseWithTree(entry.Source).Module).OfType<ModuleDecl>().ToList();
            if (parsed.Count == 0)
                continue;
            foreach (var module in SemanticAnalyzer.Analyze(parsed).Hir)
            {
                var heads = new HashSet<BoundTypeRef>(ReferenceEqualityComparer.Instance);
                foreach (var node in module.AllNodes())
                {
                    if (node is BoundRecord { Written: var record })
                        heads.Add(record);
                    else if (node is BoundMap { Written: var map })
                        heads.Add(map);
                    else if (node is BoundRecordPattern { Head: { } head })
                        heads.Add(head);
                }
                foreach (var typeRef in module.AllNodes().OfType<BoundTypeRef>().Where(typeRef => !heads.Contains(typeRef)))
                {
                    compared++;
                    var fresh = module.Analysis.BindType(typeRef.WrittenType);
                    var agrees = (typeRef.Type, fresh) switch
                    {
                        (null, null) => true,
                        ({ } held, { } bound) => ModuleAnalysis.SameType(held, bound) && held.Name.Format() == bound.Name.Format(),
                        _ => false,
                    };
                    if (!agrees)
                        failures.Add($"{group.Key} {module.Name} {typeRef.Location}: {typeRef.Spelling} holds "
                            + $"{typeRef.Type?.Name.Format() ?? "nothing"}, a fresh bind gives {fresh?.Name.Format() ?? "nothing"}");
                }
            }
        }
        Assert.True(compared > 1000, $"only {compared} type references");
        Assert.True(failures.Count == 0, $"{failures.Count} of {compared} disagree:\n" + string.Join("\n", failures));
    }
}
