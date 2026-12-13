using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.System;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Windows.UI.ViewManagement;

namespace Cove;

// One compositor on the WinForms STA. The queue lives across display rebuilds.
internal sealed class DesktopComposition : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct QueueOptions { internal int Size, Thread, Apartment; }
    [DllImport("CoreMessaging")] private static extern int CreateDispatcherQueueController(
        QueueOptions options, out nint controller);

    private DispatcherQueueController? queue;
    private Compositor? compositor;
    private UISettings? settings;
    internal event Action? EffectsChanged;
    private bool unavailable;

    private void OnEffectsChanged(UISettings sender, object args) => EffectsChanged?.Invoke();

    internal DesktopBackdrop? Create()
    {
        if (unavailable || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        try
        {
            if (settings == null)
            {
                settings = new UISettings();
                settings.AdvancedEffectsEnabledChanged += OnEffectsChanged;
            }
            // When transparency is disabled the host brush can return solid black
            // even after every compositor call succeeds.
            if (!settings.AdvancedEffectsEnabled || SystemInformation.HighContrast ||
                SystemInformation.TerminalServerSession) return null;
            if (compositor == null && queue == null && DispatcherQueue.GetForCurrentThread() == null)
            {
                var options = new QueueOptions { Size = Marshal.SizeOf<QueueOptions>(), Thread = 2, Apartment = 2 };
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out var pointer));
                try { queue = DispatcherQueueController.FromAbi(pointer); }
                finally { Marshal.Release(pointer); }
            }
            compositor ??= new Compositor();
            return new DesktopBackdrop(compositor);
        }
        catch (Exception e) when (Unsupported(e))
        {
            unavailable = true;
            return null;
        }
    }

    internal static bool Unsupported(Exception e) => e is COMException or InvalidOperationException or
        Win32Exception or ArgumentException or NotSupportedException or UnauthorizedAccessException or
        InvalidCastException or TypeLoadException or EntryPointNotFoundException;

    public void Dispose()
    {
        if (settings != null) settings.AdvancedEffectsEnabledChanged -= OnEffectsChanged;
        settings = null;
        compositor?.Dispose();
        compositor = null;
        if (queue == null) return;
        _ = queue.ShutdownQueueAsync();
        queue = null;
    }
}

// The foreground is a per-pixel GDI layered window. Keep the backdrop in
// a separate input-transparent host just beneath it. No desktop pixel readback.
internal sealed class DesktopBackdrop : NativeWindow, IDisposable
{
    [DllImport("user32", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32", SetLastError = true)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint hwnd, int key, in int value, int size);

    private readonly DesktopWindowTarget target;
    private readonly ContainerVisual root;
    private readonly CompositionBackdropBrush brush;
    private readonly Patch dock, popup;
    private Rectangle bounds;
    private bool visible;

    internal DesktopBackdrop(Compositor compositor)
    {
        try
        {
            CreateHandle(new CreateParams
            {
                Caption = "Cove Backdrop",
                Style = unchecked((int)0x80000000), // WS_POPUP
                // NOACTIVATE | NOREDIRECTIONBITMAP | LAYERED | TOOLWINDOW | TRANSPARENT | TOPMOST
                ExStyle = 0x08000000 | 0x00200000 | 0x80000 | 0x80 | 0x20 | 8
            });
            if (!SetLayeredWindowAttributes(Handle, 0, 255, 2)) throw new Win32Exception();
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(Handle, 17, 1, sizeof(int))); // USE_HOSTBACKDROPBRUSH
            target = Attach(compositor, Handle);
            brush = compositor.CreateHostBackdropBrush();
            root = compositor.CreateContainerVisual();
            root.Clip = compositor.CreateInsetClip();
            target.Root = root;
            dock = new Patch(compositor, root, brush);
            popup = new Patch(compositor, root, brush);
        }
        catch { Dispose(); throw; }
    }

    // ICompositorDesktopInterop is an IUnknown interface (windows.ui.composition.interop.h).
    private static unsafe DesktopWindowTarget Attach(Compositor compositor, nint window)
    {
        var iid = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807");
        var obj = ((WinRT.IWinRTObject)compositor).NativeObject;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(obj.ThisPtr, in iid, out var interop));
        try
        {
            var create = (delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)(*(nint**)interop)[3];
            nint result = 0;
            Marshal.ThrowExceptionForHR(create(interop, window, 0, &result));
            try { return DesktopWindowTarget.FromAbi(result); }
            finally { Marshal.Release(result); }
        }
        finally { Marshal.Release(interop); }
    }

