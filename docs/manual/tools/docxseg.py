"""Extract translatable paragraphs from a docx document.xml as tagged segments, and put translations back."""
import re, json, sys, html

PARA = re.compile(r'<w:p[ >].*?</w:p>', re.S)
RUN = re.compile(r'<w:r[ >].*?</w:r>|<w:r/>', re.S)

def runs_of(p):
    return [m for m in RUN.finditer(p)]

def rpr(r):
    m = re.search(r'<w:rPr>.*?</w:rPr>', r, re.S)
    return m.group(0) if m else ''

def cls(r):
    x = rpr(r)
    b = re.search(r'<w:b/>|<w:b w:val="(1|true)"/>', x) is not None
    i = re.search(r'<w:i/>|<w:i w:val="(1|true)"/>', x) is not None
    return ('b' if b else '') + ('i' if i else '')

def text_of(r):
    out = ''
    for m in re.finditer(r'<w:t(?: [^>]*)?>([^<]*)</w:t>|<w:tab/>', r):
        out += html.unescape(m.group(1)) if m.group(1) is not None else '\t'
    return out

def skip(p):
    if re.search(r'<w:pStyle w:val="(Inhopg|TOC|Kopvaninhoudsopgave)', p):
        return True
    if re.search(r'w:fldChar|w:drawing|w:instrText|w:hyperlink|w:br', p):
        return True
    return not any(text_of(r.group(0)).strip() for r in runs_of(p))

def segment(p):
    parts = []
    for r in runs_of(p):
        t = text_of(r.group(0))
        if not t:
            continue
        c = cls(r.group(0))
        if parts and parts[-1][0] == c:
            parts[-1][1] += t
        else:
            parts.append([c, t])
    if len(parts) == 1:
        return parts[0][1], parts[0][0]
    s = ''
    for c, t in parts:
        s += f'<{c}>{t}</{c}>' if c else t
    return s, ''

def extract(xml):
    segs = []
    for n, m in enumerate(PARA.finditer(xml)):
        p = m.group(0)
        if '<w:p ' in p[4:] or '<w:p>' in p[4:]:
            continue
        if skip(p):
            continue
        text, whole = segment(p)
        segs.append({'id': n, 'text': text, **({'style': whole} if whole else {})})
    return segs

def esc(t):
    return t.replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;')

def run(rp, t):
    out = ''
    pieces = t.split('\t')
    for k, piece in enumerate(pieces):
        if k:
            out += f'<w:r>{rp}<w:tab/></w:r>'
        if piece:
            out += f'<w:r>{rp}<w:t xml:space="preserve">{esc(piece)}</w:t></w:r>'
    return out

def rebuild(p, text):
    rs = runs_of(p)
    by = {}
    for r in rs:
        if text_of(r.group(0)):
            by.setdefault(cls(r.group(0)), rpr(r.group(0)))
    first = next(r for r in rs if text_of(r.group(0)))
    last = [r for r in rs if text_of(r.group(0))][-1]
    spans = []
    pos = 0
    for m in re.finditer(r'<(b|i|bi)>(.*?)</\1>', text, re.S):
        if m.start() > pos:
            spans.append(('', text[pos:m.start()]))
        spans.append((m.group(1), m.group(2)))
        pos = m.end()
    if pos < len(text):
        spans.append(('', text[pos:]))
    if len(spans) == 1 and spans[0][0] == '' and '' not in by:
        spans = [(next(iter(by)), spans[0][1])]
    new = ''.join(run(by.get(c, by.get('', next(iter(by.values())))), t) for c, t in spans)
    return p[:first.start()] + new + p[last.end():]

def apply(xml, segs):
    tr = {s['id']: s['text'] for s in segs}
    out, pos = [], 0
    for n, m in enumerate(PARA.finditer(xml)):
        if n in tr:
            out.append(xml[pos:m.start()])
            out.append(rebuild(m.group(0), tr[n]))
            pos = m.end()
    out.append(xml[pos:])
    return ''.join(out)

if __name__ == '__main__':
    cmd = sys.argv[1]
    if cmd == 'extract':
        xml = open(sys.argv[2], encoding='utf-8').read()
        json.dump(extract(xml), open(sys.argv[3], 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
    elif cmd == 'apply':
        xml = open(sys.argv[2], encoding='utf-8').read()
        segs = json.load(open(sys.argv[3], encoding='utf-8'))
        open(sys.argv[4], 'w', encoding='utf-8', newline='').write(apply(xml, segs))
