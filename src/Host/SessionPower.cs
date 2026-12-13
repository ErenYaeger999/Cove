namespace Cove;

internal sealed partial class DesktopSession
{
    private bool powerPending;

    internal static bool ConfirmPower(PowerAction action, Func<string, bool> ask) => action switch
    {
        PowerAction.SignOut => ask("注销当前账户"),
        PowerAction.Restart => ask("重新启动电脑"),
        PowerAction.ShutDown => ask("关机"),
        PowerAction.Sleep or PowerAction.Hibernate or PowerAction.Lock => true,
        _ => false
    };

    internal void RequestPower(PowerAction action)
    {
        if (powerPending || exiting) return;
        powerPending = true;
        // Allow the popup to finish closing before opening a modal dialog.
        Post(() => _ = RunPowerAsync(action));
    }

    private async Task RunPowerAsync(PowerAction action)
    {
        IWin32Window? Owner() => windows.FirstOrDefault(w => w.Bounds.Contains(Cursor.Position))
            ?? windows.FirstOrDefault();
        try
        {
            if (!ConfirmPower(action, label => MessageBox.Show(Owner(),
                $"确定要{label}吗？请先保存所有未完成的工作。", "Cove · " + label,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                == DialogResult.Yes) || exiting) return;
            // A suspend call may not return until resume. Let Windows manage
            // session end and cancellation without shutting down Cove early.
            var error = await Task.Run(() => PowerActions.TryExecute(action, out var reason) ? null : reason);
            if (!exiting && error != null)
                MessageBox.Show(Owner(), error, "Cove · 电源与锁屏", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            powerPending = false;
            DismissingPanel();
        }
    }
}
