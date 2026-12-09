using System.Reflection;
using System.Reflection.Emit;
using BenchmarkDotNet.Attributes;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class EnumAliasTextBenchmarks
{
    private Enum[] _values = [];

    [Params(1, 64, 1024)]
    public int TypeCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("AliasLookup_" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("Aliases");
        var aliasConstructor = typeof(TrulicEnumAliasAttribute).GetConstructor([typeof(string)])!;
        var expected = Enumerable.Range(0, TypeCount).Select(index => "wire_" + index).ToArray();
        _values = new Enum[TypeCount];
        for (var index = 0; index < TypeCount; index++)
        {
            var type = module.DefineEnum("Value" + index, TypeAttributes.Public, typeof(int));
            type.DefineLiteral("First", 0).SetCustomAttribute(new CustomAttributeBuilder(aliasConstructor, [expected[index]]));
            _values[index] = (Enum)Enum.ToObject(type.CreateTypeInfo()!.AsType(), 0);
        }
        if (_values.Select(value => value.GetType()).Distinct().Count() != TypeCount ||
            _values.Select(value => value.GetHashCode()).Distinct().Count() != 1 ||
            !_values.Select(TrulicEnumAliasAttribute.TextOf).SequenceEqual(expected))
            throw new InvalidOperationException("Enum lookup fixture changes its distinct types, shared hashes, or complete aliases.");
    }

    [Benchmark]
    public int TextOfAll()
    {
        var length = 0;
        foreach (var value in _values)
            length += TrulicEnumAliasAttribute.TextOf(value).Length;
        return length;
    }
}
