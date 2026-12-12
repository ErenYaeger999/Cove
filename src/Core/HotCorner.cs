namespace Cove;

// The trigger is shared by all screens. Entering another corner starts a
// fresh dwell, even when the pointer skips over a monitor in a single tick.
internal sealed class HotCorner
{
    private const int Delay = 300;
    private Rectangle corner;
    private long entered, last;
    private bool latched;

    internal static Rectangle TopRight(Rectangle screen, uint dpi)
    {
        int pixels = Math.Max(4, (int)Math.Round(4 * dpi / 96d));
        return new Rectangle(screen.Right - pixels, screen.Top, pixels, pixels);
    }

    internal void Reset()
    {
        corner = default;
        last = 0;
        latched = false;
    }

    // A click, drag or blocked visit consumes the corner until the cursor
    // moves well clear of it. Briefly leaving before the dwell cancels it.
    internal bool Sample(Point point, Rectangle target, long now, bool blocked)
    {
        if (latched && Rectangle.Inflate(corner, corner.Width * 3, corner.Height * 3).Contains(point))
            return false;
        if (target.IsEmpty || !target.Contains(point))
        {
            Reset();
            return false;
        }
        if (target != corner || now - last > 220)
        {
            corner = target;
            entered = now;
            latched = false;
        }
        last = now;
        if (blocked) latched = true;
        if (latched || now - entered < Delay) return false;
        latched = true;
        return true;
    }
}
