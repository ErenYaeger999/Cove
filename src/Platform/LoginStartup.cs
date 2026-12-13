using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Cove;

// Keep one per-user shortcut visible to Explorer. A Run value written by a
// packaged launcher can be visible to its children alone.
internal sealed class LoginStartup(string folder, string executable, Func<string?> readRun,
    Action<string> removeRun, bool runAllowed, bool shortcutAllowed)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string FileName = "Cove.lnk", Arguments = "--startup";
    private string PathToLink => Path.Combine(folder, FileName);
    private string Command => $"\"{executable}\" {Arguments}";

    // StartupApproved is an Explorer implementation detail. Never write it
    // or assume an unrecognized setting is permission to migrate.
    internal static bool Allowed(object? value) => value == null ||
        (value is byte[] { Length: >= 4 } bytes && BitConverter.ToUInt32(bytes) is 2 or 6);

    private static bool Approved(string group, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Approval + group);
        return Allowed(key?.GetValue(name));
    }

    private static string? LegacyCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("Cove", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    private static void RemoveLegacy(string expected)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue("Cove", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string command &&
            expected.Equals(command, StringComparison.OrdinalIgnoreCase)) key.DeleteValue("Cove", false);
    }

    private static LoginStartup Current() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify),
        Application.ExecutablePath, LegacyCommand, RemoveLegacy, Approved("Run", "Cove"), Approved("StartupFolder", FileName));

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or COMException
        or ArgumentException or InvalidCastException or NotSupportedException or System.Security.SecurityException;

    internal static bool Configured(bool migrate)
    {
        try { return Current().Read(migrate); }
        catch (Exception e) when (Unavailable(e)) { return false; }
    }

    internal static bool Set(bool enabled)
    {
        try { return Current().Write(enabled); }
        catch (Exception e) when (Unavailable(e)) { return false; }
    }

    private bool OwnRun => Command.Equals(readRun(), StringComparison.OrdinalIgnoreCase);

    private bool OwnLink(string file) => File.Exists(file) &&
        (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0 &&
        TaskbarPins.Describe(file, null) is { Arguments: Arguments } target &&
        executable.Equals(target.Executable, StringComparison.OrdinalIgnoreCase);

    internal bool Read(bool migrate)
    {
        // A saved preference by itself may belong to another portable copy,
        // or outlive a startup item the user deleted from Windows.
        bool legacy = runAllowed && OwnRun;
        if (legacy && migrate && shortcutAllowed)
        {
            try { if (Write(true)) return true; }
            catch (Exception e) when (Unavailable(e)) { /* Preserve the old registration. */ }
        }
        return legacy || (shortcutAllowed && Path.IsPathFullyQualified(folder) && OwnLink(PathToLink));
    }

    internal bool Write(bool enabled)
    {
        if (!Path.IsPathFullyQualified(folder)) return false;
        if (enabled)
        {
            if (!shortcutAllowed || (readRun() != null && (!runAllowed || !OwnRun))) return false;
            if (!File.Exists(PathToLink))
            {
                Directory.CreateDirectory(folder);
                string temp = Path.Combine(Path.GetTempPath(), $"Cove-{Guid.NewGuid():N}.lnk");
                try
                {
                    CreateShortcut(temp);
                    if (!OwnLink(temp)) return false;
                    File.Move(temp, PathToLink); // Never replace another copy's shortcut.
                }
                finally { File.Delete(temp); }
            }
            if (!OwnLink(PathToLink)) return false;
        }
        else if (OwnLink(PathToLink)) File.Delete(PathToLink);

        // Retire a matching Run value only after the new link is verified.
        if (OwnRun) removeRun(Command);
        return !OwnRun && OwnLink(PathToLink) == enabled;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(nint buffer, int count, nint data, uint flags);
        void GetIDList(out nint id);
        void SetIDList(nint id);
        void GetDescription(nint buffer, int count);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetWorkingDirectory(nint buffer, int count);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetArguments(nint buffer, int count);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetHotkey(out ushort key);
        void SetHotkey(ushort key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation(nint buffer, int count, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    private void CreateShortcut(string file)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(executable);
            link.SetArguments(Arguments);
            link.SetWorkingDirectory(Path.GetDirectoryName(executable)!);
            ((IPersistFile)link).Save(file, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }
}
