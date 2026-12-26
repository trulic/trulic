using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Trulic.Compiler.Config;

/// <summary>The SHA-256 digests that name the inputs and the outputs of a build, in lower-case hexadecimal.</summary>
public static class Digest
{
    /// <summary>The digest of a text file. A checkout that writes its line ends as CRLF has the same digest.</summary>
    public static string OfText(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        return Of(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));
    }

    public static string Of(byte[] bytes)
    {
        using var sha = SHA256.Create();
        var hex = new StringBuilder(64);
        foreach (var b in sha.ComputeHash(bytes))
            hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return hex.ToString();
    }

    /// <summary>One digest of several texts in their order.</summary>
    public static string OfParts(IEnumerable<string> parts)
    {
        if (parts is null) throw new ArgumentNullException(nameof(parts));
        var all = new StringBuilder();
        foreach (var part in parts)
            all.Append(part).Append('\0');
        return Of(Encoding.UTF8.GetBytes(all.ToString()));
    }
}
