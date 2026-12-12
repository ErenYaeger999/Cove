using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Cove;

internal sealed partial class PreviewWindow
{
    private DockApp? CurrentDockTarget(DockApp selected) =>
        scene.Apps.FirstOrDefault(a => a.Key == selected.Key && a.Pin == selected.Pin);

    private void StartAnother(DockApp selected)
    {
        if (CurrentDockTarget(selected) is not { } app || !DockFiles.CanRelaunch(app)) return;
        if (app.Pin != null) { Launch(app.Pin); return; }
        try
        {
            if (DockFiles.Start(app, [])) return;
        }
        catch (Exception ex) when (DockFiles.Unavailable(ex)) { }
        Notice("此应用无法单独启动新实例。");
    }

    private void FileOverDock(object? sender, DragEventArgs e)
    {
        CloseDockPreview();
        var point = PointToClient(new Point(e.X, e.Y));
        var app = DockAt(point);
        e.Effect = DragDropEffects.None;
        if (app == null || (e.AllowedEffect & DragDropEffects.Copy) == 0 ||
            !DockFiles.Accepts(app) || e.Data?.GetDataPresent(DataFormats.FileDrop) != true)
        {
            CancelDockDrag();
            return;
        }
        e.Effect = DragDropEffects.Copy;
        scene.State.TrackPointer(point.X / scene.Scale, point.Y / scene.Scale);
        SetDockTarget(app.Key, true);
    }

    private void FileOntoDock(object? sender, DragEventArgs e)
    {
        e.Effect = DragDropEffects.None;
        try
        {
            var app = DockAt(PointToClient(new Point(e.X, e.Y)));
            if (app == null || !scene.FileTarget || scene.DragTarget != app.Key ||
                (e.AllowedEffect & DragDropEffects.Copy) == 0) return;
            if (e.Data != null && e.Data.TryGetData(DataFormats.FileDrop, out string[]? files) &&
                files.Length > 0 && files.All(f => Path.IsPathFullyQualified(f) && File.Exists(f)) &&
                DockFiles.Start(app, files))
            {
                // Only the target app receives paths. Never authorize moving the originals.
                e.Effect = DragDropEffects.Copy;
                return;
            }
        }
        catch (Exception ex) when (DockFiles.Unavailable(ex)) { }
        finally { CancelDockDrag(); }
        Notice("这个应用未能接收文件。");
    }
}

internal static class DockFiles
{
    internal static bool Unavailable(Exception e) => e is Win32Exception or IOException or
        UnauthorizedAccessException or InvalidOperationException or ArgumentException or COMException or NotSupportedException;

    private static string? Package(DockApp app)
    {
        var id = app.Pin?.AppId ?? app.Windows.FirstOrDefault()?.AppId;
        return id?.Contains('!') == true && TaskbarPins.ValidId(id) ? id : null;
    }

