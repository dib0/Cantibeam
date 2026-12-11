"""
Turns one of the portal's Markdown documents into a Word document in the style of the Cantibeam user manual.

Usage: python md2docx.py <template.docx> <input.md> <output.docx> [diagram-folder]

The template is the user manual (docs/manual/Cantibeam-User-Manual.docx): its styles, numbering, header, footer
and theme are kept and its body is replaced. It handles the Markdown the portal documents use: headings, paragraphs,
bullet and numbered lists, tables, fenced code blocks and inline bold, italic, code and links.

- The language line under the title and the hand-written contents list are left out; a Word table of contents
  (filled in by Word, see build-portal-docs.ps1) takes its place.
- Links to headings become links inside the document. Links to other Markdown files become plain text.
- A ```mermaid block becomes the picture diagram-<n>.png from the diagram folder (n counts from 1), when it exists.
"""

import re
import struct
import sys
import zipfile
from xml.sax.saxutils import escape

W_NS = 'xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"'
PAGE_WIDTH_TWIPS = 9026  # A4 minus 2.54 cm margins
EMU_PER_TWIP = 635


def slug(text):
    """The anchor GitHub gives a heading."""
    text = re.sub(r"[`*_]|\[([^\]]*)\]\([^)]*\)", lambda m: m.group(1) or "", text.strip().lower())
    text = re.sub(r"[^\w\- ]", "", text)
    return text.replace(" ", "-")


