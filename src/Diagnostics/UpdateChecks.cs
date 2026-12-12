using System.Net.Http;

namespace Cove;

internal static class UpdateChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Cove updates: " + reason);
    }

    internal static void Run()
    {
        var newer = new ReleaseInfo("0.5.0-preview.10", new Uri("https://github.com/ErenYaeger999/Cove/releases/tag/v0.5.0-preview.10"));
        using var view = new Scene();
        var options = new DesktopOptions { Animate = false };
        view.ApplyOptions(options);
        view.SetBackground(new Bitmap(1440, 810, Glass.Argb), 1.25f, true);
        view.Act(Command.Desktop);
        var settings = view.PopupSurface;
        Command Hit(int x, int y) => view.Hit(new Point(settings.Left + (int)(x * view.Scale),
            settings.Top + (int)(y * view.Scale)));
        view.Act(Hit(301, 80));
        Check(view.State.Panel == Pane.Updates && view.PopupSurface == settings &&
            Hit(29, 238) == Command.AutoCheck && Hit(310, 238) == Command.AutoCheck &&
            Hit(181, 364) == Command.CheckNow, "update controls and tab");
        view.ApplyOptions(options with { AutoCheckUpdates = true });
        Check(view.Options.AutoCheckUpdates && Hit(181, 364) == Command.CheckNow, "lost controls after toggle");

        var requests = new Queue<Task<ReleaseInfo?>>();
        int calls = 0;
        CancellationToken latest = default;
        using var monitor = new UpdateMonitor(state => view.SetUpdate(state), token =>
        {
            calls++;
            latest = token;
            return requests.Dequeue();
        });
        monitor.CheckAsync(false).GetAwaiter().GetResult();
        monitor.Configure(true, startup: true);
        Check(calls == 0, "contacted network while disabled or during startup");
        requests.Enqueue(Task.FromResult<ReleaseInfo?>(newer));
        monitor.CheckAsync(false).GetAwaiter().GetResult();
        Check(calls == 1 && monitor.Status.Phase == UpdatePhase.Available && view.UpdateAvailable &&
            Hit(85, 360) == Command.CheckNow && Hit(260, 360) == Command.OpenRelease, "available version actions");
        var last = monitor.Status.Checked;
        requests.Enqueue(Task.FromException<ReleaseInfo?>(new HttpRequestException()));
        monitor.CheckAsync().GetAwaiter().GetResult();
        Check(monitor.Status.Phase == UpdatePhase.Failed && last != null && last == monitor.Status.Checked &&
            monitor.Status.Newer == newer, "network error lost the previous release or claimed success");

        var waiting = new TaskCompletionSource<ReleaseInfo?>();
        requests.Enqueue(waiting.Task);
        _ = monitor.CheckAsync(false);
        Check(Hit(85, 360) == Command.None && monitor.Status.Phase == UpdatePhase.Checking,
            "old action remained clickable");
        monitor.Configure(false);
        Check(latest.IsCancellationRequested && monitor.Status.Phase == UpdatePhase.Failed, "disable did not cancel");
        waiting.SetResult(null);
        requests.Enqueue(Task.FromResult<ReleaseInfo?>(null));
        monitor.CheckAsync().GetAwaiter().GetResult();
        Check(calls == 4 && !view.UpdateAvailable && monitor.Status.Phase == UpdatePhase.Current &&
            Hit(260, 360) == Command.CheckNow, "manual check while disabled");

        var running = new TaskCompletionSource<ReleaseInfo?>();
        requests.Enqueue(running.Task);
        monitor.Configure(true);
        _ = monitor.CheckAsync();
        monitor.Configure(false);
        Check(calls == 5 && !latest.IsCancellationRequested, "manual check duplicated or cancelled");
        monitor.Dispose();
        Check(latest.IsCancellationRequested, "checking after shutdown");
        running.TrySetCanceled();
        view.Act(Command.About);
        var about = view.PopupSurface;
        Check(view.Hit(new Point(about.Left + 100, about.Top + 335)) == Command.CheckNow, "About shortcut");
    }
}