    private static string? ProgramPath(DockApp app)
    {
        string? path = app.Pin?.Executable ?? app.Windows.FirstOrDefault()?.Executable;
        return path != null && Path.IsPathFullyQualified(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? path : null;
    }

    [DllImport("shell32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32")] private static extern nint LocalFree(nint block);

    // A shortcut's native argument string can contain a profile selector, a
    // shell command or a URI template. Only retain explicit profile switches
    // whose values can be separated from the document paths unambiguously.
    private static string[]? ProfileArguments(string arguments)
    {
        if (arguments.IndexOfAny(['\0', '\r', '\n', '%']) >= 0 || arguments.Count(c => c == '"') % 2 != 0)
            return null;
        nint argv = CommandLineToArgvW("app.exe " + arguments, out int count);
        if (argv == 0) return null;
        try
        {
            string Token(int i) => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            var result = new List<string>();
            for (int i = 1; i < count; i++)
            {
                var arg = Token(i);
                int separator = arg.IndexOf('=');
                string option = separator < 0 ? arg : arg[..separator];
                if (option is not ("--profile" or "--profile-directory" or "--user-data-dir" or "-profile" or "-P"))
                    return null;
                result.Add(arg);
                if (separator < 0 && ++i >= count) return null;
                string value = separator < 0 ? Token(i) : arg[(separator + 1)..];
                if (string.IsNullOrWhiteSpace(value) || value[0] == '-' || value.Contains('"')) return null;
                // We don't inherit a shortcut's working directory when handing
                // files to its executable. A relative profile path can change meaning.
                if (option is "--user-data-dir" or "-profile" && !Path.IsPathFullyQualified(value)) return null;
                if (separator < 0) result.Add(value);
            }
            return result.Count > 0 ? result.ToArray() : null;
        }
        finally { LocalFree(argv); }
    }

    // A regular shortcut can still be launched as-is, including unknown
    // arguments. Recreating a known multi-profile target needs a selector.
    internal static bool CanRelaunch(DockApp app) => !app.IsGroup && !app.AmbiguousProfile &&
        ((app.Pin != null && !app.NeedsProfileSelector) || CanStart(app, withFiles: false));

    internal static bool Accepts(DockApp app) => CanStart(app, withFiles: true);

    // A terminal may treat even one literal filename as a command. Store
    // pins can expose only the package identity until a window is running.
    private static bool CommandHost(string? executable, string? package) =>
        package?.StartsWith("Microsoft.WindowsTerminal", StringComparison.OrdinalIgnoreCase) == true ||
        package?.StartsWith("Microsoft.PowerShell", StringComparison.OrdinalIgnoreCase) == true ||
        Path.GetFileName(executable)?.ToLowerInvariant() is "cmd.exe" or "pwsh.exe" or "powershell.exe" or
            "wscript.exe" or "cscript.exe" or "wt.exe" or "windowsterminal.exe" or "wsl.exe";

    private static bool CanStart(DockApp app, bool withFiles)
    {
        if (app.IsGroup || app.AmbiguousProfile) return false;
        var package = Package(app);
        var exe = ProgramPath(app);
        var arguments = app.Pin?.Arguments;
        bool hasArguments = !string.IsNullOrWhiteSpace(arguments);
        if ((withFiles || hasArguments) && CommandHost(exe, package)) return false;
        if (!hasArguments) return !app.NeedsProfileSelector && (package != null || exe != null);
        return package == null && app.Pin?.Executable != null && exe != null &&
            !Path.GetFileName(exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) &&
            ProfileArguments(arguments!) != null;
    }

    internal static ProcessStartInfo FileCommand(string executable, string[] files, string? arguments = null)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (!string.IsNullOrWhiteSpace(arguments))
        {
            var options = ProfileArguments(arguments) ?? throw new ArgumentException("Unsupported shortcut arguments.");
            foreach (var option in options) info.ArgumentList.Add(option);
        }
        // Explorer should reveal the file rather than execute the dropped item.
        if (files.Length > 0 && Path.GetFileName(executable).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            info.ArgumentList.Add("/select,");
            info.ArgumentList.Add(files[0]);
        }
        else foreach (var file in files) info.ArgumentList.Add(file);
        return info;
    }

    internal static bool Start(DockApp app, string[] files)
    {
        if (!CanStart(app, withFiles: files.Length > 0)) return false;
        if (app.Pin is { } pin && pin.Launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            // The link may have been edited after drag-enter or menu creation.
            var link = TaskbarPins.Describe(pin.Launch, null);
            if (link == null || link.AppId != pin.AppId || link.Executable != pin.Executable ||
                link.Arguments != pin.Arguments) return false;
        }
        if (Package(app) is { } id)
        {
            if (files.Length > 0) return ActivateFiles(id, files);
            Process.Start(new ProcessStartInfo(@"shell:AppsFolder\" + id) { UseShellExecute = true })?.Dispose();
            return true;
        }
        if (ProgramPath(app) is not { } executable || !File.Exists(executable)) return false;
        using var process = Process.Start(FileCommand(executable, files, app.Pin?.Arguments));
        return process != null;
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ActivationManager { }
    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication(nint id, nint arguments, uint flags, out uint pid);
        [PreserveSig]
        int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string id, nint files,
            [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint pid);
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint context, out nint item, uint flags, nint attributes);
    [DllImport("shell32", ExactSpelling = true)]
    private static extern int SHCreateShellItemArrayFromIDLists(int count, nint[] items, out nint array);

    private static bool ActivateFiles(string appId, string[] files)
    {
        var items = new nint[files.Length];
        nint array = 0;
        IApplicationActivationManager? manager = null;
        try
        {
            for (int i = 0; i < files.Length; i++)
                if (SHParseDisplayName(files[i], 0, out items[i], 0, 0) < 0) return false;
            if (SHCreateShellItemArrayFromIDLists(items.Length, items, out array) < 0) return false;
            manager = (IApplicationActivationManager)new ActivationManager();
            return manager.ActivateForFile(appId, array, "open", out _) >= 0;
        }
        finally
        {
            if (manager != null) Marshal.ReleaseComObject(manager);
            if (array != 0) Marshal.Release(array);
            foreach (var item in items) if (item != 0) Marshal.FreeCoTaskMem(item);
        }
    }
}
