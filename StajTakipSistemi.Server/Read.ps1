
param([string]$FilePath)
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$asTaskAction = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' })[0]
Function Await($WinRtTask, $ResultType) {
    $asTask = $asTaskGeneric.MakeGenericMethod($ResultType)
    $netTask = $asTask.Invoke($null, @($WinRtTask))
    $netTask.Wait(-1) | Out-Null
    $netTask.Result
}
Function AwaitAction($WinRtTask) {
    $netTask = $asTaskAction.Invoke($null, @($WinRtTask))
    $netTask.Wait(-1) | Out-Null
}
[Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime] | Out-Null
[Windows.Storage.Streams.InMemoryRandomAccessStream,Windows.Storage.Streams,ContentType=WindowsRuntime] | Out-Null
[Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime] | Out-Null
[Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime] | Out-Null
[Windows.Data.Pdf.PdfDocument,Windows.Data.Pdf,ContentType=WindowsRuntime] | Out-Null
[Windows.Data.Pdf.PdfPageRenderOptions,Windows.Data.Pdf,ContentType=WindowsRuntime] | Out-Null

$ErrorActionPreference='Stop'
$file = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
$writer = New-Object Windows.Storage.Streams.DataWriter($file)
$writer.WriteBytes([IO.File]::ReadAllBytes($FilePath))
Await ($writer.StoreAsync()) ([uint32]) | Out-Null
$writer.DetachStream() | Out-Null
$file.Seek(0)
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
if ($null -eq $engine) { exit 0 }

$ext = [System.IO.Path]::GetExtension($FilePath).ToLowerInvariant()
$streams = @()
if ($ext -eq '.pdf') {
    $pdfDoc = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromStreamAsync($file)) ([Windows.Data.Pdf.PdfDocument])
    if ($pdfDoc.PageCount -ne 1) { exit 2 }
    $maxPages=1
    for ($p = 0; $p -lt $maxPages; $p++) {
        $page = $pdfDoc.GetPage([uint32]$p)
        $mem = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
        $opts = New-Object Windows.Data.Pdf.PdfPageRenderOptions
        if ($page.Size.Width -le 0 -or $page.Size.Height / $page.Size.Width -gt 4) { exit 2 }
        $opts.DestinationWidth = [uint32]1600
        AwaitAction ($page.RenderToStreamAsync($mem, $opts))
        $mem.Seek(0)
        $streams += $mem; break
    }
} else {
    $streams += $file
}

foreach ($s in $streams) {
    $decoder = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($s)) ([Windows.Graphics.Imaging.BitmapDecoder])
    if ([long]$decoder.PixelWidth * $decoder.PixelHeight -gt 12000000) { exit 2 }
    $bitmap = Await ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])

    $bgra = [Windows.Graphics.Imaging.SoftwareBitmap]::Convert($bitmap,[Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8)
    $size = 4 * $bgra.PixelWidth * $bgra.PixelHeight
    $buf = New-Object Windows.Storage.Streams.Buffer([uint32]$size)
    $bgra.CopyToBuffer($buf)
    $bytes = New-Object byte[] $size
    [Windows.Storage.Streams.DataReader]::FromBuffer($buf).ReadBytes($bytes)
    [IO.File]::WriteAllBytes("$FilePath.bgra", $bytes)
    Write-Output "SIZE $($bgra.PixelWidth) $($bgra.PixelHeight)"
    $res = Await ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
    $words = @()
    foreach ($line in $res.Lines) {
        foreach ($w in $line.Words) {
            $words += [PSCustomObject]@{ Text = $w.Text; X = $w.BoundingRect.X; Y = $w.BoundingRect.Y; R = ($w.BoundingRect.X + $w.BoundingRect.Width); H = $w.BoundingRect.Height }
        }
    }
    $rows = @()
    foreach ($w in ($words | Sort-Object Y, X)) {
        $placed = $false
        for ($i = $rows.Count - 1; $i -ge 0; $i--) {
            $tol = [Math]::Max(10, $rows[$i].H * 0.65)
            if ([Math]::Abs($w.Y - $rows[$i].Y) -le $tol) { $rows[$i].Items += $w; $placed = $true; break }
        }
        if (-not $placed) { $rows += [PSCustomObject]@{ Y = $w.Y; H = $w.H; Items = @($w) } }
    }
    foreach ($row in ($rows | Sort-Object Y)) {
        $items = $row.Items | Sort-Object X
        $sb = New-Object System.Text.StringBuilder
        $prevR = -1
        foreach ($it in $items) {
            if ($prevR -ge 0) {
                if (($it.X - $prevR) -gt ($it.H * 1.6)) { [void]$sb.Append("`t") } else { [void]$sb.Append(' ') }
            }
            [void]$sb.Append($it.Text)
            $prevR = $it.R
        }
        Write-Output $sb.ToString()
    }
}
