using System.Runtime.InteropServices;

namespace Cove;

internal static class PowerActionChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Power actions: " + reason);
    }

    internal static void Run()
    {
        Check(Marshal.SizeOf<PowerActions.Capabilities>() == 76 &&
            Marshal.SizeOf<PowerActions.Privileges>() == 16, "Win64 structure sizes");
        var power = new PowerActions.Capabilities();
        Check(!power.Allows(PowerAction.Sleep) && !power.Allows(PowerAction.Hibernate) &&
            !power.Allows((PowerAction)999), "default capabilities");
        foreach (var action in new[] { PowerAction.Lock, PowerAction.SignOut, PowerAction.Restart, PowerAction.ShutDown })
            Check(power.Allows(action), "session action unavailable");
        Check((power with { AoAc = 1 }).Allows(PowerAction.Sleep), "modern standby");
        Check((power with { SystemS1 = 1 }).Allows(PowerAction.Sleep) &&
            (power with { SystemS2 = 1 }).Allows(PowerAction.Sleep) &&
            (power with { SystemS3 = 1 }).Allows(PowerAction.Sleep), "legacy standby");
        power = new() { SystemS4 = 1, HiberFilePresent = 1, HiberFileType = 2 };
        Check(power.Allows(PowerAction.Hibernate) && !power.Allows(PowerAction.Sleep), "S4 only");
        Check(!(power with { SystemS4 = 0 }).Allows(PowerAction.Hibernate) &&
            !(power with { HiberFilePresent = 0 }).Allows(PowerAction.Hibernate) &&
            !(power with { HiberFileType = 1 }).Allows(PowerAction.Hibernate), "missing or reduced hiberfile");

        // Fake every native operation, including the failure path. No live power requests.
        foreach (bool accepted in new[] { true, false })
        foreach (PowerAction action in Enum.GetValues<PowerAction>())
        {
            int prompts = 0;
            bool confirm = action is PowerAction.ShutDown or PowerAction.Restart or PowerAction.SignOut;
            bool allowed = DesktopSession.ConfirmPower(action, _ => { prompts++; return accepted; });
            Check(allowed == (!confirm || accepted) && prompts == (confirm ? 1 : 0), "power confirmation");
            int calls = 0;
            bool result = PowerActions.Dispatch(action,
                () =>
                {
                    calls++;
                    Check(action == PowerAction.Lock, "unexpected lock");
                    return accepted;
                },
                (hibernate, force, disableWake) =>
                {
                    calls++;
                    Check((action, hibernate) is (PowerAction.Hibernate, 1) or (PowerAction.Sleep, 0) &&
                        force == 0 && disableWake == 0, "suspend options");
                    return (byte)(accepted ? 1 : 0);
                },
                (flags, reason) =>
                {
                    calls++;
                    Check((action, flags) is (PowerAction.SignOut, 0) or (PowerAction.Restart, 2) or
                        (PowerAction.ShutDown, 8) && reason == 0x80000000, "non-forced exit flags");
                    return accepted;
                });
            Check(calls == 1 && result == accepted, "single request and error propagation");
        }
        Check(!PowerActions.Dispatch((PowerAction)999, () => true, (_, _, _) => 1, (_, _) => true),
            "unknown action dispatched");
        Check(!DesktopSession.ConfirmPower((PowerAction)999, _ => true), "unknown action authorized");
    }
}
