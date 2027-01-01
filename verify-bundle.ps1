param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'

# WinUI locates the resource index by the portable host's filename.
if ([IO.Path]::GetFileName($Exe) -ine 'AIDeck.exe') { throw 'Expected AIDeck.exe.' }

# .NET single-file manifest v6. Reject unexpected formats before creating a release ZIP.
$bytes = [IO.File]::ReadAllBytes($Exe)
$latin = [Text.Encoding]::GetEncoding(28591)
$signature = '8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae'
$needle = -join (0..31 | ForEach-Object { [char][Convert]::ToByte($signature.Substring($_ * 2, 2), 16) })
$pos = $latin.GetString($bytes,0,[Math]::Min(16MB,$bytes.Length)).IndexOf($needle,[StringComparison]::Ordinal)
if ($pos -lt 8) { throw 'Missing bundle header.' }
$reader = [IO.BinaryReader]::new([IO.MemoryStream]::new($bytes))
try {
    $reader.BaseStream.Position = [BitConverter]::ToInt64($bytes,$pos-8)
    if ($reader.ReadUInt32() -ne 6) { throw 'Unsupported bundle version.' }
    $null = $reader.ReadUInt32()
    $count = $reader.ReadInt32()
    $null = $reader.ReadString()
    $reader.BaseStream.Position += 40
    $found = $false
    $requiredAssets = @('AIDeck.pri','weave-dark.ico','weave-light.ico')
    for ($i = 0; $i -lt $count; $i++) {
        $offset = $reader.ReadInt64()
        $length = $reader.ReadInt64()
        $compressed = $reader.ReadInt64()
        $null = $reader.ReadByte()
        $name = $reader.ReadString().Replace('\','/')
        if ($name -match '(^|/)(userdata|build|\.git|tests|diagnostics|codex-profiles|agy-profiles)/' -or
            ($name -notmatch '\.(dll|winmd|pri|mui|ttf|ico|png)$' -and
             $name -notmatch '^(AIDeck\.(runtimeconfig|deps)|workloads(\.\w+)?)\.json$' -and
             $name -notin @('RestartAgent.exe','Microsoft.UI.Xaml/Assets/map.html','AboutAssets.txt'))) {
            throw "Unexpected bundle entry at index $i. Check publish inputs."
        }
        if ($name -in $requiredAssets) {
            $requiredAssets = @($requiredAssets | Where-Object { $_ -ne $name })
        }
        if ($name -ne 'AIDeck.dll') { continue }
        $found = $true
        if ($compressed) {
            $stream = [IO.MemoryStream]::new($bytes,$offset,$compressed)
            $inflater = [IO.Compression.DeflateStream]::new($stream,[IO.Compression.CompressionMode]::Decompress)
            $output = [IO.MemoryStream]::new()
            try { $inflater.CopyTo($output); $app = $output.ToArray() }
            finally { $inflater.Dispose(); $output.Dispose() }
        } else { $app = [byte[]]::new($length); [Array]::Copy($bytes,$offset,$app,0,$length) }
        if ($app.Length -ne $length) { throw 'Invalid application assembly.' }
        # Removing NULs can join unrelated metadata rows into an apparent address.
        # Scan UTF-8 resources and both byte alignments of UTF-16LE strings intact.
        foreach ($text in @(
            [Text.Encoding]::UTF8.GetString($app)
            [Text.Encoding]::Unicode.GetString($app)
            [Text.Encoding]::Unicode.GetString($app, 1, $app.Length - 1)
        )) {
            if ($text.IndexOf($PSScriptRoot,[StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                $text -match 'hooks\.slack\.com/services/[a-z0-9]{6}|xox[baprs]-[\w-]{13}|AIza[\w-]{30}|sk-[\w-]{25}|BEGIN .{0,12}PRIVATE[ ]KEY|[a-z]:[\\/]Users[\\/]|[\w.+-]+@(?!example\.|users\.noreply\.github)[\w.-]+\.[a-z]{2,}') {
                throw 'Possible private identifier or build path in application assembly.'
            }
        }
    }
    if (!$found) { throw 'Missing application assembly.' }
    if ($requiredAssets.Count) { throw "Missing bundle assets: $($requiredAssets -join ', ')" }
    Write-Output "PASS device bundle ($count entries)"
} finally { $reader.Dispose() }
