using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Trulic.Runtime;

[SuppressMessage("Security", "CA5392", Justification = "The loader selects the operating system ICU module by its host-defined name.")]
[SuppressMessage("Interoperability", "CA2101", Justification = "ICU and loader entry points consume UTF-8 or ANSI symbol names as declared at each seam.")]
internal sealed class HostIcu
{
    private const int LocaleValid = 1;
    private const string MacIcuPath = "/usr/lib/libicucore.dylib";
    private static readonly string[] RequiredExports =
    [
        "ucol_open", "ucol_close", "ucol_strcoll", "ucol_getLocaleByType",
        "uloc_forLanguageTag", "ucol_getFunctionalEquivalent",
        "ucol_getKeywordValuesForLocale", "uenum_next", "uenum_close",
    ];
    private static readonly Lazy<HostIcu> Loaded = new Lazy<HostIcu>(Load, true);
    private readonly IntPtr _module;
    private readonly OpenDelegate _open;
    private readonly CloseDelegate _close;
    private readonly CompareDelegate _compare;
    private readonly GetLocaleDelegate _getLocale;
    private readonly ForLanguageTagDelegate _forLanguageTag;
    private readonly GetFunctionalEquivalentDelegate _functionalEquivalent;
    private readonly KeywordValuesDelegate _keywordValues;
    private readonly EnumerationNextDelegate _enumerationNext;
    private readonly EnumerationCloseDelegate _enumerationClose;

    private HostIcu(IntPtr module, string suffix)
    {
        _module = module;
        _open = Bind<OpenDelegate>("ucol_open" + suffix);
        _close = Bind<CloseDelegate>("ucol_close" + suffix);
        _compare = Bind<CompareDelegate>("ucol_strcoll" + suffix);
        _getLocale = Bind<GetLocaleDelegate>("ucol_getLocaleByType" + suffix);
        _forLanguageTag = Bind<ForLanguageTagDelegate>("uloc_forLanguageTag" + suffix);
        _functionalEquivalent = Bind<GetFunctionalEquivalentDelegate>("ucol_getFunctionalEquivalent" + suffix);
        _keywordValues = Bind<KeywordValuesDelegate>("ucol_getKeywordValuesForLocale" + suffix);
        _enumerationNext = Bind<EnumerationNextDelegate>("uenum_next" + suffix);
        _enumerationClose = Bind<EnumerationCloseDelegate>("uenum_close" + suffix);
    }

    internal static HostIcu Instance => Loaded.Value;

    internal static IReadOnlyList<string> RequiredExportsForTests(bool windows, string? linuxPath)
    {
        var suffix = windows ? string.Empty : LinuxSuffix(linuxPath ?? string.Empty);
        var names = new string[RequiredExports.Length];
        for (var i = 0; i < names.Length; i++) names[i] = RequiredExports[i] + suffix;
        return names;
    }

    internal static IDisposableComparer CreateNativeOrderingForTests(
        IntPtr handle,
        Func<IntPtr, IntPtr, int, IntPtr, int, int> compare,
        Action<IntPtr> close) =>
        new IcuComparer(
            new SafeCollator(handle, value => close(value)),
            (value, left, leftLength, right, rightLength) =>
                compare(value, left, leftLength, right, rightLength));

