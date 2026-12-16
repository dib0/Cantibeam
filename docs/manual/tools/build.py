"""Builds the translated manuals from the English one.

    python docs/manual/tools/build.py extract       English docx -> translations/en.json
    python docs/manual/tools/build.py check nl ...  compares translations with en.json
    python docs/manual/tools/build.py build nl ...  English docx + translations/<lang>.json -> Cantibeam-User-Manual-<lang>.docx
    python docs/manual/tools/build.py resync        after Word saved the English docx: renumbers en.json and the translations

Then run tools/word.ps1 on each new docx (in pwsh 7) to update the table of contents and export the PDF.
"""
import json, os, re, sys, zipfile

TOOLS = os.path.dirname(os.path.abspath(__file__))
MANUAL = os.path.dirname(TOOLS)
sys.path.insert(0, TOOLS)
import docxseg as D

SOURCE = os.path.join(MANUAL, 'Cantibeam-User-Manual.docx')
TRANSLATIONS = os.path.join(MANUAL, 'translations')
META = {
    'en': ('en-US', 'Cantibeam user manual'),
    'nl': ('nl-NL', 'Cantibeam handleiding'),
    'de': ('de-DE', 'Cantibeam Benutzerhandbuch'),
    'fr': ('fr-FR', "Manuel d'utilisation de Cantibeam"),
    'es': ('es-ES', 'Manual de usuario de Cantibeam'),
}
TAGS = ['<b>', '</b>', '<i>', '</i>', '<bi>', '</bi>', '\t']


def english_xml():
    with zipfile.ZipFile(SOURCE) as z:
        return z.read('word/document.xml').decode('utf-8')


def load(lang):
    with open(os.path.join(TRANSLATIONS, f'{lang}.json'), encoding='utf-8') as f:
        return json.load(f)


def extract():
    segs = D.extract(english_xml())
    with open(os.path.join(TRANSLATIONS, 'en.json'), 'w', encoding='utf-8', newline='\n') as f:
        json.dump(segs, f, ensure_ascii=False, indent=1)
    print(f'{len(segs)} segments')


def check(lang):
    en, tr = load('en'), load(lang)
    problems = []
    if [s['id'] for s in en] != [s['id'] for s in tr]:
        problems.append('the segment ids differ from en.json: translate the changed segments again')
    else:
        for a, b in zip(en, tr):
            problems += [f"{a['id']}: {tag!r}" for tag in TAGS if a['text'].count(tag) != b['text'].count(tag)]
            if a.get('style') != b.get('style'):
                problems.append(f"{a['id']}: style")
    print(lang, 'ok' if not problems else problems[:20])
    return not problems


def build(lang):
    code, title = META[lang]
    doc = english_xml()
    if lang != 'en':
        doc = D.apply(doc, load(lang))
    out = os.path.join(MANUAL, 'Cantibeam-User-Manual' + ('' if lang == 'en' else f'-{lang}') + '.docx')
    tmp = out + '.tmp'
    with zipfile.ZipFile(SOURCE) as zin, zipfile.ZipFile(tmp, 'w', zipfile.ZIP_DEFLATED) as zout:
        for item in zin.infolist():
            data = zin.read(item.filename)
            if item.filename == 'word/document.xml':
                data = doc.encode('utf-8')
            elif item.filename == 'word/styles.xml':
                data = re.sub(rb'<w:lang w:val="[^"]*"', f'<w:lang w:val="{code}"'.encode(), data, count=1)
            elif item.filename == 'word/header1.xml':
                data = re.sub(rb'<w:t>[^<]*</w:t>', f'<w:t>{title}</w:t>'.replace("'", '&apos;').encode('utf-8'), data, count=1)
            elif item.filename == 'docProps/core.xml':
                data = re.sub(rb'<dc:title>[^<]*</dc:title>', f'<dc:title>{title}</dc:title>'.encode('utf-8'), data)
            zout.writestr(item, data)
    os.replace(tmp, out)
    print(out)


def resync():
    """Word adds or drops table-of-contents paragraphs when it saves the English docx, which moves the ids of
    every paragraph after them. The texts stay the same, so the segments are matched by position."""
    new = D.extract(english_xml())
    old = load('en')
    if [s['text'] for s in new] != [s['text'] for s in old]:
        sys.exit('The English text changed: run extract and translate the changed segments instead.')
    for lang in ['en'] + [l for l in META if l != 'en']:
        segs = load(lang)
        for s, n in zip(segs, new, strict=True):
            s['id'] = n['id']
        with open(os.path.join(TRANSLATIONS, f'{lang}.json'), 'w', encoding='utf-8', newline='\n') as f:
            json.dump(segs, f, ensure_ascii=False, indent=1)
    print(f'{len(new)} segments renumbered')


if __name__ == '__main__':
    command, langs = sys.argv[1], sys.argv[2:]
    if command == 'extract':
        extract()
    elif command == 'resync':
        resync()
    elif command == 'check':
        sys.exit(0 if all([check(l) for l in langs]) else 1)
    elif command == 'build':
        for l in langs:
            if l != 'en' and not check(l):
                sys.exit(1)
            build(l)
