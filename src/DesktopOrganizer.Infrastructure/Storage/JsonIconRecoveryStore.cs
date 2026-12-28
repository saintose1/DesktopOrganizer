using System.Text.Json;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Storage;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Storage;

/// <summary>Written before parking; a crash or a deleted Fence cannot strand a real Shell item without a return position.</summary>
public sealed class JsonIconRecoveryStore(string directory, ILogger<JsonIconRecoveryStore> logger) : IIconRecoveryStore
{
    private readonly string _path = Path.Combine(Path.GetFullPath(directory), "parked-icons.json");
    private bool _blocked;
    public IReadOnlyList<DesktopIconTarget> Load()
    {
        if (_blocked) throw new InvalidDataException("Recovery journal is read-only after a failed read.");
        try
        {
            using var source = File.OpenRead(_path);
            if (source.Length > 64 * 1024 * 1024) throw new InvalidDataException("Recovery journal too large.");
            var root = JsonSerializer.Deserialize<JsonElement>(source, new JsonSerializerOptions { AllowDuplicateProperties = false });
            if (root.ValueKind == JsonValueKind.Array)
            {
                ValidateShape(root);
                return Validate(root.Deserialize<DesktopIconTarget[]>()!); // v0.7
            }
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid recovery journal.");
            foreach (var key in new[] { "Pending", "Before", "Proposed" })
            {
                if (!root.TryGetProperty(key, out var array)) throw new InvalidDataException("Missing recovery targets.");
                ValidateShape(array);
            }
            var journal = root.Deserialize<IconRecoveryJournal>()!;
            ValidateJournal(journal);
            // Prepared and Applied can both have reached the Shell. Replay the conservative union.
            return journal.Pending;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (Exception error)
        {
            _blocked = true;
            logger.LogError(error, "Cannot read icon recovery journal; parking is disabled until repaired");
            throw;
        }
    }

    private static void ValidateShape(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 100000)
            throw new InvalidDataException("Invalid recovery array.");
        foreach (var item in array.EnumerateArray())
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("Position", out var point) ||
                point.ValueKind != JsonValueKind.Object || !point.TryGetProperty("X", out _) || !point.TryGetProperty("Y", out _))
                throw new InvalidDataException("Incomplete recovery coordinates.");
    }

    private static void ValidateJournal(IconRecoveryJournal journal)
    {
        if (journal.Version != 2 || journal.OperationId == Guid.Empty || !Enum.IsDefined(journal.Phase))
            throw new InvalidDataException("Unsupported recovery journal.");
        Validate(journal.Pending);
        Validate(journal.Before);
        Validate(journal.Proposed);
        var pending = journal.Pending.Select(t => t.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
        if (journal.Proposed.Any(t => !pending.Contains(t.StableId)) || journal.Before.Any(t => !pending.Contains(t.StableId)))
            throw new InvalidDataException("Incomplete recovery plan.");
    }

    public void Save(IReadOnlyList<DesktopIconTarget> targets) =>
        SaveJournal(new(2, Guid.NewGuid(), RecoveryPhase.Committed, targets, [], targets));

    public void SaveJournal(IconRecoveryJournal journal)
    {
        ValidateJournal(journal);
        _ = Load(); // Also protect callers which did not open the journal themselves.
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, journal);
                if (file.Length > 64 * 1024 * 1024) throw new InvalidDataException("Recovery journal too large.");
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception error) { logger.LogError(error, "Cannot write icon recovery journal; no new icons will be parked"); throw; }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static IReadOnlyList<DesktopIconTarget> Validate(IReadOnlyList<DesktopIconTarget> targets)
    {
        if (targets.Count > 100000 || targets.Any(t => string.IsNullOrWhiteSpace(t.StableId) || t.StableId.Length > 32768 ||
                !double.IsFinite(t.Position.X) || !double.IsFinite(t.Position.Y) ||
            Math.Abs(t.Position.X) > 16777216 || Math.Abs(t.Position.Y) > 16777216) ||
            targets.Select(t => t.StableId).Distinct(FenceIconLayout.IdentityComparer).Count() != targets.Count)
            throw new InvalidDataException("Invalid icon recovery journal.");
        return targets;
    }
}
