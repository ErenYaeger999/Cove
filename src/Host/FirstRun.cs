using System.IO;

namespace Cove;

internal static class FirstRun
{
    internal static bool TryBegin(ref string? mode) => TryBegin(ref mode, DesktopOptions.Location, () =>
    {
        using var welcome = new WelcomeDialog();
        return welcome.ShowDialog();
    }, () => MessageBox.Show("无法保存偏好。本次仍可试用，下次启动将再次显示引导。", "Cove",
        MessageBoxButtons.OK, MessageBoxIcon.Warning));

    internal static bool TryBegin(ref string? mode, string path, Func<DialogResult> choose, Action warn)
    {
        if (mode != null || File.Exists(path)) return true;
        var choice = choose();
        if (choice is not (DialogResult.OK or DialogResult.Retry)) return false;
        var options = new DesktopOptions { Desktop = choice == DialogResult.OK };
        mode = options.Desktop ? "--desktop" : "--preview";
        if (!options.Write(path)) warn();
        return true;
    }
}
