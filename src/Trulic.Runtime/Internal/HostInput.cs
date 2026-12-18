using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>Checks the representation of a host argument before any domain check runs.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IHostInput
{
    void ValidateInput(string parameter);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public static class HostInput
{
    public static void Require<T>(T value, string parameter)
    {
        if (value is null)
            throw new ArgumentNullException(parameter);
        if (value is IHostInput input)
            input.ValidateInput(parameter);
        else if (value is IHeldValues held)
            held.ValidateInput(parameter);
        else if (value is Enum member && !Enum.IsDefined(member.GetType(), member))
            throw new ArgumentOutOfRangeException(parameter);
    }
}
