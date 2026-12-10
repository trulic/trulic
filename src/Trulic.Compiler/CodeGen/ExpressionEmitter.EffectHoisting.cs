using System;
using System.Collections.Generic;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    private bool _intentsBagInScope;
    private IReadOnlyDictionary<string, string>? _ownEmits;
    private HashSet<string>? _visibleEmits;

    internal void SetIntentsBagInScope(bool inScope) => _intentsBagInScope = inScope;

    internal void SetOwnEmits(IReadOnlyDictionary<string, string>? emits) => _ownEmits = emits;
}
