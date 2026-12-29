# DesktopOrganizer · Восстановление / Recovery

## Русский

**Пропали значки или группы?** Сначала выберите **Отменить быстрое скрытие** в меню трея. Если отключали монитор, выберите **Вернуть группы на экран**, чтобы сохранить новые видимые позиции групп. Проверьте в меню рабочего стола Windows, что включён показ значков. Если пропал сам трей, повторно откройте приложение с той же папкой данных.

1. Для полного выхода выберите **Выход** в трее. Крестик закрывает только окно. Если выход не завершился, дождитесь окончания переноса и устраните указанную проблему. Не завершайте процессы принудительно.
2. Если приложение уже остановлено, сохраните копию всей папки данных. По умолчанию это `%LOCALAPPDATA%\DesktopOrganizer`, в том числе для ZIP. Не удаляйте журналы и не заменяйте DLL по отдельности. Если использовали собственную папку, указывайте её во всех командах.
3. Для возврата файлов с атрибутом Hidden откройте PowerShell в папке приложения и выполните **одну** из команд ниже. Сначала закройте другие экземпляры, работающие с этим рабочим столом. Укажите фактический путь вместо примера.
4. Для каждой неподтверждённой или старой записи согласитесь только после проверки объекта. При перемещении файла за пределы исходной папки верните исходный файл туда перед повтором. Не подставляйте другой файл с тем же именем. Команда не возвращает позиции, сетку или отрисовку Проводника.
5. Если значки остались за экраном, повторно откройте приложение с исходным профилем и штатно выйдите через трей. Отключите автоматическое упорядочивание значков, проверьте свободное место на рабочем столе и доступ к файлам. Убедитесь, что видны ожидаемые значки и работают обе кнопки мыши. Если Проводник не отвечает или фон остаётся некликабельным, сохраните работу и завершите операции с файлами перед выходом из сеанса Windows. После входа повторите проверку. Сохраните журналы для дальнейшего разбора.

## English

**Missing icons or groups?** Choose **Undo Quick-Hide** in the tray. After a monitor change, **Bring groups on screen** saves the visible group locations. Check **View → Show desktop icons** on the Windows desktop. If the tray icon is missing, launch the same profile again.

1. Choose **Exit** from the tray. Closing the window keeps the app running. If exit fails, let pending moves finish and resolve the reported problem. Avoid force-quitting processes.
2. Once the app has stopped, back up the entire profile. The default is `%LOCALAPPDATA%\DesktopOrganizer`, including for ZIP builds. Keep the journals and matching binaries together. Use the original data directory throughout recovery.
3. To restore files hidden by attribute, close other instances controlling the desktop. Open PowerShell in the application folder. Run **one** command below, replacing the example path if you used a custom profile.
4. Review each legacy or unverified entry before confirming it. If an item moved outside its original folder, put the original file back before retrying. Do not substitute a different file of the same name. This command handles file visibility only. Positions, grid settings and Explorer rendering require separate recovery.
5. For offscreen items, reopen the original profile and exit normally from the tray. Check that auto-arrange is off, that there is room on the desktop and that files are accessible. Verify visible icons and both mouse buttons. If Explorer remains unresponsive or the desktop does not accept clicks, save your work and finish file operations before signing out of Windows. Check again after signing in. Keep unresolved records for further diagnosis.

## PowerShell

```powershell
# Профиль по умолчанию / Default profile
Start-Process -FilePath .\DesktopOrganizer.App.exe -ArgumentList '--RestoreHidden=true' -Wait -PassThru | Select-Object ExitCode
```

```powershell
# Только для другого профиля / Custom profile only
Start-Process -FilePath .\DesktopOrganizer.App.exe -ArgumentList '--RestoreHidden=true --StorageDirectory "D:\My Profile"' -Wait -PassThru | Select-Object ExitCode
```

| Код / Code | Русский | English |
|---|---|---|
| 0 | Нет нерешённых записей Hidden. Проверьте видимость и позиции отдельно. | No unresolved Hidden entries. Check visibility and positions separately. |
| 1 | Неполный возврат или ошибка чтения, записи либо запуска. Сохраните профиль и повторите после устранения причины. | Incomplete restoration, I/O or startup error. Keep the profile and fix the cause before retrying. |
| 2 | Занят профиль или рабочий стол, либо несовместимый `--NoDesktop=true`. | Profile or desktop busy, or incompatible `--NoDesktop=true`. |

`--Quiet=true` пропускает вопросы и сохраняет неподтверждённые записи. Для ручного возврата не указывайте этот параметр. / Quiet recovery leaves entries that need consent unresolved. Omit this option for interactive recovery.

## Обновление и удаление / Updates and removal

Завершите восстановление в каждом своём профиле до обновления или удаления. Установщик проверяет стандартный профиль. При ошибке сохраните старую установку. Для занятой DLL завершите работу с файлами, выйдите из сеанса Windows и повторите после входа. Не отправляйте в публичный отчёт журналы восстановления, списки файлов и снимки экрана.

Finish recovery for each profile before updating or uninstalling. Setup checks the default profile. Keep the old installation if this fails. If the DLL is still locked, finish file operations, sign out and retry after signing in. Keep recovery journals, file lists and screenshots out of public reports.
