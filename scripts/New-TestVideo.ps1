function New-TestVideo {
    param(
        [Parameter(Mandatory)][string]$Path,
        [int]$Width = 96,
        [int]$Height = 64,
        [int]$Frames = 18,
        # Rgb24 is a bottom-up DIB. Yuy2 and Nv12 are top-down limited range BT.601 pictures like many cameras deliver.
        [ValidateSet('Rgb24', 'Yuy2', 'Nv12')][string]$Format = 'Rgb24'
    )

    $frameBytes = switch ($Format) { 'Rgb24' { $Width * $Height * 3 } 'Yuy2' { $Width * $Height * 2 } 'Nv12' { $Width * $Height * 3 / 2 } }
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($Path))
    try {
        function FourCC([string]$Id) { $writer.Write([Text.Encoding]::ASCII.GetBytes($Id)) }
        function Words([int[]]$Values) { foreach ($value in $Values) { $writer.Write($value) } }
        function Chunk([string]$Id, [scriptblock]$Body) {
            FourCC $Id
            $sizeField = $writer.BaseStream.Position
            $writer.Write(0)
            & $Body
            $end = $writer.BaseStream.Position
            $writer.BaseStream.Position = $sizeField
            $writer.Write([int]($end - $sizeField - 4))
            $writer.BaseStream.Position = $end
            if (($end - $sizeField) % 2 -ne 0) { $writer.Write([byte]0) }
        }

        # Red on the top half and blue on the bottom half. The split sits at the vertical center.
        $pixels = [byte[]]::new($frameBytes)
        function Repeat([byte[]]$Row, [int]$Offset, [int]$Count) {
            for ($i = 0; $i -lt $Count; $i++) { [Buffer]::BlockCopy($Row, 0, $pixels, $Offset + $i * $Row.Length, $Row.Length) }
        }
        function Pattern([byte[]]$Unit, [int]$Bytes) {
            $row = [byte[]]::new($Bytes)
            for ($i = 0; $i -lt $Bytes; $i += $Unit.Length) { [Buffer]::BlockCopy($Unit, 0, $row, $i, $Unit.Length) }
            , $row
        }
        switch ($Format) {
            'Rgb24' {
                # A bottom-up DIB stores the blue bottom half first.
                $blueRow = Pattern ([byte[]](255, 0, 0)) ($Width * 3)
                $redRow = Pattern ([byte[]](0, 0, 255)) ($Width * 3)
                Repeat $blueRow 0 ($Height / 2)
                Repeat $redRow ($Width * 3 * $Height / 2) ($Height / 2)
            }
            'Yuy2' {
                $redRow = Pattern ([byte[]](82, 90, 82, 240)) ($Width * 2)
                $blueRow = Pattern ([byte[]](41, 240, 41, 110)) ($Width * 2)
                Repeat $redRow 0 ($Height / 2)
                Repeat $blueRow ($Width * 2 * $Height / 2) ($Height / 2)
            }
            'Nv12' {
                $lumaBytes = $Width * $Height
                [Array]::Fill($pixels, [byte]82, 0, $lumaBytes / 2)
                [Array]::Fill($pixels, [byte]41, $lumaBytes / 2, $lumaBytes / 2)
                $redRow = Pattern ([byte[]](90, 240)) $Width
                $blueRow = Pattern ([byte[]](240, 110)) $Width
                Repeat $redRow $lumaBytes ($Height / 4)
                Repeat $blueRow ($lumaBytes + $Width * $Height / 4) ($Height / 4)
            }
        }
        $handler = switch ($Format) { 'Rgb24' { 'DIB ' } 'Yuy2' { 'YUY2' } 'Nv12' { 'NV12' } }
        $chunkId = if ($Format -eq 'Rgb24') { '00db' } else { '00dc' }
        $bits = switch ($Format) { 'Rgb24' { 24 } 'Yuy2' { 16 } 'Nv12' { 12 } }
        $compression = if ($Format -eq 'Rgb24') { 0 } else { [BitConverter]::ToInt32([Text.Encoding]::ASCII.GetBytes($handler), 0) }
        Chunk 'RIFF' {
            FourCC 'AVI '
            Chunk 'LIST' {
                FourCC 'hdrl'
                Chunk 'avih' { Words @(40000, ($frameBytes * 25), 0, 16, $Frames, 0, 1, $frameBytes, $Width, $Height, 0, 0, 0, 0) }
                Chunk 'LIST' {
                    FourCC 'strl'
                    Chunk 'strh' {
                        FourCC 'vids'
                        FourCC $handler
                        Words @(0, 0, 0, 1, 25, 0, $Frames, $frameBytes, -1, 0)
                        foreach ($edge in 0, 0, $Width, $Height) { $writer.Write([int16]$edge) }
                    }
                    Chunk 'strf' {
                        Words @(40, $Width, $Height)
                        $writer.Write([int16]1)
                        $writer.Write([int16]$bits)
                        Words @($compression, $frameBytes, 0, 0, 0, 0)
                    }
                }
            }
            Chunk 'LIST' {
                FourCC 'movi'
                for ($i = 0; $i -lt $Frames; $i++) { Chunk $chunkId { $writer.Write($pixels) } }
            }
            Chunk 'idx1' {
                for ($i = 0; $i -lt $Frames; $i++) {
                    FourCC $chunkId
                    Words @(16, (4 + $i * ($frameBytes + 8)), $frameBytes)
                }
            }
        }
    }
    finally { $writer.Dispose() }
}
