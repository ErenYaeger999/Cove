using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Cove;

internal enum PowerAction { Lock, Sleep, Hibernate, Restart, ShutDown, SignOut }

internal static class PowerActions
{
    // SYSTEM_POWER_CAPABILITIES (Win11 winnt.h). BOOLEAN is a single byte.
    [StructLayout(LayoutKind.Explicit, Size = 76)]
    internal struct Capabilities
    {
        [FieldOffset(3)] internal byte SystemS1;
        [FieldOffset(4)] internal byte SystemS2;
        [FieldOffset(5)] internal byte SystemS3;
        [FieldOffset(6)] internal byte SystemS4;
        [FieldOffset(8)] internal byte HiberFilePresent;
        [FieldOffset(20)] internal byte AoAc;
        [FieldOffset(22)] internal byte HiberFileType;

        internal readonly bool Allows(PowerAction action) => action switch
        {
            // Modern Standby (S0) machines can report no S1-S3 support at all.
            PowerAction.Sleep => AoAc != 0 || SystemS1 != 0 || SystemS2 != 0 || SystemS3 != 0,
            // A reduced hibernation file is for fast startup only.
            PowerAction.Hibernate => SystemS4 != 0 && HiberFilePresent != 0 && HiberFileType == 2,
            PowerAction.Lock or PowerAction.Restart or PowerAction.ShutDown or PowerAction.SignOut => true,
            _ => false
        };
    }

    internal static bool Available(PowerAction action)
    {
        Capabilities power = default;
        if (action is PowerAction.Sleep or PowerAction.Hibernate && GetPwrCapabilities(out power) == 0)
            return false;
        return power.Allows(action);
    }

    internal static bool TryExecute(PowerAction action, out string error)
    {
        // Recheck after confirmation. The power policy may have changed while the menu was open.
        if (!Available(action))
        {
            error = action switch
            {
                PowerAction.Hibernate => "Windows 当前不支持休眠，或休眠已关闭。",
                PowerAction.Sleep => "Windows 当前不支持睡眠。",
                _ => "未知的电源操作。"
            };
            return false;
        }

        try
        {
            if (action is PowerAction.Lock or PowerAction.SignOut) Submit(action);
            else WithShutdownPrivilege(action);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = "Windows 未能执行此操作。" + ex.Message;
            return false;
        }
    }

    private static void Submit(PowerAction action)
    {
        if (!Dispatch(action, LockWorkStation, SetSuspendState, ExitWindowsEx))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    // Keep the native calls injectable so checks never touch the user's session.
    internal static bool Dispatch(PowerAction action, Func<bool> lockSession, Func<byte, byte, byte, byte> suspend,
        Func<uint, uint, bool> exit) => action switch
    {
        PowerAction.Lock => lockSession(),
        PowerAction.Sleep => suspend(0, 0, 0) != 0,
        PowerAction.Hibernate => suspend(1, 0, 0) != 0,
        PowerAction.SignOut => exit(0, Planned),   // EWX_LOGOFF
        PowerAction.Restart => exit(2, Planned),   // EWX_REBOOT
        PowerAction.ShutDown => exit(8, Planned),  // EWX_POWEROFF
        _ => false
    };

    private const uint Planned = 0x80000000; // SHTDN_REASON_FLAG_PLANNED | OTHER
    private static readonly object PrivilegeGate = new();

    // TOKEN_PRIVILEGES with one LUID_AND_ATTRIBUTES. LUID is two 32-bit parts.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Privileges
    {
        internal uint Count;
        internal long Luid;
        internal uint Attributes;
    }

    private static void WithShutdownPrivilege(PowerAction action)
    {
        // Only enable an existing right on our token, never elevate or change user policy.
        lock (PrivilegeGate)
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.AdjustPrivileges);
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out long luid))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            var enabled = new Privileges { Count = 1, Luid = luid, Attributes = 2 }; // SE_PRIVILEGE_ENABLED
            uint size = (uint)Marshal.SizeOf<Privileges>();
            var token = identity.AccessToken;
            // TRUE with ERROR_NOT_ALL_ASSIGNED still means this account lacks the right.
            if (!AdjustTokenPrivileges(token, false, in enabled, size, out var previous, out _) ||
                Marshal.GetLastPInvokeError() != 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            try { Submit(action); }
            finally
            {
                if (previous.Count != 0)
                    AdjustTokenPrivileges(token, false, in previous, size, out _, out _);
            }
        }
    }

    [DllImport("powrprof")] private static extern byte GetPwrCapabilities(out Capabilities power);
    [DllImport("powrprof", SetLastError = true)]
    private static extern byte SetSuspendState(byte hibernate, byte force, byte disableWakeEvents);
    [DllImport("user32", SetLastError = true)] private static extern bool LockWorkStation();
    [DllImport("user32", SetLastError = true)] private static extern bool ExitWindowsEx(uint flags, uint reason);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);
    [DllImport("advapi32", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll,
        in Privileges requested, uint size, out Privileges previous, out uint returned);
}
