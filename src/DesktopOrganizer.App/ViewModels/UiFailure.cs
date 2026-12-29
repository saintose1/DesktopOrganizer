using System.IO;
using DesktopOrganizer.Core.Localization;

namespace DesktopOrganizer.App.ViewModels;

internal enum ExitBlock { Appearance, Gesture, Icons }
internal sealed class ExitBlockedException(ExitBlock reason) : InvalidOperationException
{
    internal ExitBlock Reason { get; } = reason;
}

internal static class UiFailure
{
    internal static string Describe(Exception error) => error switch
    {
        ExitBlockedException { Reason: ExitBlock.Appearance } => Texts.T("Не удалось сохранить оформление группы. Повторите выход после устранения ошибки записи."),
        ExitBlockedException { Reason: ExitBlock.Gesture } => Texts.T("Дождитесь завершения изменения Fence и повторите выход."),
        ExitBlockedException { Reason: ExitBlock.Icons } => Texts.T("Дождитесь завершения перемещения значков и повторите выход."),
        UnauthorizedAccessException => Texts.T("Проверьте права доступа."),
        FileNotFoundException => Texts.T("Проверьте, доступен ли файл."),
        PathTooLongException => Texts.T("Сократите путь к файлу."),
        IOException => Texts.T("Проверьте доступ к файлу и свободное место."),
        _ => Texts.F("Повторите попытку. Код ошибки 0x{0:X8}.", error.HResult)
    };

    internal static string InvalidRule => Texts.F("Проверьте маску и кавычки. Допускается до {0} правил по {1} символов.",
        Core.Desktop.FenceAutoSort.MaxPatterns, Core.Desktop.FenceAutoSort.MaxPatternLength);

    internal static string InvalidName => Texts.T("Название должно содержать от 1 до 100 символов без управляющих символов.");
}
