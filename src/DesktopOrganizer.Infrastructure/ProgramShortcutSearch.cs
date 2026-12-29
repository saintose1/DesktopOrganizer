using System.Diagnostics;
using DesktopOrganizer.Core.Localization;

namespace DesktopOrganizer.Infrastructure;

public sealed record ProgramShortcut(string Name, string Path)
{
    internal Environment.SpecialFolder Root { get; init; }
    internal string Folder { get; init; } = "";
    internal DateTime Modified { get; init; }
    public string Source => string.Join(" · ", new[] { Root switch
    {
        Environment.SpecialFolder.CommonDesktopDirectory => Texts.T("Общий рабочий стол"),
        Environment.SpecialFolder.Programs => Texts.T("Мои программы"),
        Environment.SpecialFolder.CommonPrograms => Texts.T("Для всех"),
        _ => Texts.T("Рабочий стол")
    }, Folder }.Where(s => s.Length > 0));
    public string AccessibleName => $"{Name} — {Source}";
}

public sealed class ProgramShortcutSearch
{
    private const FileAttributes Excluded = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System;
    private readonly SemaphoreSlim _reader = new(1, 1);
    private readonly Func<CancellationToken, IReadOnlyList<ProgramShortcut>> _scan;
    public ProgramShortcutSearch() : this(Scan) { }
    internal ProgramShortcutSearch(Func<CancellationToken, IReadOnlyList<ProgramShortcut>> scan) => _scan = scan;

    public async Task<IReadOnlyList<ProgramShortcut>> LoadAsync(CancellationToken token)
    {
        await _reader.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => _scan(token), token).ConfigureAwait(false); }
        finally { _reader.Release(); }
    }

    public IReadOnlyList<ProgramShortcut> Load() => LoadAsync(default).GetAwaiter().GetResult();

    private static IReadOnlyList<ProgramShortcut> Scan(CancellationToken token)
    {
        var programs = new Dictionary<string, ProgramShortcut>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, recursive) in new[]
        {
            (Environment.SpecialFolder.DesktopDirectory, false), (Environment.SpecialFolder.CommonDesktopDirectory, false),
            (Environment.SpecialFolder.Programs, true), (Environment.SpecialFolder.CommonPrograms, true)
        })
        {
            token.ThrowIfCancellationRequested();
            var directory = Environment.GetFolderPath(folder);
            if (!Directory.Exists(directory)) continue;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = Excluded
            };
            try
            {
                foreach (var path in Directory.EnumerateFiles(directory, "*.lnk", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                    programs.TryAdd(path, new(Path.GetFileNameWithoutExtension(path), path)
                    {
                        Root = folder, Folder = Path.GetDirectoryName(Path.GetRelativePath(directory, path)) ?? "",
                        Modified = File.GetLastWriteTimeUtc(path)
                    });
                }
            }
            catch (IOException) { /* A directory can be removed while it is being enumerated. */ }
            catch (UnauthorizedAccessException) { /* Continue with accessible folders. */ }
        }
        return programs.Values.ToArray();
    }

    public static IReadOnlyList<ProgramShortcut> Match(IEnumerable<ProgramShortcut> shortcuts, string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return shortcuts.Where(item => words.All(word => item.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(item => item.Name.StartsWith(query.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).Take(16).ToArray();
    }

    public void Open(ProgramShortcut shortcut)
    {
        if (!File.Exists(shortcut.Path) || (File.GetAttributes(shortcut.Path) & Excluded) != 0 ||
            File.GetLastWriteTimeUtc(shortcut.Path) != shortcut.Modified) throw new FileNotFoundException();
        using var launched = Process.Start(new ProcessStartInfo { FileName = shortcut.Path, UseShellExecute = true });
    }
}
