using System.IO;
using System.Runtime.InteropServices;

namespace Cove;

// The Shell item's own context menu. Explorer decides which verbs are available.
internal static class DockShellMenu
{
    private static readonly Guid ShellUiObject = new("3981E225-F559-11D3-8E3A-00C04F6837D5"); // BHID_SFUIObject
    private const uint First = 1, Last = 0x7fff;
    [ThreadStatic] private static nint menuOwner;
    [ThreadStatic] private static IContextMenu2? handler2;
    [ThreadStatic] private static IContextMenu3? handler3;

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint context, in Guid handler, in Guid iid, out IContextMenu menu);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint popup, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(in InvokeInfo info);
    }

    // Flatten the native vtables so the message handlers land in the inherited slots.
    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(nint popup, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(in InvokeInfo info);
        [PreserveSig] int GetCommandString(nuint id, uint flags, nint reserved, nint text, uint capacity);
        [PreserveSig] int HandleMenuMsg(int msg, nint wParam, nint lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(nint popup, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(in InvokeInfo info);
        [PreserveSig] int GetCommandString(nuint id, uint flags, nint reserved, nint text, uint capacity);
        [PreserveSig] int HandleMenuMsg(int msg, nint wParam, nint lParam);
        [PreserveSig] int HandleMenuMsg2(int msg, nint wParam, nint lParam, out nint result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeInfo // CMINVOKECOMMANDINFOEX
    {
        public uint Size, Mask;
        public nint Owner, Verb, Parameters, Directory;
        public int Show;
        public uint HotKey;
        public nint Icon, Title, VerbW, ParametersW, DirectoryW, TitleW;
        public Point Position;
    }

    [DllImport("shell32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string target, nint context, in Guid iid, out IShellItem item);
    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32")] private static extern bool DestroyMenu(nint popup);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint owner);
    [DllImport("user32")] private static extern bool PostMessageW(nint owner, uint msg, nint wParam, nint lParam);
    [DllImport("user32")] private static extern uint TrackPopupMenuEx(nint popup, uint flags, int x, int y, nint owner, nint options);

    private static bool ValidTarget(string target)
    {
        const string apps = @"shell:AppsFolder\";
        if (string.IsNullOrWhiteSpace(target) || target.Contains('\0')) return false;
        if (target.StartsWith(apps, StringComparison.OrdinalIgnoreCase))
        {
            string id = target[apps.Length..];
            return id.Length is > 0 and <= 128 && id is not ("." or "..")
                && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '!');
        }
        return Path.IsPathFullyQualified(target) && !target.StartsWith('\\') && !target.StartsWith('/')
            && (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                || target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) && File.Exists(target);
    }

    internal static bool Show(nint owner, string target, Point anchor)
    {
        if (owner == 0 || menuOwner != 0 || !ValidTarget(target)) return false;
        IShellItem? item = null;
        IContextMenu? menu = null;
        nint popup = 0;
        menuOwner = owner;
        try
        {
            if (SHCreateItemFromParsingName(target, 0, typeof(IShellItem).GUID, out item) < 0 || item == null ||
                item.BindToHandler(0, ShellUiObject, typeof(IContextMenu).GUID, out menu) < 0 || menu == null)
                return false;
            popup = CreatePopupMenu();
            const uint ExtendedVerbs = 0x100;
            uint flags = Control.ModifierKeys.HasFlag(Keys.Shift) ? ExtendedVerbs : 0;
            if (popup == 0 || menu.QueryContextMenu(popup, 0, First, Last, flags) <= 0) return false;

            // Both optional interfaces are views of the same COM wrapper.
            handler3 = menu as IContextMenu3;
            if (handler3 == null) handler2 = menu as IContextMenu2;
            SetForegroundWindow(owner);
            const uint Track = 0x100 | 0x04 | 0x20 | 0x02; // RETURNCMD | CENTERALIGN | BOTTOMALIGN | RIGHTBUTTON
            uint command = TrackPopupMenuEx(popup, Track, anchor.X, anchor.Y, owner, 0);
            handler2 = null;
            handler3 = null;
            PostMessageW(owner, 0, 0, 0); // WM_NULL completes dismissal for a normally inactive owner.
            if (command == 0) return true; // Cancel is not a request for a fallback menu.
            if (command is < First or > Last) return false;

            nint offset = (nint)(command - First);
            Keys modifiers = Control.ModifierKeys;
            var info = new InvokeInfo
            {
                Size = (uint)Marshal.SizeOf<InvokeInfo>(), Mask = 0x20004000, // PTINVOKE | UNICODE
                Owner = owner, Verb = offset, VerbW = offset, Show = 1, Position = anchor
            };
            if (modifiers.HasFlag(Keys.Shift)) info.Mask |= 0x10000000;
            if (modifiers.HasFlag(Keys.Control)) info.Mask |= 0x40000000;
            return menu.InvokeCommand(info) >= 0;
        }
        catch (Exception ex) when (ex is ExternalException or UnauthorizedAccessException or InvalidCastException
            or ArgumentException or InvalidComObjectException or IOException)
        { return false; }
        finally
        {
            handler2 = null;
            handler3 = null;
            if (popup != 0) DestroyMenu(popup);
            if (menu != null) Marshal.ReleaseComObject(menu);
            if (item != null) Marshal.ReleaseComObject(item);
            menuOwner = 0;
        }
    }

    internal static bool TryHandle(ref Message m)
    {
        const int Draw = 0x2b, Measure = 0x2c, InitPopup = 0x117, MenuChar = 0x120;
        if (menuOwner == 0 || m.HWnd != menuOwner || m.Msg is not (Draw or Measure or InitPopup or MenuChar)
            || (m.Msg is Draw or Measure && m.WParam != 0)) return false;
        try
        {
            if (handler3 != null)
            {
                if (handler3.HandleMenuMsg2(m.Msg, m.WParam, m.LParam, out nint result) != 0) return false;
                m.Result = result;
                return true;
            }
            if (handler2 == null || m.Msg == MenuChar || handler2.HandleMenuMsg(m.Msg, m.WParam, m.LParam) != 0)
                return false;
            m.Result = m.Msg == InitPopup ? 0 : 1;
            return true;
        }
        catch (ExternalException) { return false; }
    }
}
