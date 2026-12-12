using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Cove;

internal sealed record AppLink(string Name, string Launch, string? Executable, string? AppId, string? Arguments = null)
{
    internal bool HiddenInDock { get; init; }
    internal string? LocalId { get; init; }
}

internal static class TaskbarPins
{
    private const string Taskband = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
    private const string Apps = @"shell:AppsFolder\";
    private static readonly Guid AppsFolder = new("4234d49b-0245-4df3-b780-3893943456e1");
    private static readonly Guid UserPinned = new("1f3427c8-5c10-4210-aa03-2ee45287d668");

    internal static IReadOnlyList<AppLink> Read()
    {
        var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (Path.IsPathFullyQualified(root))
            {
                string dir = Path.Combine(root, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*.lnk"))
                    if ((file.Attributes & FileAttributes.ReparsePoint) == 0)
                        links[file.Name] = file.FullName;
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { }

        var pins = new List<AppLink>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path, string? expectedId = null)
        {
            if (!seen.Add(path)) return;
            try
            {
                if (Describe(path, expectedId) is { } pin) pins.Add(pin);
            }
            catch (Exception ex) when (Unavailable(ex)) { }
        }

        bool complete = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Taskband);
            if (key?.GetValue("Favorites") is byte[] { Length: > 0 and <= 1048576 } bytes)
            {
                var order = Parse(bytes);
                complete = order != null;
                foreach (var (id, name) in order ?? [])
                {
                    if (id != null) Add(Apps + id, id);
                    else if (name != null && links.TryGetValue(name, out string? file)) Add(file);
                    else complete = false;
                }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { }
        // Unknown Windows layout or restricted registry. Keep verified local shortcuts.
        if (!complete)
            foreach (string path in links.Values.Order(StringComparer.OrdinalIgnoreCase)) Add(path);
        return pins;
    }

    private static bool Unavailable(Exception ex) => ex is IOException or COMException or UnauthorizedAccessException
        or System.Security.SecurityException;

    // Favorites is private Explorer data. Treat it as an ordering hint, never pass a
    // registry-supplied PIDL to native code or turn a filename from it into a path.
    private static List<(string? Id, string? Name)>? Parse(ReadOnlySpan<byte> data)
    {
        var order = new List<(string?, string?)>();
        while (data.Length > 1)
        {
            if (data.Length < 6 || data[0] != 0 || order.Count >= 512) return null;
            int size = BinaryPrimitives.ReadInt32LittleEndian(data[1..]);
            if (size < 6 || size > data.Length - 6) return null;
            var pidl = data.Slice(5, size);
            data = data[(5 + size)..];
            Guid root = Word(pidl) >= 20 && pidl.Length >= 22 && pidl[2] == 0x1f
                ? new Guid(pidl.Slice(4, 16)) : Guid.Empty;
            ReadOnlySpan<byte> last = default;
            while (pidl.Length > 2)
            {
                int length = Word(pidl);
                if (length < 3 || length > pidl.Length - 2) return null;
                last = pidl[..length];
                pidl = pidl[length..];
            }
            if (pidl.Length != 2 || Word(pidl) != 0) return null;
            order.Add(root == AppsFolder ? (AppId(last), null) :
                root == UserPinned ? (null, Shortcut(last)) : default);
        }
        return data is [0xff] ? order : null;
    }

    private static int Word(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(data);

    internal static bool ValidId(string? id) => id is { Length: > 0 and <= 128 } and not ("." or "..")
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '!');

    private static string? AppId(ReadOnlySpan<byte> item)
    {
        if (item.Length < 12 || !item.Slice(6, 4).SequenceEqual("APPS"u8)) return null;
        int offset = Word(item[^2..]);
        if (offset != 6 + Word(item[4..]) || offset < 10) return null;
        while (offset <= item.Length - 10)
        {
            var block = item[offset..];
            int size = Word(block);
            if (size < 10 || size > block.Length) return null;
            if (BinaryPrimitives.ReadUInt32LittleEndian(block[4..]) == 0xbeef001d)
            {
                if (size is < 16 or > 270 || (size & 1) != 0 || Word(block[8..]) != 2 ||
                    Word(block[(size - 4)..]) != 0) return null;
                string id = Encoding.Unicode.GetString(block.Slice(10, size - 14));
                return ValidId(id) ? id : null;
            }
            offset += size;
        }
        return null;
    }

    private static string? Shortcut(ReadOnlySpan<byte> item)
    {
        // File item, version 9 long-name extension on Windows 11.
        if (item.Length < 52 || item[2] != 0x32) return null;
        int offset = Word(item[^2..]);
        if (offset < 14 || offset > item.Length - 50) return null;
        var block = item[offset..];
        int size = Word(block);
        if (size < 50 || size > block.Length || Word(block[2..]) != 9 ||
            BinaryPrimitives.ReadUInt32LittleEndian(block[4..]) != 0xbeef0004) return null;
        for (int end = 46; end <= size - 4; end += 2)
            if (Word(block[end..]) == 0) return Encoding.Unicode.GetString(block[46..end]);
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Text;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out Variant value);
        [PreserveSig] int SetValue(in PropertyKey key, in Variant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, nint context, uint flags,
        in Guid iid, out IPropertyStore store);
    [DllImport("shell32", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(nint window, in Guid iid, out IPropertyStore store);
    [DllImport("ole32")] private static extern int PropVariantClear(ref Variant value);

    private static readonly PropertyKey DisplayName = new(new("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 10);
    private static readonly PropertyKey ModelId = new(new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
    private static readonly PropertyKey Target = new(new("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
    private static readonly PropertyKey Arguments = new(new("436F2667-14E2-4FEB-B30A-146C53B5B674"), 100);

    // Desktop applications can distinguish profiles at window level even
    // when all windows share the same process and executable.
    internal static string? WindowId(nint window)
    {
        try
        {
            if (SHGetPropertyStoreForWindow(window, typeof(IPropertyStore).GUID, out var store) < 0)
                return null;
            try { return Get(store, ModelId); }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    // SetIDList alone does not persist a window's AppUserModelID.
    internal static bool SetLinkAppId(object link, string id)
    {
        if (!ValidId(id) || link is not IPropertyStore store) return false;
        var value = new Variant { Type = 31, Text = Marshal.StringToCoTaskMemUni(id) };
        try { return store.SetValue(ModelId, value) >= 0 && store.Commit() >= 0; }
        finally { Marshal.FreeCoTaskMem(value.Text); }
    }

    private static string? Get(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(key, out var value) < 0) return null;
        try
        {
            return value.Type == 31 && Marshal.PtrToStringUni(value.Text) is { Length: > 0 } text ? text : null;
        }
        finally { PropVariantClear(ref value); }
    }

    internal static AppLink? Describe(string launch, string? expectedId)
    {
        if (SHGetPropertyStoreFromParsingName(launch, 0, 0, typeof(IPropertyStore).GUID, out var store) < 0)
            return null;
        try
        {
            string? id = Get(store, ModelId);
            if (expectedId != null && !expectedId.Equals(id, StringComparison.OrdinalIgnoreCase)) return null;
            string? name = Get(store, DisplayName);
            if (expectedId == null) name ??= Path.GetFileNameWithoutExtension(launch);
            if (string.IsNullOrWhiteSpace(name)) return null;
            string? exe = Get(store, Target);
            if (id == "Microsoft.Windows.Explorer")
                exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (exe == null || !Path.IsPathFullyQualified(exe) || exe.StartsWith('\\') ||
                !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) exe = null;
            // Shell-only links have no executable. Require a registered app in that case.
            if (expectedId == null && exe == null && (!ValidId(id) || Describe(Apps + id, id) == null))
                return null;
            return new(name, launch, exe, id, Get(store, Arguments));
        }
        finally { Marshal.ReleaseComObject(store); }
    }
}
