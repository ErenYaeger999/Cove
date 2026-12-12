namespace Cove;

internal sealed partial class DockPreview
{
    // Exercise the actual mouse handlers on an invisible form with synthetic
    // windows. Neither callback touches any real application.
    internal static void CheckInteractions(Scene scene, DockApp group)
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Window preview: " + reason);
        }
        static Point CenterOf(Rectangle r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);
        static MouseEventArgs Left(Point p) => new(MouseButtons.Left, 1, p.X, p.Y, 0);
        var anchor = new Point(500, 500);
        int selections = 0;
        var closed = new List<AppWindow>();
        var windows = Enumerable.Range(1, 6).Select(n =>
            new AppWindow(0, "Demo", null, null, false) { OwnerProcess = (uint)n }).ToArray();
        var app = new DockApp("demo", "Demo", null, windows);
        using var cards = new DockPreview(scene, app, anchor, (_, _) => selections++, closed.Add);
        void Click(Point p)
        {
            cards.OnMouseDown(Left(p));
            cards.OnMouseUp(Left(p));
        }

        int page = cards.slots;
        var button = CenterOf(cards.CloseButton(0));
        var body = CenterOf(cards.Content(0));
        Check(!cards.Content(0).IntersectsWith(cards.CloseButton(0)), "DWM can obscure the button.");
        cards.OnMouseDown(Left(body));
        cards.OnMouseUp(Left(button));
        cards.OnMouseDown(Left(button));
        cards.OnMouseUp(Left(body));
        Check(selections == 0 && closed.Count == 0, "Dragged across the button.");
        Click(body);
        Click(button);
        Check(selections == 1 && closed.SequenceEqual([windows[0]]), "Close triggered activation or targeted another card.");

        Click(new Point(cards.ClientSize.Width - 2, cards.ClientSize.Height / 2));
        Click(CenterOf(cards.CloseButton(0)));
        Check(closed.Count == 2 && closed[1] == windows[page], "Wrong window after paging.");
        cards.OnMouseDown(Left(CenterOf(cards.CloseButton(0))));
        cards.UpdateWindows(app with { Windows = [windows[^1]] }, anchor);
        cards.OnMouseUp(Left(CenterOf(cards.CloseButton(0))));
        Check(closed.Count == 2 && cards.offset == 0, "A disappearing page redirected the click.");
        Click(CenterOf(cards.CloseButton(0)));
        Check(closed.Count == 3 && closed[2] == windows[^1], "Remaining card did not track the new window list.");

        using var folder = new DockPreview(scene, group, anchor, (_, _) => selections++, closed.Add);
        Check(folder.CloseButton(0).IsEmpty, "Group member exposed a window-close action.");
    }
}
