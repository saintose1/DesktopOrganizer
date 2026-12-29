# DesktopOrganizer

Три рамки образуют знак приложения. `application.ico` используется в EXE, окне и установщике. Для трея используется `tray.ico` с контрастным ободком. Размеры PNG внутри обоих ICO — 16, 20, 24, 32, 48, 64, 128 и 256 px. Превью имеют размер 256 и 64 px. Исходный пользовательский dog-original.png не попадает в сборку.

```powershell
./.tools/dotnet/dotnet.exe run --project tools/DesktopOrganizer.Branding --artifacts-path ./artifacts/astra
```
