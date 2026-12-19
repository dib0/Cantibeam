<#
.SYNOPSIS
    Builds the Word and PDF versions of the architecture document and the portal guides from their Markdown sources.

.DESCRIPTION
    For the architecture document and the installation and user guides (in every language) this:
      1. converts the Markdown to Word with md2docx.py, in the style of the user manual;
      2. opens the result in Word, fills in the table of contents, saves it and exports a PDF.

    Needs Python 3 and Microsoft Word. Run it from PowerShell 7 (pwsh): Word's COM interface fails to load in
    Windows PowerShell 5.1.

    The diagrams of the architecture document are rendered beforehand into -DiagramFolder as diagram-1.png,
    diagram-2.png and so on, in the order of the ```mermaid blocks (for example with the Mermaid CLI:
    mmdc -i diagram-1.mmd -o diagram-1.png -s 3 -b white). Without them the Mermaid source is shown as code.

.EXAMPLE
    pwsh build/docs/build-portal-docs.ps1 -DiagramFolder $env:TEMP/portal-diagrams

.EXAMPLE
    pwsh build/docs/build-portal-docs.ps1 -DiagramFolder $env:TEMP/portal-diagrams -Only docs/architecture.md

    Builds one document; -Only takes a pattern on the Markdown path.
#>
param(
    [string] $DiagramFolder = "",
    [string] $Only = "*"
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "../..")
$template = Join-Path $root "docs/manual/Cantibeam-User-Manual.docx"
$converter = Join-Path $PSScriptRoot "md2docx.py"

# Markdown source -> output name without extension, next to the source.
$documents = [ordered]@{
    "docs/architecture.md" = "docs/Cantibeam-Architecture"
}
foreach ($language in "", ".nl", ".de", ".fr", ".es") {
    $suffix = if ($language) { "-" + $language.TrimStart(".") } else { "" }
    $documents["docs/portal/guides/installation$language.md"] = "docs/portal/guides/Cantibeam-Portal-Installation$suffix"
    $documents["docs/portal/guides/user-guide$language.md"] = "docs/portal/guides/Cantibeam-Portal-User-Guide$suffix"
}

foreach ($source in @($documents.Keys)) { if ($source -notlike $Only) { $documents.Remove($source) } }
if ($documents.Count -eq 0) { throw "No document matches $Only." }

foreach ($source in $documents.Keys) {
    $output = Join-Path $root $documents[$source]
    $arguments = @($converter, $template, (Join-Path $root $source), "$output.docx")
    if ($source -like "*architecture.md" -and $DiagramFolder) { $arguments += $DiagramFolder }
    & python @arguments
    if ($LASTEXITCODE -ne 0) { throw "Converting $source failed." }
}

$word = New-Object -ComObject Word.Application
$word.Visible = $false
$word.DisplayAlerts = 0
try {
    foreach ($source in $documents.Keys) {
        $output = Join-Path $root $documents[$source]
        $document = $word.Documents.Open("$output.docx")
        try {
            foreach ($toc in $document.TablesOfContents) { $toc.Update() }
            $document.Save()
            $document.ExportAsFixedFormat("$output.pdf", 17)  # 17 = PDF
            Write-Host "Built $($documents[$source]).docx and .pdf"
        }
        finally {
            try { $document.Close([ref]0) } catch { }  # Word may already have let go of the document after the export
        }
    }
}
finally {
    try { $word.Quit() } catch { }
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($word) | Out-Null
}
