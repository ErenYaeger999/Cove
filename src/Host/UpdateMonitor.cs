using System.IO;
using System.Net.Http;
using Timer = System.Windows.Forms.Timer;

namespace Cove;

internal enum UpdatePhase { Idle, Checking, Current, Available, Failed }

internal sealed record UpdateStatus(UpdatePhase Phase = UpdatePhase.Idle, DateTime? Checked = null, ReleaseInfo? Newer = null);

// One monitor per desktop session. Automatic checks share in-flight work with
// manual checks, including across screens and while the desktop is rebuilt.
internal sealed class UpdateMonitor : IDisposable
{
    private readonly Timer timer = new();
    private readonly Func<CancellationToken, Task<ReleaseInfo?>> fetch;
    private readonly Action<UpdateStatus> changed;
    private CancellationTokenSource? pending;
    private bool automatic, manual, disposed;
    private UpdateStatus last = new();
    internal UpdateStatus Status { get; private set; } = new();

    internal UpdateMonitor(Action<UpdateStatus> changed, Func<CancellationToken, Task<ReleaseInfo?>>? fetch = null)
    {
        this.changed = changed;
        this.fetch = fetch ?? ReleaseFeed.CheckAsync;
        timer.Tick += (_, _) => _ = CheckAsync(false);
    }

    private void Publish(UpdateStatus status)
    {
        Status = status;
        changed(status);
    }

    internal void Configure(bool enabled, bool startup = false)
    {
        if (disposed || enabled == automatic) return;
        automatic = enabled;
        if (!enabled)
        {
            timer.Stop();
            if (pending != null && !manual)
            {
                var old = pending;
                pending = null;
                old.Cancel();
                Publish(last);
            }
        }
        else if (startup)
        {
            timer.Interval = 30_000;
            timer.Start();
        }
        else _ = CheckAsync(false);
    }

    internal async Task CheckAsync(bool requested = true)
    {
        if (disposed || (!requested && !automatic)) return;
        timer.Stop();
        if (pending != null)
        {
            manual |= requested;
            return;
        }
        using var check = new CancellationTokenSource();
        pending = check;
        manual = requested;
        Publish(last with { Phase = UpdatePhase.Checking });
        UpdateStatus outcome;
        try
        {
            var newer = await fetch(check.Token);
            outcome = new(newer == null ? UpdatePhase.Current : UpdatePhase.Available, DateTime.Now, newer);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
            or OperationCanceledException or System.Security.SecurityException)
        {
            outcome = last with { Phase = UpdatePhase.Failed };
        }
        if (disposed || check != pending) return;
        pending = null;
        if (automatic)
        {
            timer.Interval = 86_400_000;
            timer.Start();
        }
        last = outcome;
        Publish(last);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Dispose();
        pending?.Cancel();
    }
}