    private sealed class Band : IDisposable
    {
        private readonly SpriteVisual visual;
        private readonly CompositionRoundedRectangleGeometry shape;
        private readonly CompositionGeometricClip clip;
        private Rectangle last;
        private float alpha;
        internal Band(Compositor compositor, ContainerVisual root, CompositionBackdropBrush brush)
        {
            visual = compositor.CreateSpriteVisual();
            visual.Brush = brush;
            shape = compositor.CreateRoundedRectangleGeometry();
            clip = compositor.CreateGeometricClip(shape);
            visual.Clip = clip;
            visual.Opacity = 0;
            root.Children.InsertAtTop(visual);
        }

        internal void Arrange(Rectangle rect, float radius, float opacity)
        {
            if (alpha != opacity) visual.Opacity = alpha = opacity;
            if (opacity == 0 || last == rect) return;
            if (last.Size != rect.Size)
            {
                visual.Size = shape.Size = new Vector2(rect.Width, rect.Height);
                shape.CornerRadius = new Vector2(radius);
            }
            visual.Offset = new Vector3(rect.Left, rect.Top, 0);
            last = rect;
        }

        public void Dispose()
        {
            visual.Dispose();
            clip.Dispose();
            shape.Dispose();
        }
    }

    // Reveal progressively more of the sharp, actual window at the lip.
    // The three static clips share a single compositor brush per display.
    private sealed class Patch(Compositor compositor, ContainerVisual root, CompositionBackdropBrush brush) : IDisposable
    {
        private readonly Band edge = new(compositor, root, brush);
        private readonly Band bevel = new(compositor, root, brush);
        private readonly Band centre = new(compositor, root, brush);

        internal void Arrange(Rectangle rect, float radius, float opacity, float width)
        {
            int first = (int)MathF.Round(width * .40f), second = (int)MathF.Round(width);
            var (outer, middle, inner) = second > 0 ? Glass.BackdropBands(opacity) : (opacity, 0f, 0f);
            edge.Arrange(rect, radius, outer);
            bevel.Arrange(Rectangle.Inflate(rect, -first, -first), radius - first, middle);
            centre.Arrange(Rectangle.Inflate(rect, -second, -second), radius - second, inner);
        }

        public void Dispose()
        {
            centre.Dispose();
            bevel.Dispose();
            edge.Dispose();
        }
    }

    internal void Present(nint foreground, Rectangle area, Scene scene)
    {
        if (scene.GameActive) { Hide(); return; }
        bool glass = scene.State.Material != Finish.Solid;
        float d = glass ? scene.DockReveal.Value : 0;
        float p = glass && scene.HasPanel ? scene.State.Reveal.Value : 0;
        bool show = d > 0 || p > 0;
        var plate = scene.DockSurface;
        bool clear = scene.State.Material == Finish.Clear;
        dock.Arrange(plate, plate.Height * .40f, d, clear ? 7 * scene.Scale : 0);
        popup.Arrange(scene.PopupSurface, 26 * scene.Scale, p, clear ? 10 * scene.Scale : 0);
        if (bounds != area) root.Size = new Vector2(area.Width, area.Height);
        if (bounds == area && visible == show && (!show || GetWindow(Handle, 3) == foreground)) return;
        // hWndInsertAfter places the backdrop directly below the interactive pixels.
        if (!SetWindowPos(Handle, foreground, area.X, area.Y, area.Width, area.Height,
                0x10u | 0x200u | (show ? 0x40u : 0x80u))) throw new Win32Exception();
        bounds = area;
        visible = show;
    }

    internal void Hide()
    {
        if (visible && SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x97)) visible = false;
    }

    public void Dispose()
    {
        if (Handle == 0) return;
        target?.Dispose();
        popup?.Dispose();
        dock?.Dispose();
        root?.Dispose();
        brush?.Dispose();
        DestroyHandle();
    }
}