    internal IComparer<string> Open(string identifier)
    {
        if (identifier.Length == 0) throw Invalid(identifier, "the identifier is empty");
        var locale = ConvertTag(identifier, out var requestedKeyword);
        ValidateAvailability(identifier, locale, requestedKeyword);

        var status = 0;
        var collator = _open(locale, ref status);
        if (collator == IntPtr.Zero || status > 0)
            throw Invalid(identifier, "the host ICU cannot open the requested order");
        var handle = new SafeCollator(collator, _close);
        try
        {
            status = 0;
            var valid = Marshal.PtrToStringAnsi(_getLocale(handle.DangerousGetHandle(), LocaleValid, ref status));
            if (status > 0 || string.IsNullOrEmpty(valid)
                || string.Equals(valid, "root", StringComparison.OrdinalIgnoreCase)
                   && !IsRootInheritingLocale(locale))
                throw Invalid(identifier, "the host ICU silently selected the root order");
            return new IcuComparer(handle, _compare);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private string ConvertTag(string identifier, out string? keyword)
    {
        var input = Encoding.UTF8.GetBytes(identifier + "\0");
        var output = Marshal.AllocHGlobal(256);
        try
        {
            var status = 0;
            int parsed;
            var length = _forLanguageTag(input, output, 256, out parsed, ref status);
            if (status > 0 || length <= 0 || parsed != input.Length - 1)
                throw Invalid(identifier, "the identifier is malformed");
            var locale = Marshal.PtrToStringAnsi(output, length)!;
            keyword = RequestedKeyword(locale);
            return locale;
        }
        finally
        {
            Marshal.FreeHGlobal(output);
        }
    }

    private void ValidateAvailability(string identifier, string locale, string? keyword)
    {
        var output = Marshal.AllocHGlobal(256);
        try
        {
            var status = 0;
            byte available;
            var length = _functionalEquivalent(output, 256, "collation", locale, out available, ref status);
            var equivalent = status <= 0 && length > 0 ? Marshal.PtrToStringAnsi(output, length) : null;
            if (status > 0 || string.IsNullOrEmpty(equivalent))
                throw Invalid(identifier, "the host ICU cannot resolve the identifier");
            if (available == 0 && string.Equals(equivalent, "root", StringComparison.OrdinalIgnoreCase))
                throw Invalid(identifier, "the locale is unavailable on this host");
            if (keyword is not null && !SupportsKeyword(locale, keyword))
                throw Invalid(identifier, $"the collation keyword '{keyword}' is unavailable on this host");
        }
        finally
        {
            Marshal.FreeHGlobal(output);
        }
    }

    private bool SupportsKeyword(string locale, string keyword)
    {
        var status = 0;
        var values = _keywordValues("collation", locale, 0, ref status);
        if (values == IntPtr.Zero || status > 0) return false;
        try
        {
            while (true)
            {
                int length;
                status = 0;
                var value = _enumerationNext(values, out length, ref status);
                if (value == IntPtr.Zero || status > 0) return false;
                if (length == 0) return false;
                if (string.Equals(Marshal.PtrToStringAnsi(value, length), keyword, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        finally
        {
            _enumerationClose(values);
        }
    }

    private static string? RequestedKeyword(string locale)
    {
        var marker = locale.IndexOf('@');
        if (marker < 0) return null;
        foreach (var assignment in locale.Substring(marker + 1).Split(';'))
        {
            var separator = assignment.IndexOf('=');
            if (separator > 0
                && string.Equals(assignment.Substring(0, separator), "collation", StringComparison.OrdinalIgnoreCase))
                return assignment.Substring(separator + 1);
        }
        return null;
    }

    private static bool IsRootInheritingLocale(string locale) =>
        locale.StartsWith("en", StringComparison.OrdinalIgnoreCase);

    private T Bind<T>(string name) where T : class
    {
        var address = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? GetProcAddress(_module, name)
            : Dlsym(_module, name);
        if (address == IntPtr.Zero)
            throw new PlatformNotSupportedException($"The host ICU export '{name}' is unavailable.");
        return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
    }

    private static HostIcu Load()
    {
        if (InvariantGlobalizationEnabled())
            throw new PlatformNotSupportedException("Collation is unavailable in invariant globalization mode.");
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var module = LoadLibrary("icu.dll");
            if (module == IntPtr.Zero) throw new PlatformNotSupportedException("The host ICU library is unavailable.");
            return new HostIcu(module, string.Empty);
        }
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            _ = CultureInfo.GetCultureInfo("en").CompareInfo.Compare("a", "b", CompareOptions.None);
            var path = FindLinuxIcu();
            var module = Dlopen(path, 2);
            if (module == IntPtr.Zero) throw new PlatformNotSupportedException("The host ICU library cannot be opened.");
            return new HostIcu(module, LinuxSuffix(path));
        }
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            // .NET loads the same library. It exists only in the dyld shared cache, so a file check on the path fails; its exports carry no version suffix.
            var module = Dlopen(MacIcuPath, 2);
            if (module == IntPtr.Zero) throw new PlatformNotSupportedException("The host ICU library cannot be opened.");
            return new HostIcu(module, string.Empty);
        }
        throw new PlatformNotSupportedException("Collation requires a Windows, Linux, or macOS host ICU library.");
    }

    private static bool InvariantGlobalizationEnabled()
    {
        if (AppContext.TryGetSwitch("System.Globalization.Invariant", out var configured) && configured)
            return true;
        var environment = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT");
        return string.Equals(environment, "1", StringComparison.Ordinal)
            || bool.TryParse(environment, out var enabled) && enabled;
    }

    private static string FindLinuxIcu()
    {
        string? found = null;
        DlIterateCallback callback = (info, _, __) =>
        {
            var name = Marshal.ReadIntPtr(info, IntPtr.Size);
            var path = name == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(name);
            if (path is not null && Regex.IsMatch(path, @"libicui18n\.so\.\d+"))
            {
                found = path;
                return 1;
            }
            return 0;
        };
        _ = dl_iterate_phdr(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return found ?? throw new PlatformNotSupportedException("The loaded host ICU library cannot be found.");
    }

    private static string LinuxSuffix(string path)
    {
        var match = Regex.Match(path, @"libicui18n\.so\.(\d+)(?:\.|$)");
        if (!match.Success)
            throw new PlatformNotSupportedException("The host ICU library version is unavailable.");
        return "_" + match.Groups[1].Value;
    }

    private static ArgumentException Invalid(string identifier, string reason) =>
        new ArgumentException($"Collation '{identifier}' is unavailable: {reason}.", nameof(identifier));

    internal interface IDisposableComparer : IComparer<string>, IDisposable
    {
    }

    private sealed class IcuComparer : IDisposableComparer
    {
        private readonly SafeCollator _handle;
        private readonly CompareDelegate _compare;
        internal IcuComparer(SafeCollator handle, CompareDelegate compare) { _handle = handle; _compare = compare; }
        public int Compare(string? x, string? y)
        {
            if (x is null) return y is null ? 0 : -1;
            if (y is null) return 1;
            var left = Marshal.StringToHGlobalUni(x);
            var right = Marshal.StringToHGlobalUni(y);
            var added = false;
            try
            {
                _handle.DangerousAddRef(ref added);
                return _compare(_handle.DangerousGetHandle(), left, x.Length, right, y.Length);
            }
            finally
            {
                if (added) _handle.DangerousRelease();
                Marshal.FreeHGlobal(left);
                Marshal.FreeHGlobal(right);
            }
        }

        public void Dispose() => _handle.Dispose();
    }

    private sealed class SafeCollator : SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly CloseDelegate _close;
        internal SafeCollator(IntPtr value, CloseDelegate close) : base(true) { _close = close; SetHandle(value); }
        protected override bool ReleaseHandle() { _close(handle); return true; }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr OpenDelegate([MarshalAs(UnmanagedType.LPStr)] string locale, ref int status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CloseDelegate(IntPtr collator);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CompareDelegate(IntPtr collator, IntPtr left, int leftLength, IntPtr right, int rightLength);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetLocaleDelegate(IntPtr collator, int type, ref int status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ForLanguageTagDelegate(byte[] languageTag, IntPtr locale, int capacity, out int parsedLength, ref int status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetFunctionalEquivalentDelegate(IntPtr result, int capacity, [MarshalAs(UnmanagedType.LPStr)] string keyword, [MarshalAs(UnmanagedType.LPStr)] string locale, out byte available, ref int status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr KeywordValuesDelegate([MarshalAs(UnmanagedType.LPStr)] string keyword, [MarshalAs(UnmanagedType.LPStr)] string locale, byte commonlyUsed, ref int status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr EnumerationNextDelegate(IntPtr enumeration, out int resultLength, ref int status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EnumerationCloseDelegate(IntPtr enumeration);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DlIterateCallback(IntPtr info, IntPtr size, IntPtr data);

    [DllImport("kernel32", EntryPoint = "LoadLibraryW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibrary(string name);
    [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("libc", CallingConvention = CallingConvention.Cdecl)] private static extern int dl_iterate_phdr(DlIterateCallback callback, IntPtr data);
    [DllImport("libdl.so.2", EntryPoint = "dlopen")] private static extern IntPtr dlopen2(string file, int mode);
    [DllImport("libdl", EntryPoint = "dlopen")] private static extern IntPtr dlopen1(string file, int mode);
    [DllImport("libc", EntryPoint = "dlopen")] private static extern IntPtr dlopenC(string file, int mode);
    [DllImport("libdl.so.2", EntryPoint = "dlsym")] private static extern IntPtr dlsym2(IntPtr module, string name);
    [DllImport("libdl", EntryPoint = "dlsym")] private static extern IntPtr dlsym1(IntPtr module, string name);
    [DllImport("libc", EntryPoint = "dlsym")] private static extern IntPtr dlsymC(IntPtr module, string name);

    private static IntPtr Dlopen(string path, int mode)
    {
        try { return dlopen2(path, mode); } catch (DllNotFoundException) { }
        try { return dlopen1(path, mode); } catch (DllNotFoundException) { }
        return dlopenC(path, mode);
    }

    private static IntPtr Dlsym(IntPtr module, string name)
    {
        try { return dlsym2(module, name); } catch (DllNotFoundException) { }
        try { return dlsym1(module, name); } catch (DllNotFoundException) { }
        return dlsymC(module, name);
    }
}
