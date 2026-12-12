namespace Cove;

// Id targets one live registration. Only the stable, opaque Key is persisted.
internal sealed record TrayItem(string Id, string Key, string Tooltip, Bitmap Icon, bool Pinned)
{
    internal string? Label { get; init; }
    internal TrayTone Tone { get; init; }
}

internal enum TrayTone { Color, Pale, Dark, Empty }
