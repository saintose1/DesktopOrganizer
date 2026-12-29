# CI only. No installation or registry changes.
$ErrorActionPreference = 'Stop'
$folder = New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString("N")))
$package = Join-Path $folder.FullName 'tools.innosetup.6.7.3.nupkg'
Invoke-WebRequest -Uri 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' -OutFile $package
if ((Get-FileHash $package).Hash -ne 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4') { throw 'Unexpected Inno Setup package.' }
dotnet nuget verify --all $package | Out-Host
if ($LASTEXITCODE) { throw 'Invalid repository signature.' }
Expand-Archive -LiteralPath $package -DestinationPath $folder.FullName
$iscc = Join-Path $folder.FullName 'tools\ISCC.exe'
if ((Get-AuthenticodeSignature $iscc).Status -ne 'Valid') { throw 'Untrusted installer compiler.' }
$iscc
