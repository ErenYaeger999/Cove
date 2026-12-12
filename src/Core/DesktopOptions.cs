using Microsoft.Win32;
using System.IO;
using System.Text.Json;

namespace Cove;

internal sealed record DesktopOptions
{
    internal const int SizeLimit = 65536;
    // Installed and portable copies can use different versions of the same
    // settings file. Preserve keys that this copy does not yet understand.
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
    public bool Desktop { get; init; } = true;
    public bool DockAutoHide { get; init; }
    public bool AllScreens { get; init; } = true;
    public bool HideTaskbar { get; init; }
    public bool StartOnLogin { get; init; }
    public bool AutoCheckUpdates { get; init; }
    public bool ClickToShowDesktop { get; init; }
    public bool TaskViewHotCorner { get; init; }
    public Finish Material { get; init; }
    public int SizeMode { get; init; } = 1;
    public bool Zoom { get; init; } = true;
    public bool Animate { get; init; } = true;
    public bool MenuBar { get; init; } = true;
    public string? WallpaperPath { get; init; }

    internal static string Location => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Cove", "desktop.json");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string Launch => $"\"{Application.ExecutablePath}\" --startup";

    internal static bool StartupConfigured()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue("Cove") as string, Launch, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (Recoverable(e)) { return false; }
    }

    internal static bool SetStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue("Cove", Launch);
            else if (StartupConfigured()) key.DeleteValue("Cove", false);
            return StartupConfigured() == enabled;
        }
        catch (Exception e) when (Recoverable(e)) { return false; }
    }

    private static bool Recoverable(Exception e) => e is IOException or UnauthorizedAccessException
        or ArgumentException or System.Security.SecurityException or JsonException;

    internal static DesktopOptions Read(string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length < SizeLimit &&
                JsonSerializer.Deserialize<DesktopOptions>(File.ReadAllBytes(path)) is { } data)
                return data with
                {
                    Material = Enum.IsDefined(data.Material) ? data.Material : Finish.Clear,
                    SizeMode = Math.Clamp(data.SizeMode, 0, 2),
                    WallpaperPath = data.WallpaperPath is { Length: > 0 } p && Path.IsPathFullyQualified(p) ? p : null
                };
        }
        catch (Exception e) when (Recoverable(e)) { }
        return new();
    }

    internal bool Write(string path)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(this);
            if (bytes.Length >= SizeLimit) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
            return true;
        }
        catch (Exception e) when (Recoverable(e))
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (Recoverable(cleanup)) { }
            return false;
        }
    }
}

internal sealed partial class Scene
{
    internal DesktopOptions Options { get; private set; } = new() { Desktop = false };
    private static PanelMotion VisibleBar()
    {
        var motion = new PanelMotion { Target = 1 };
        motion.Snap();
        return motion;
    }
    internal readonly PanelMotion DockReveal = VisibleBar();
    internal bool Sliding => DockReveal.Moving;
    internal void RevealDock(bool dock, float dt)
    {
        DockReveal.Target = dock ? 1 : 0;
        if (State.Animate) DockReveal.Advance(dt);
        else DockReveal.Snap();
    }

    internal void ApplyOptions(DesktopOptions options)
    {
        bool reset = State.Material != options.Material || State.SizeMode != options.SizeMode || Options.Desktop != options.Desktop;
        bool repaint = State.Zoom != options.Zoom || State.Animate != options.Animate || State.MenuBar != options.MenuBar;
        var focus = Focused;
        Options = options;
        State.Material = options.Material;
        State.SizeMode = options.SizeMode;
        State.Zoom = options.Zoom;
        State.Animate = options.Animate;
        State.MenuBar = options.MenuBar;
        if (!State.Animate) State.Advance(0);
        if (reset) InvalidateMaterial();
        else if (builtPane is Pane.Desktop or Pane.Gestures or Pane.Updates || (repaint && IsSettings(builtPane))) ResetPanel();
        if (Wall != null && HasPanel && panel == null) PreparePanel(State.Panel, State.Selected);
        if (focus != Command.None && HasPanel) keyboard = buttons.FindIndex(b => b.action == focus);
    }
}
