# Проверка выпуска / Release checklist

Для каждой проверки запишите SHA commit и пакета, Windows build, DPI, активный режим, способ ввода и результат. Различайте «реализовано», «пройден API replay» и «принято физически». Запуск установщика, ввод и любые изменения Explorer — только в одноразовой ВМ с контрольным снимком. / Record commit and package hashes, OS build, DPI, active mode, input method and outcome. Separate implementation, API replay and physical acceptance. Run installers and desktop tests only on a disposable VM with a snapshot.

## 1. Комплект / Package

- [ ] Сверить версию с `Directory.Build.props`, тегом `v<Version>` и `*-provenance.json`. Для публичного кандидата нужны чистая ревизия, ожидаемый подписант и оба файла. / Match the project version, tag and provenance. Require the exact clean revision, expected signer and both files for public release.
- [ ] Проверить SHA-256 по манифесту. Убедиться, что для публичного пакета Authenticode подтверждает Setup, EXE, сборки продукта и DLL, а отпечаток соответствует доверенному значению. / Verify asset hashes and Authenticode on Setup, apphost, product assemblies and hook against the trusted signer. An unsigned local build only exercises packaging.
- [ ] Распаковать ZIP в новую папку. Сверить `DesktopOrganizer.ShellHook.dll` с полем `hook`, проверить наличие `LICENSE`, `RECOVERY.md`, `Assets/Branding/tray.ico` и среды .NET. Проверить значок программы в Проводнике и установщике. / Extract into a fresh folder. Verify the hook digest, recovery guide, license, tray icon, runtime and displayed icons.
- [ ] Повторить сборки Debug/Release, тесты и два автономных стенда по [README](../README.md#build) из чистого checkout. / Repeat the documented commands in a clean checkout with both x64 compiler toolchains.

```powershell
$root = (Resolve-Path ./artifacts/astra).Path
$v = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$info = Get-Content -Raw (Join-Path $root "DesktopOrganizer-$v-provenance.json") | ConvertFrom-Json
if ($info.revision -ne (git rev-parse HEAD) -or $info.dirty -or $info.version -ne $v) { throw 'Revision mismatch' }
foreach ($name in "DesktopOrganizer-$v-win-x64.zip","DesktopOrganizer-$v-setup.exe") {
    $record = @($info.files | Where-Object name -eq $name)
    if ($record.Count -ne 1 -or (Get-FileHash (Join-Path $root $name)).Hash -ne $record[0].sha256) { throw $name }
}
$copy = Join-Path $root ([guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath (Join-Path $root "DesktopOrganizer-$v-win-x64.zip") -DestinationPath $copy
if ((Get-FileHash (Join-Path $copy DesktopOrganizer.ShellHook.dll)).Hash -ne $info.hook) { throw 'Hook mismatch' }
```

[CI](../.github/workflows/build.yml) uses separate Debug/Release jobs for UCRT64 and MSVC. A public release requires a protected matching tag, the `release` environment, secrets `SIGNING_PFX` (base64) and `SIGNING_PASSWORD`, and the `RELEASE_THUMBPRINT` variable. Настройте защиту тега и окружения в репозитории. Не храните ключ в исходниках или артефактах.

## 2. Отдельная ВМ / Disposable VM

1. Сохраните исходные файлы, позиции, атрибуты, сетку и состояние автозапуска. Установите от обычного пользователя. Для каждого режима создайте отдельный профиль. / Record baseline files, positions, attributes, grid and startup registration. Install as a standard user. Use a fresh profile per mode.
2. Запустите полный комплект. Подтвердите нативное подключение по журналу `ShellHook.Attached` и фактической прокрутке компактной группы. Проверьте меню, hover, Quick-Hide, отмену через трей и выбор перед Enter, F2 и Delete на одноразовых файлах. / Start a complete build. Confirm attachment and actual clipping and scrolling. Check title menu, hover, Quick-Hide, tray undo and selection before keyboard actions on throwaway files.
3. Штатно выйдите. Для fallback распакуйте в другой каталог **только тестовую копию ZIP** и до её запуска отложите `DesktopOrganizer.ShellHook.dll` вне этой копии. Проверьте `ShellHook.Missing`, статус, раскрытие по содержимому и возврат Hidden. Для возврата native выйдите и запустите полный комплект. / Exit normally. Use a second disposable ZIP extraction with the hook set aside before launch. Verify fallback status, fit-to-content and Hidden recovery. Exit and use an intact build to restore native mode. Leave installed files untouched.
4. В обоих режимах проверьте смену языка и темы, распознавание трея, открытие повторным запуском, автозапуск, перенос, прокрутку там, где она доступна, и возврат после остановки тестового хоста. Пройдите [восстановление](RECOVERY.md) без доступа к репозиторию. / Check both languages and themes, tray, repeat launch, startup, drop, supported scrolling and recovery after interruption. Follow the offline guide. Compare actual visibility, selection, positions, file identities, attributes and both mouse buttons with baseline.
5. Обновите установленную версию и затем удалите её. Повторите при занятом модуле, неполном возврате и стороннем значении автозапуска. / Test upgrade and uninstall, then repeat with a locked module, incomplete recovery and an unrelated Run entry. Confirm that failures leave recovery data intact, unrelated startup entries survive and Explorer is never restarted by Setup.

Setup хранит DLL как `DesktopOrganizer.ShellHook.<SHA256>.dll`. Внутренний режим обслуживания для стандартного профиля принимает только явное подтверждение 10. Коды 1, 2, 3 и 4 означают неполное восстановление, занятость, отсутствие Explorer и необходимость повтора соответственно. Это коды дочернего процесса, отдельные от кодов `--RestoreHidden=true`. / Setup uses a hash-qualified DLL and accepts only maintenance acknowledgement 10. Child codes 1–4 mean incomplete, busy, no Explorer and retry. A locked older DLL can remain after an upgrade. Check again after signing out and in. Do not remove unverified files.

## 3. Диагностика / Diagnostics

- Автономны только указанные в README `--self-test` и `--ui-self-test`. Остальные команды могут читать или менять рабочий стол. / Only the documented self-tests run offline. Other commands can read or modify the desktop.
- Перед реальными тестами закройте приложение. Для Benchmarks и изменяющих проб Diagnostics первым укажите `--isolated-session`. Этот флаг не создаёт ВМ. Снимки в Benchmarks разрешаются явным `--include-images` сразу после него. / Close the app first. The isolation flag acknowledges an existing isolated session. It does not create one. Images require explicit opt-in.
- После прерванной пробы сравните исходный набор и позиции с инвентарём. Новые снимки содержат Complete, Count и Positions. Не удаляйте файлы по префиксу. / Compare inventory and positions after interruption. Keep position files private. Never remove fixtures by name prefix alone.
- Для ошибки укажите режим, версию, масштаб, последовательность действий и результат. Пример синтетического `--report-preview` приведён ниже. / Report mode, version, scale, steps and outcome. This example contains synthetic counts only.

```json
{"Version":"0.7.0.0","WindowsBuild":26100,"SurfaceCount":2,"VisibleCount":2,"ChildCount":2}
```

## Медиа / Media

Локальные записи храните в `media-local/` или вне checkout. Не добавляйте пользовательские видео, профили, пути и снимки реального рабочего стола в коммиты и релизные пакеты. Для новых публичных иллюстраций нужны проверка происхождения, прав и отсутствия личных данных. `design/refs`, `design/References`, старые снимки в `docs/images` и `dog-original.png` — исторические исходники. В поставку входят новые [ресурсы бренда](../src/DesktopOrganizer.App/Assets/Branding/README.md).

Keep local recordings in `media-local/` or outside the checkout. Review provenance, rights and privacy before adding public illustrations. Historical design references, local videos, profiles and real desktop captures do not belong in packages.
