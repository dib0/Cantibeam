param([string[]]$Files)
$word = New-Object -ComObject Word.Application
$word.Visible = $false
$word.DisplayAlerts = 0
try {
  foreach ($f in $Files) {
    $doc = $word.Documents.Open($f, $false, $false, $false)
    foreach ($toc in $doc.TablesOfContents) { $toc.Update() }
    $doc.Fields.Update() | Out-Null
    foreach ($toc in $doc.TablesOfContents) { $toc.UpdatePageNumbers() }
    $doc.Save()
    $pdf = [IO.Path]::ChangeExtension($f, '.pdf')
    try { $doc.ExportAsFixedFormat($pdf, 17) } catch { Write-Output "export: $_" }
    try { $doc.Close($false) } catch { Write-Output "close: $_" }
    Write-Output "done $f"
  }
} finally { try { $word.Quit() } catch {} }
