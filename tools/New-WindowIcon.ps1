param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
# Desktop windows use several frames when Windows changes DPI. The 256px shell frame
# remains in the full Win32 icon on the executable used by Explorer.
$data = [IO.File]::ReadAllBytes($Source)
if ($data.Length -lt 6 -or [BitConverter]::ToUInt32($data, 0) -ne 65536) { throw 'Invalid ICO header' }
$count = [BitConverter]::ToUInt16($data, 4)
$frames = @(for ($index = 0; $index -lt $count; $index++) {
    $entry = 6 + 16 * $index
    if ($entry + 16 -gt $data.Length) { throw 'Truncated ICO directory' }
    $width = $data[$entry]
    if ($width -eq 0 -or $width -gt 128 -or $data[$entry + 1] -ne $width) { continue }
    $size = [BitConverter]::ToUInt32($data, $entry + 8)
    $start = [BitConverter]::ToUInt32($data, $entry + 12)
    if ($size -eq 0 -or [long]$start + $size -gt $data.Length) { throw 'Invalid ICO frame' }
    [pscustomobject]@{Entry=$entry; Start=$start; Size=$size; Width=$width}
})
if (32 -notin $frames.Width) { throw 'Missing 32px application icon' }
$offset = 6 + 16 * $frames.Count
$stream = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($stream)
try {
    $writer.Write($data, 0, 4)
    $writer.Write([uint16]$frames.Count)
    foreach ($frame in $frames) {
        $writer.Write($data, $frame.Entry, 12)
        $writer.Write([uint32]$offset)
        $offset += $frame.Size
    }
    foreach ($frame in $frames) { $writer.Write($data, $frame.Start, $frame.Size) }
    $writer.Flush()
    [IO.File]::WriteAllBytes($Destination, $stream.ToArray())
} finally { $writer.Dispose(); $stream.Dispose() }
