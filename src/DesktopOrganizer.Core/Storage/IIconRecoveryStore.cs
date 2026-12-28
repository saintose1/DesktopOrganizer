using DesktopOrganizer.Core.Desktop;

namespace DesktopOrganizer.Core.Storage;

public enum RecoveryPhase { Prepared = 1, Applied, Committed }

public sealed record IconRecoveryJournal(int Version, Guid OperationId, RecoveryPhase Phase,
    IReadOnlyList<DesktopIconTarget> Pending, IReadOnlyList<DesktopIconTarget> Before,
    IReadOnlyList<DesktopIconTarget> Proposed);

public interface IIconRecoveryStore
{
    IReadOnlyList<DesktopIconTarget> Load();
    void Save(IReadOnlyList<DesktopIconTarget> targets);
    void SaveJournal(IconRecoveryJournal journal) => Save(journal.Pending);
}
