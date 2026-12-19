# Lists textures under a folder with size, dimensions, mip count and pixel format (DDS and PNG headers only).
param([string]$Dir)

function Read-Header([string]$path, [int]$count) {
    $fs = [System.IO.File]::OpenRead($path)
    try {
        $buf = New-Object byte[] $count
        [void]$fs.Read($buf, 0, $count)
        return $buf
    } finally { $fs.Close() }
}

foreach ($f in Get-ChildItem $Dir -Recurse -File | Where-Object { $_.Extension -match '^\.(dds|png)$' } | Sort-Object FullName) {
    $rel = $f.FullName.Substring($Dir.Length + 1)
    $info = ''
    if ($f.Extension -eq '.dds') {
        $h = Read-Header $f.FullName 148
        $height = [BitConverter]::ToUInt32($h, 12)
        $width = [BitConverter]::ToUInt32($h, 16)
        $mips = [BitConverter]::ToUInt32($h, 28)
        $pfFlags = [BitConverter]::ToUInt32($h, 80)
        $fourcc = [System.Text.Encoding]::ASCII.GetString($h, 84, 4).Trim([char]0)
        $bits = [BitConverter]::ToUInt32($h, 88)
        $caps2 = [BitConverter]::ToUInt32($h, 112)
        $fmt = if ($pfFlags -band 0x4) { $fourcc } else { "uncompressed ${bits}bpp flags=0x{0:X}" -f $pfFlags }
        if ($fourcc -eq 'DX10') { $fmt = "DX10 dxgi=" + [BitConverter]::ToUInt32($h, 128) }
        $cube = if ($caps2 -band 0x200) { ' CUBEMAP' } else { '' }
        $info = "{0}x{1} mips={2} {3}{4}" -f $width, $height, $mips, $fmt, $cube
    } else {
        $h = Read-Header $f.FullName 26
        [Array]::Reverse($h, 16, 4); [Array]::Reverse($h, 20, 4)
        $info = "{0}x{1} bitDepth={2} colorType={3}" -f [BitConverter]::ToUInt32($h, 16), [BitConverter]::ToUInt32($h, 20), $h[24], $h[25]
    }
    "{0,9:N1} MB  {1,-58} {2}" -f ($f.Length / 1MB), $rel, $info
}
