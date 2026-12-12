namespace Cove;

// No hidden input window along the edge. The grace period lets the pointer
// leave the trigger strip, cross the gap and reach an icon or a preview.
internal sealed class DockRevealTrigger
{
    private long? entered;
    private long until;

    internal bool Visible(long now, bool auto, bool fullscreen, bool hold,
        Point pointer, Size size, Rectangle dock, float scale)
    {
        if (fullscreen || !auto)
        {
            entered = null;
            until = 0;
            return !fullscreen;
        }
        bool inside = new Rectangle(Point.Empty, size).Contains(pointer);
        bool edge = inside && pointer.Y >= size.Height - 5 * scale;
        if (edge) entered ??= now;
        else entered = null;
        bool near = inside && pointer.X >= dock.Left - 12 * scale && pointer.X < dock.Right + 12 * scale &&
            pointer.Y >= dock.Top - 42 * scale;
        if (hold || (entered is long start && now - start >= 90) || (now < until && (near || edge)))
            until = now + 390;
        return now < until;
    }
}
