# Translating the manual

The English manual, `docs/manual/Cantibeam-User-Manual.docx`, is the source. The translated manuals are built from it plus one file per language in `docs/manual/translations`. Each file holds a segment for every body paragraph (`id` is the paragraph's position in `word/document.xml`). Bold and italic text is marked with `<b>`, `<i>` and `<bi>` tags. The table of contents is left out because Word rebuilds it.

## After changing the English manual

1. `python docs/manual/tools/build.py extract` writes `translations/en.json` again.
2. Update each `translations/<lang>.json` to the new `en.json`: same ids in the same order, the same tags, and only `text` translated. A paragraph added or removed in the English manual shifts the ids after it. Menu, button and option names must be the program's own texts from `src/Cantibeam.App/Languages/<lang>.json`, without the `_` access key. The manuals address the reader as "je" (nl), "Sie" (de), "vous" (fr) and "usted" (es).
3. `python docs/manual/tools/build.py check nl de fr es` compares the ids, tags and tabs with `en.json`.
4. `python docs/manual/tools/build.py build nl de fr es` writes `Cantibeam-User-Manual-<lang>.docx`.
5. For each docx, in PowerShell 7 (Word COM fails in Windows PowerShell 5.1), run `pwsh -File docs/manual/tools/word.ps1 -Files <full path of the docx>`. Use one file per run, because Word disconnects after the PDF export. Word updates the table of contents and page numbers, saves the docx and exports the PDF. The `RPC_E_DISCONNECTED` message it prints at the end is harmless.
6. Word adds a line to the table of contents for a new heading when it saves the English docx, which moves the ids of the paragraphs after it. Run `python docs/manual/tools/build.py resync` after word.ps1 has saved the English docx, so the next build puts each translation in the right paragraph.

If Word says the PDF cannot be saved because it is read-only, export to another folder (open the docx read-only, `ExportAsFixedFormat` to a temp path) and copy the PDF over.

The screenshots come from the English program.
