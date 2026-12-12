namespace Cove;

// The writer owns the device identity checks made at discovery time. A monitor
// can be renumbered, so serialize by physical ID rather than by DISPLAYn.
internal sealed record LightWriter(string Display, string DeviceId, Func<int, bool> Write);

internal sealed class BrightnessWrites
{
    private sealed class Batch(LightWriter writer, int level)
    {
        internal LightWriter Writer = writer;
        internal int Level = level;
        internal long Revision;
        internal Task<bool> Completion = null!;
    }

    private readonly Dictionary<string, Batch> active = new(StringComparer.OrdinalIgnoreCase);

    // All requests for an active device share one completion. Dismissing the
    // originating panel must not cancel an already accepted slider position.
    internal Task<bool> Submit(LightWriter writer, int level)
    {
        lock (active)
        {
            if (active.TryGetValue(writer.DeviceId, out var batch))
            {
                batch.Writer = writer;
                batch.Level = level;
                batch.Revision++;
            }
            else
            {
                batch = new Batch(writer, level);
                active.Add(writer.DeviceId, batch);
                batch.Completion = Task.Run(() => Drain(batch));
            }
            return batch.Completion;
        }
    }

    internal Task BeforeRead(string display)
    {
        lock (active)
            return Task.WhenAll(active.Values.Where(b => b.Writer.Display == display).Select(b => b.Completion));
    }

    private async Task<bool> Drain(Batch batch)
    {
        while (true)
        {
            LightWriter target;
            int level;
            long revision;
            lock (active) (target, level, revision) = (batch.Writer, batch.Level, batch.Revision);
            bool written;
            try { written = target.Write(level); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.GetType().Name); written = false; }
            await Task.Delay(85).ConfigureAwait(false);
            lock (active)
            {
                if (batch.Revision != revision) continue;
                active.Remove(target.DeviceId);
                return written;
            }
        }
    }
}
