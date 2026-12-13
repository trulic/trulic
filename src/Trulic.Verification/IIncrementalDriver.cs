using System.Collections.Generic;

namespace Trulic.Verification;

public interface IIncrementalDriver : System.IDisposable
{
    void ApplyEdit(string filePath, Trulic.Compiler.Syntax.SourceModule newModule);

    void RemoveModule(string filePath);

    IReadOnlyList<EntryDescriptor> ListEntries();

    IReadOnlyDictionary<string, ulong> CurrentTargetHashes();

    DriverRun ExecuteEntries(
        IEnumerable<EntryDescriptor> requested,
        System.Threading.CancellationToken cancellationToken = default);
}
