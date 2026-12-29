param(
    [Parameter(Mandatory)][string]$Image,
    [Parameter(Mandatory)][string]$Icon
)
$ErrorActionPreference = 'Stop'
# Inspect the resource section without loading or running the application or Setup.
$reader = [IO.BinaryReader]::new([IO.File]::OpenRead((Get-Item -LiteralPath $Image).FullName))
$encoding = [Text.Encoding]::GetEncoding(28591) # one character per byte, ordinal search
try {
    $reader.BaseStream.Position = 60
    $reader.BaseStream.Position = $reader.ReadUInt32()
    if ($reader.ReadUInt32() -ne 0x4550) { throw 'Expected a PE image.' }
    $reader.BaseStream.Position += 2
    $sections = $reader.ReadUInt16()
    $reader.BaseStream.Position += 12
    $optional = $reader.ReadUInt16()
    $reader.BaseStream.Position += 2 + $optional
    $resources = $null
    for ($i = 0; $i -lt $sections; $i++) {
        $section = $reader.ReadBytes(40)
        if ($encoding.GetString($section, 0, 8).TrimEnd([char]0) -ne '.rsrc') { continue }
        $reader.BaseStream.Position = [BitConverter]::ToUInt32($section, 20)
        $resources = $encoding.GetString($reader.ReadBytes([BitConverter]::ToInt32($section, 16)))
        break
    }
} finally { $reader.Dispose() }
if (!$resources) { throw "Missing resources in $Image" }
$bytes = [IO.File]::ReadAllBytes((Get-Item -LiteralPath $Icon).FullName)
if ([BitConverter]::ToUInt16($bytes, 4) -ne 8) { throw 'Expected eight icon sizes.' }
for ($i = 0; $i -lt 8; $i++) {
    $length = [BitConverter]::ToInt32($bytes, 14 + 16 * $i)
    $offset = [BitConverter]::ToInt32($bytes, 18 + 16 * $i)
    if ($length -le 0 -or !$resources.Contains($encoding.GetString($bytes, $offset, $length))) {
        throw "Missing application icon frame $i in $Image"
    }
}