class Converter:
    def __init__(self, diagrams):
        self.body = []
        self.rels = []          # (id, type, target, external)
        self.media = {}         # name in the package -> bytes
        self.nums = []          # numIds of numbered lists, each restarting at 1
        self.bookmarks = {}     # slug -> bookmark name
        self.diagrams = diagrams
        self.diagram_count = 0
        self.title = ""
        self.contents_title = "Contents"
        self.next_bookmark = 0

    # ---- inline text -------------------------------------------------------------------------------------------

    def rel(self, kind, target, external=False):
        rid = f"rIdMd{len(self.rels) + 1}"
        self.rels.append((rid, kind, target, external))
        return rid

    def runs(self, text, base=""):
        """Word runs for a piece of Markdown text with inline markup."""
        out = []
        pattern = re.compile(r"`([^`]+)`|\*\*(.+?)\*\*|\*(.+?)\*|\[([^\]]+)\]\(([^)]+)\)")
        pos = 0
        for m in pattern.finditer(text):
            if m.start() > pos:
                out.append(self.run(text[pos:m.start()], base))
            if m.group(1) is not None:
                out.append(self.run(m.group(1), base + '<w:rFonts w:ascii="Consolas" w:hAnsi="Consolas"/><w:shd w:val="clear" w:color="auto" w:fill="EEF0F4"/>'))
            elif m.group(2) is not None:
                out.extend(self.runs(m.group(2), base + "<w:b/>"))
            elif m.group(3) is not None:
                out.extend(self.runs(m.group(3), base + "<w:i/>"))
            else:
                out.append(self.link(m.group(4), m.group(5), base))
            pos = m.end()
        if pos < len(text):
            out.append(self.run(text[pos:], base))
        return "".join(out)

    @staticmethod
    def run(text, props=""):
        text = text.replace("\\|", "|")
        rpr = f"<w:rPr>{props}</w:rPr>" if props else ""
        return f'<w:r>{rpr}<w:t xml:space="preserve">{escape(text)}</w:t></w:r>'

    def link(self, label, target, base):
        inner = self.runs(label, base + '<w:rStyle w:val="Hyperlink"/>')
        if target.startswith("#"):
            return f'<w:hyperlink w:anchor="@@{escape(target[1:])}@@" w:history="1">{inner}</w:hyperlink>'
        if re.match(r"https?://|mailto:", target):
            rid = self.rel("http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink", target, True)
            return f'<w:hyperlink r:id="{rid}" w:history="1">{inner}</w:hyperlink>'
        return self.runs(label, base)  # another Markdown file: not part of this document

    # ---- blocks ------------------------------------------------------------------------------------------------

    def para(self, text, style=None, extra_ppr="", base=""):
        ppr = (f'<w:pStyle w:val="{style}"/>' if style else "") + extra_ppr
        self.body.append(f"<w:p>{'<w:pPr>' + ppr + '</w:pPr>' if ppr else ''}{self.runs(text, base)}</w:p>")

    def heading(self, level, text):
        name = f"_md{self.next_bookmark}"
        self.next_bookmark += 1
        self.bookmarks.setdefault(slug(text), name)
        style = {2: "Kop1", 3: "Kop2"}.get(level, "Kop3")
        n = self.next_bookmark
        self.body.append(
            f'<w:p><w:pPr><w:pStyle w:val="{style}"/></w:pPr><w:bookmarkStart w:id="{n}" w:name="{name}"/>'
            f'{self.runs(text)}<w:bookmarkEnd w:id="{n}"/></w:p>')

    def title_page(self, title):
        main, _, sub = title.partition(": ")
        self.body.append(
            '<w:p><w:pPr><w:spacing w:before="2400" w:after="200"/></w:pPr>'
            + self.run(main, '<w:b/><w:color w:val="2E4A9E"/><w:sz w:val="72"/><w:szCs w:val="72"/>') + "</w:p>")
        if sub:
            self.body.append('<w:p><w:pPr><w:spacing w:after="600"/></w:pPr>'
                             + self.run(sub, '<w:color w:val="333333"/><w:sz w:val="40"/><w:szCs w:val="40"/>') + "</w:p>")

    def contents(self):
        self.body.append('<w:p><w:r><w:br w:type="page"/></w:r></w:p>')
        self.body.append('<w:p><w:pPr><w:spacing w:after="200"/></w:pPr>'
                         + self.run(self.contents_title, '<w:b/><w:color w:val="2E4A9E"/><w:sz w:val="36"/><w:szCs w:val="36"/>') + "</w:p>")
        self.body.append(
            '<w:p><w:r><w:fldChar w:fldCharType="begin" w:dirty="true"/></w:r>'
            '<w:r><w:instrText xml:space="preserve"> TOC \\o "1-2" \\h \\z \\u </w:instrText></w:r>'
            '<w:r><w:fldChar w:fldCharType="separate"/></w:r>' + self.run("…")
            + '<w:r><w:fldChar w:fldCharType="end"/></w:r></w:p>')
        self.body.append('<w:p><w:r><w:br w:type="page"/></w:r></w:p>')

    def list_item(self, text, numbered, num_id):
        ppr = f'<w:pStyle w:val="Lijstalinea"/><w:numPr><w:ilvl w:val="0"/><w:numId w:val="{num_id if numbered else 2}"/></w:numPr><w:spacing w:after="60"/>'
        self.para(text, extra_ppr=ppr)

    def code(self, lines, language):
        if language == "mermaid":
            self.diagram_count += 1
            if self.picture(f"diagram-{self.diagram_count}.png"):
                return
        for i, line in enumerate(lines or [""]):
            spacing = f'<w:spacing w:before="{120 if i == 0 else 0}" w:after="{120 if i == len(lines) - 1 else 0}" w:line="240" w:lineRule="auto"/>'
            ppr = ('<w:shd w:val="clear" w:color="auto" w:fill="F3F4F7"/>' + spacing
                   + '<w:ind w:left="113" w:right="113"/><w:keepLines/>' + ("<w:keepNext/>" if i < len(lines) - 1 else ""))
            self.body.append(f"<w:p><w:pPr>{ppr}</w:pPr>"
                             + self.run(line, '<w:rFonts w:ascii="Consolas" w:hAnsi="Consolas"/><w:sz w:val="17"/><w:szCs w:val="17"/>') + "</w:p>")

    def picture(self, name):
        if not self.diagrams:
            return False
        try:
            data = open(f"{self.diagrams}/{name}", "rb").read()
        except OSError:
            return False
        width, height = struct.unpack(">II", data[16:24])
        cx = min(PAGE_WIDTH_TWIPS * EMU_PER_TWIP, width * 9525 // 3)  # rendered at 3x scale
        cy = cx * height // width
        max_cy = 21 * 360000  # at most 21 cm high
        if cy > max_cy:
            cx, cy = cx * max_cy // cy, max_cy
        package_name = f"media/portal-{name}"
        self.media[package_name] = data
        rid = self.rel("http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", package_name)
        n = 1000 + self.diagram_count
        self.body.append(
            f'<w:p><w:pPr><w:jc w:val="center"/><w:spacing w:before="120" w:after="200"/></w:pPr><w:r><w:drawing>'
            f'<wp:inline distT="0" distB="0" distL="0" distR="0" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing">'
            f'<wp:extent cx="{cx}" cy="{cy}"/><wp:docPr id="{n}" name="Diagram {self.diagram_count}"/>'
            f'<a:graphic xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture">'
            f'<pic:pic xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:nvPicPr><pic:cNvPr id="{n}" name="{name}"/><pic:cNvPicPr/></pic:nvPicPr>'
            f'<pic:blipFill><a:blip r:embed="{rid}" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>'
            f'<pic:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></pic:spPr></pic:pic>'
            f'</a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>')
        return True

    def table(self, rows):
        cells = [[c.strip() for c in re.split(r"(?<!\\)\|", r.strip().strip("|"))] for r in rows]
        header, body = cells[0], [r for r in cells[2:]]
        cols = len(header)
        # Column widths follow the longest text in each column, within limits.
        lengths = [max(8, min(60, max(len(re.sub(r"[`*]", "", r[i])) if i < len(r) else 0 for r in [header] + body))) for i in range(cols)]
        total = sum(lengths)
        widths = [PAGE_WIDTH_TWIPS * n // total for n in lengths]
        widths[-1] += PAGE_WIDTH_TWIPS - sum(widths)
        border = "".join(f'<w:{s} w:val="single" w:sz="4" w:space="0" w:color="BFC5D2"/>' for s in ("top", "left", "bottom", "right"))
        margins = '<w:tcMar><w:top w:w="60" w:type="dxa"/><w:left w:w="100" w:type="dxa"/><w:bottom w:w="60" w:type="dxa"/><w:right w:w="100" w:type="dxa"/></w:tcMar>'
        empty_header = all(not h for h in header)

        def row(values, is_header):
            tr = "<w:tr><w:trPr><w:cantSplit/>" + ("<w:tblHeader/>" if is_header else "") + "</w:trPr>"
            for i in range(cols):
                value = values[i] if i < len(values) else ""
                fill = '<w:shd w:val="clear" w:color="auto" w:fill="DCE3F3"/>' if is_header or (empty_header and i == 0) else ""
                tr += (f'<w:tc><w:tcPr><w:tcW w:w="{widths[i]}" w:type="dxa"/><w:tcBorders>{border}</w:tcBorders>{fill}{margins}</w:tcPr>'
                       f'<w:p><w:pPr><w:spacing w:after="0"/></w:pPr>{self.runs(value, "<w:b/>" if is_header else "")}</w:p></w:tc>')
            return tr + "</w:tr>"

        grid = "".join(f'<w:gridCol w:w="{w}"/>' for w in widths)
        xml = (f'<w:tbl><w:tblPr><w:tblW w:w="{PAGE_WIDTH_TWIPS}" w:type="dxa"/><w:tblLayout w:type="fixed"/>'
               f'<w:tblLook w:val="04A0" w:firstRow="1" w:lastRow="0" w:firstColumn="1" w:lastColumn="0" w:noHBand="0" w:noVBand="1"/></w:tblPr>'
               f'<w:tblGrid>{grid}</w:tblGrid>')
        if not empty_header:
            xml += row(header, True)
        xml += "".join(row(r, False) for r in body) + "</w:tbl>"
        self.body.append(xml)
        self.body.append('<w:p><w:pPr><w:spacing w:after="0"/></w:pPr></w:p>')

    # ---- document ----------------------------------------------------------------------------------------------

    def convert(self, markdown):
        lines = markdown.replace("\r\n", "\n").split("\n")
        i = 0
        paragraph = []
        list_kind = None
        num_id = None

        def flush():
            if paragraph:
                self.para(" ".join(paragraph), extra_ppr='<w:spacing w:after="120"/>')
                paragraph.clear()

        while i < len(lines):
            line = lines[i]
            stripped = line.strip()
            if stripped.startswith("```"):
                flush()
                language = stripped[3:].strip()
                block = []
                i += 1
                while i < len(lines) and not lines[i].strip().startswith("```"):
                    block.append(lines[i])
                    i += 1
                self.code(block, language)
                list_kind = None
                i += 1
                continue
            heading = re.match(r"^(#{1,6}) (.+)$", line)
            if heading:
                flush()
                list_kind = None
                level, text = len(heading.group(1)), heading.group(2).strip()
                if level == 1:
                    self.title = text
                    self.title_page(text)
                    # Optional language line and introduction stay on the title page; the contents follow.
                    i += 1
                    intro = []
                    while i < len(lines) and not lines[i].startswith("## "):
                        intro.append(lines[i])
                        i += 1
                    intro_text = "\n".join(l for l in intro if not re.match(r"^\*[^*]+: \[", l.strip()))
                    self.contents_pending = intro_text
                    continue
                if level == 2 and self.is_contents(lines, i):
                    self.contents_title = text
                    i += 1
                    while i < len(lines) and (not lines[i].strip() or re.match(r"^\s*(\d+\.|-) \[", lines[i])):
                        i += 1
                    continue
                if getattr(self, "contents_pending", None) is not None:
                    pending, self.contents_pending = self.contents_pending, None
                    self.convert_intro(pending)
                self.heading(level, text)
                i += 1
                continue
            if stripped.startswith("|") and i + 1 < len(lines) and re.match(r"^\s*\|[\s:|-]+\|\s*$", lines[i + 1]):
                flush()
                list_kind = None
                rows = []
                while i < len(lines) and lines[i].strip().startswith("|"):
                    rows.append(lines[i])
                    i += 1
                self.table(rows)
                continue
            item = re.match(r"^(\d+)\. (.+)$|^[-*] (.+)$", line)
            if item:
                flush()
                numbered = item.group(1) is not None
                text = item.group(2) if numbered else item.group(3)
                i += 1
                while i < len(lines) and lines[i].startswith(" ") and lines[i].strip() and not re.match(r"^\s*```", lines[i]):
                    text += " " + lines[i].strip()
                    i += 1
                if numbered and list_kind != "numbered":
                    num_id = 100 + len(self.nums)
                    self.nums.append(num_id)
                list_kind = "numbered" if numbered else "bullet"
                self.list_item(text, numbered, num_id)
                continue
            if not stripped:
                flush()
                # A blank line ends a numbered list unless the next line continues it.
                if list_kind and not (i + 1 < len(lines) and re.match(r"^(\d+\.|[-*]) ", lines[i + 1])):
                    list_kind = None
                i += 1
                continue
            if list_kind and line.startswith(" "):
                # A paragraph inside a list item: show it indented under the item.
                self.para(stripped, extra_ppr='<w:ind w:left="720"/><w:spacing w:after="60"/>')
                i += 1
                continue
            list_kind = None
            paragraph.append(stripped)
            i += 1
        flush()

    def convert_intro(self, text):
        """The text between the title and the first section: on the title page, then the contents."""
        if text.strip():
            inner = Converter(self.diagrams)
            inner.rels, inner.nums, inner.bookmarks = self.rels, self.nums, self.bookmarks
            inner.convert(text)
            self.body.extend(inner.body)
        self.contents()

    @staticmethod
    def is_contents(lines, i):
        following = [l for l in lines[i + 1:i + 12] if l.strip()]
        return bool(following) and all(re.match(r"^\s*(\d+\.|-) \[[^\]]+\]\(#", l) for l in following[:3])


def build(template, source, target, diagrams=None):
    converter = Converter(diagrams)
    converter.convert(open(source, encoding="utf-8").read())
    if getattr(converter, "contents_pending", None) is not None:
        converter.convert_intro(converter.contents_pending)
    body = "".join(converter.body)
    # Links to headings point at the headings' bookmarks; an unknown anchor becomes the top of the document.
    body = re.sub(r'w:anchor="@@([^"]*)@@"', lambda m: f'w:anchor="{converter.bookmarks.get(m.group(1), "_top")}"', body)

    with zipfile.ZipFile(template) as zin, zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as zout:
        for item in zin.infolist():
            data = zin.read(item.filename)
            name = item.filename
            if name.startswith("word/media/"):
                continue  # the manual's screenshots
            if name == "word/document.xml":
                xml = data.decode("utf-8")
                start = xml.index("<w:body>") + len("<w:body>")
                sect = xml.rindex("<w:sectPr")
                data = (xml[:start] + body + xml[sect:]).encode("utf-8")
            elif name == "word/_rels/document.xml.rels":
                xml = data.decode("utf-8")
                xml = re.sub(r'<Relationship [^>]*Target="media/[^"]*"/>', "", xml)
                extra = "".join(
                    f'<Relationship Id="{rid}" Type="{kind}" Target="{escape(t, {chr(34): "&quot;"})}"{" TargetMode=\"External\"" if ext else ""}/>'
                    for rid, kind, t, ext in converter.rels)
                data = xml.replace("</Relationships>", extra + "</Relationships>").encode("utf-8")
            elif name == "word/numbering.xml":
                xml = data.decode("utf-8")
                extra = "".join(
                    f'<w:num w:numId="{n}"><w:abstractNumId w:val="5"/><w:lvlOverride w:ilvl="0"><w:startOverride w:val="1"/></w:lvlOverride></w:num>'
                    for n in converter.nums)
                data = xml.replace("</w:numbering>", extra + "</w:numbering>").encode("utf-8")
            elif name == "word/header1.xml":
                header = converter.title.replace(": ", " - ") if converter.title else ""
                data = data.decode("utf-8").replace("Cantibeam user manual", escape(header)).encode("utf-8")
            elif name == "[Content_Types].xml":
                xml = data.decode("utf-8")
                if 'Extension="png"' not in xml:
                    xml = xml.replace("<Default ", '<Default Extension="png" ContentType="image/png"/><Default ', 1)
                data = xml.encode("utf-8")
            elif name == "docProps/core.xml":
                data = re.sub(r"<dc:title>.*?</dc:title>|<dc:title/>", f"<dc:title>{escape(converter.title)}</dc:title>", data.decode("utf-8")).encode("utf-8")
            zout.writestr(item, data)
        for name, data in converter.media.items():
            zout.writestr("word/" + name, data)


if __name__ == "__main__":
    if len(sys.argv) not in (4, 5):
        sys.exit(__doc__)
    build(sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4] if len(sys.argv) == 5 else None)
