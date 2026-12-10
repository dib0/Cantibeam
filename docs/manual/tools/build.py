"""Builds the translated manuals from the English one.

    python docs/manual/tools/build.py extract       English docx -> translations/en.json
    python docs/manual/tools/build.py check nl ...  compares translations with en.json
    python docs/manual/tools/build.py build nl ...  English docx + translations/<lang>.json -> Cantibeam-User-Manual-<lang>.docx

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


if __name__ == '__main__':
    command, langs = sys.argv[1], sys.argv[2:]
    if command == 'extract':
        extract()
    elif command == 'check':
        sys.exit(0 if all([check(l) for l in langs]) else 1)
    elif command == 'build':
        for l in langs:
            if l != 'en' and not check(l):
                sys.exit(1)
            build(l)
