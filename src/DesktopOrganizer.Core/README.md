# DesktopOrganizer.Core

Библиотека .NET 10 без WPF, Win32 и Shell COM. Приложение передаёт ей снимки и геометрию в физических пикселях.

- `Models/Fence.cs` проверяет имя, границы и уникальность привязок. Height хранит развёрнутую высоту. Временная анимация не меняет модель.
- `Desktop/FenceFrame.cs` и `FenceInteractionGeometry.cs` согласуют положение, область ввода и обрезку. `FenceScrollGeometry.cs` вычисляет смещение и индикатор.
- `Desktop/FenceIconLayout.cs`, `IconPlacement.cs` и `FenceAutoSort.cs` рассчитывают состав, размещение, парковку, возврат и правила имён по устойчивым идентификаторам.
- `Desktop/DesktopContracts.cs` определяет готовность, причину сбоя и уведомление. Локализованный текст формируется в App.
- `Storage/IFenceStore.cs` и `IIconRecoveryStore.cs` задают контракты хранения и восстановления. Доступ к файлам и к ОС реализован в Infrastructure.
