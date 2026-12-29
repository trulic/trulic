using System;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>Identifies the function or transition behind a production method, including its overload.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TrulicRuleAttribute(string module, string? owner, string key, bool question) : Attribute
{
    public string Module { get; } = module;
    public string? Owner { get; } = owner;
    public string Key { get; } = key;
    public bool Question { get; } = question;
}
