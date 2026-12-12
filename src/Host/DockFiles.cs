using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Cove;

internal sealed partial class PreviewWindow
{
    private void StartAnother(DockApp app)
    {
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
        scene.State.PointTo(scene.State.IndexAt(point.X / scene.Scale, point.Y / scene.Scale), point.X / scene.Scale);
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
        return id?.Contains('!') == true ? id : null;
    }

    private static string? ProgramPath(DockApp app)
    {
        string? path = app.Pin?.Executable ?? app.Windows.FirstOrDefault()?.Executable;
        return path != null && Path.IsPathFullyQualified(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? path : null;
    }

    internal static bool Accepts(DockApp app) => !app.IsGroup && (Package(app) != null || ProgramPath(app) != null);

    internal static ProcessStartInfo FileCommand(string executable, string[] files)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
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
        if (!Accepts(app)) return false;
        if (Package(app) is { } id)
        {
            if (files.Length > 0) return ActivateFiles(id, files);
            Process.Start(new ProcessStartInfo(@"shell:AppsFolder\" + id) { UseShellExecute = true })?.Dispose();
            return true;
        }
        if (ProgramPath(app) is not { } executable || !File.Exists(executable)) return false;
        using var process = Process.Start(FileCommand(executable, files));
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
