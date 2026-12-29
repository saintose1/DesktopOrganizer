# DesktopOrganizer

Три рамки образуют знак приложения. `application.ico` используется в EXE, окне и установщике. Для трея используется `tray.ico` с контрастным ободком. Размеры PNG внутри обоих ICO — 16, 20, 24, 32, 48, 64, 128 и 256 px. Превью имеют размер 256 и 64 px. Исходный пользовательский dog-original.png не попадает в сборку.

После сборки Release по инструкции из корня репозитория выполните в этом же каталоге

```powershell
dotnet ./artifacts/astra/bin/DesktopOrganizer.Branding/release/DesktopOrganizer.Branding.dll ./artifacts/astra/branding-preview
```

Для Neutral Graphite Dark и Neutral Light используются общие ICO. Пример выводит копии в каталог артефактов. Сравните их SHA-256 с исходниками перед заменой. Векторные значки интерфейса и категорий находятся в [NeutralIcons.xaml](../../Themes/NeutralIcons.xaml).

При упаковке `scripts/Test-Branding.ps1` проверяет присутствие восьми изображений ICO в ресурсах EXE, App.dll и собранного установщика. Хеш опубликованного tray.ico сравнивается с исходником. Фактический выбор размера Windows и обновление кеша проверяются отдельно на ВМ.
