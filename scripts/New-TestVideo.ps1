function New-TestVideo {
    param(
        [Parameter(Mandatory)][string]$Path,
        [int]$Width = 96,
        [int]$Height = 64,
        [int]$Frames = 18
    )

    $frameBytes = $Width * $Height * 3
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

        # A bottom-up RGB DIB: blue on the bottom and red on the top. The split sits at the vertical center.
        $pixels = [byte[]]::new($frameBytes)
        $half = $frameBytes / 2
        for ($offset = 0; $offset -lt $half; $offset += 3) { $pixels[$offset] = 255 }
        for ($offset = $half + 2; $offset -lt $frameBytes; $offset += 3) { $pixels[$offset] = 255 }
        Chunk 'RIFF' {
            FourCC 'AVI '
            Chunk 'LIST' {
                FourCC 'hdrl'
                Chunk 'avih' { Words @(40000, ($frameBytes * 25), 0, 16, $Frames, 0, 1, $frameBytes, $Width, $Height, 0, 0, 0, 0) }
                Chunk 'LIST' {
                    FourCC 'strl'
                    Chunk 'strh' {
                        FourCC 'vids'
                        FourCC 'DIB '
                        Words @(0, 0, 0, 1, 25, 0, $Frames, $frameBytes, -1, 0)
                        foreach ($edge in 0, 0, $Width, $Height) { $writer.Write([int16]$edge) }
                    }
                    Chunk 'strf' {
                        Words @(40, $Width, $Height)
                        $writer.Write([int16]1)
                        $writer.Write([int16]24)
                        Words @(0, $frameBytes, 0, 0, 0, 0)
                    }
                }
            }
            Chunk 'LIST' {
                FourCC 'movi'
                for ($i = 0; $i -lt $Frames; $i++) { Chunk '00db' { $writer.Write($pixels) } }
            }
            Chunk 'idx1' {
                for ($i = 0; $i -lt $Frames; $i++) {
                    FourCC '00db'
                    Words @(16, (4 + $i * ($frameBytes + 8)), $frameBytes)
                }
            }
        }
    }
    finally { $writer.Dispose() }
}
