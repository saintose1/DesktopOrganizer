using System.Text.Json;

namespace DesktopOrganizer.Infrastructure.Interop;

internal readonly record struct ViewGeneration(uint Process, long Started, long DefView, long List);

// Owned by the desktop STA, independent of the lifetime of an individual COM binding.
internal sealed class ShellViewLease
{
    private sealed record Journal(int Version, ViewGeneration Owner, bool Grid, bool Redraw);
    private readonly string? _path;
    private readonly ViewGeneration _owner;
    internal bool Grid { get; private set; }
    internal bool Redraw { get; private set; }

    internal ShellViewLease(string? path, ViewGeneration owner, Func<ViewGeneration, bool>? targetGone = null)
    {
        _path = path;
        _owner = owner;
        if (path is null) return;
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > 4096 || JsonSerializer.Deserialize<Journal>(file) is not { Version: 1 } prior ||
                prior.Owner.Process == 0 || prior.Owner.Started <= 0 || prior.Owner.DefView == 0 || prior.Owner.List == 0)
                throw new InvalidDataException("Invalid Shell view recovery journal.");
            if (prior.Owner != owner)
            {
                if (targetGone is null) return;
                if (!targetGone(prior.Owner)) throw new IOException("Previous Explorer view still exists.");
                file.Dispose();
                File.Delete(path);
                return;
            }
            Grid = prior.Grid;
            Redraw = prior.Redraw;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
    }

    private void Save(bool grid, bool redraw)
    {
        if (_path is not null)
        {
            if (!grid && !redraw) File.Delete(_path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(file, new Journal(1, _owner, grid, redraw));
                        file.Flush(true);
                    }
                    File.Move(temp, _path, true);
                }
                finally { File.Delete(temp); }
            }
        }
        Grid = grid;
        Redraw = redraw;
    }

    internal void DisableGrid(uint flags, Action disable)
    {
        if ((flags & 4) == 0) return;
        if (!Grid) Save(true, Redraw);
        disable();
    }

    internal void RestoreGrid(uint current, Action enable)
    {
        if (!Grid) return;
        if ((current & 4) == 0) enable();
        Save(false, Redraw);
    }

    internal void WithRedraw(Action<bool> set, Action position)
    {
        Save(Grid, true);
        try { set(false); position(); }
        finally { FinishRedraw(set); }
    }

    internal void FinishRedraw(Action<bool> set)
    {
        if (!Redraw) return;
        set(true);
        Save(Grid, false);
    }

    internal static bool Rebind(int result, int consecutiveFailures) =>
        result is unchecked((int)0x80010108) or unchecked((int)0x800706BA) or unchecked((int)0x800401FD) ||
        consecutiveFailures >= 3;
}
