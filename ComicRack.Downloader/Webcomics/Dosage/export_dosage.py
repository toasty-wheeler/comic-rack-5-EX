# Exports the comic definitions of dosage (https://github.com/webcomics/dosage, MIT) to
# DosageComics.json, which ComicRack's webcomic reader (DosageScraper.cs) uses.
#
#   python -m venv venv && venv\Scripts\python -m pip install dosage
#   venv\Scripts\python export_dosage.py
#
# Only comics that dosage describes with plain data are exported: the page/image/previous
# searches, a start rule (fixed page, "indirect" or "bounce") and the families whose extra code
# ComicRack reproduces (ComicFury and KeenSpot skip pages without images, GoComics keeps its
# image in JSON; GoComics itself is left out, see EXCLUDED_FAMILIES). Comics with their own Python code, API-based ones and the families ComicRack
# already handles with site modules (Webtoons, Tapas, MangaDex) are left out.
import json
import re
import sys
from collections import Counter

from dosagelib import helpers, scraper
from dosagelib.scraper import BasicScraper, ParserScraper

OVERRIDES = ['getPrevUrl', 'fetchUrls', 'getPage', 'getComicStrip', 'extract_image_urls',
             'imageUrlModifier', 'link_modifier', 'shouldSkipUrl', 'match', '_parse_page',
             'getStripsFor', 'getStrips', 'isfirststrip', 'fetchText', 'starter']
REPRODUCED = {('shouldSkipUrl', 'ComicFury'), ('shouldSkipUrl', 'KeenSpot'),
              ('imageUrlModifier', 'GoComics')}
# GoComics answers every client that isn't a web browser with 403 (dosage included); ComicRack
# doesn't pretend to be a browser, so these comics would only fail
EXCLUDED_FAMILIES = {'GoComics'}


def patterns(value):
    """XPath strings as they are; Python regexes converted to .NET syntax."""
    if value is None:
        return None
    seq = value if isinstance(value, (list, tuple)) else [value]
    result = []
    for x in seq:
        if hasattr(x, 'pattern'):
            s = re.sub(r'\(\?P<', '(?<', x.pattern)
            s = re.sub(r'\(\?P=(\w+)\)', lambda m: chr(92) + 'k<' + m.group(1) + '>', s)
            if x.flags & re.S:
                s = '(?s)' + s
            if x.flags & re.I:
                s = '(?i)' + s
            result.append(s)
        else:
            result.append(x)
    return result


def main():
    scraper.scrapers.load()
    counts = Counter()
    out = []
    for s in scraper.scrapers.all():
        cls = type(s)
        if s.name.split('/')[0] in EXCLUDED_FAMILIES and '/' in s.name:
            counts['excluded'] += 1
            continue
        if not issubclass(cls, (ParserScraper, BasicScraper)):
            counts['api'] += 1
            continue
        base = ParserScraper if issubclass(cls, ParserScraper) else BasicScraper
        start = None
        json_image = False
        unsupported = False
        for name in OVERRIDES:
            f = getattr(cls, name, None)
            if f is getattr(base, name, None):
                continue
            if name == 'starter' and f is helpers.indirectStarter:
                start = 'indirect'
            elif name == 'starter' and f is helpers.bounceStarter:
                start = 'bounce'
            elif (name, f.__qualname__.split('.')[0]) in REPRODUCED:
                json_image = json_image or name == 'imageUrlModifier'
            else:
                unsupported = True
        if s.getDisabledReasons():
            counts['disabled'] += 1
            continue
        if unsupported or not s.imageSearch or not s.url:
            counts['code'] += 1
            continue
        d = {'name': s.name, 'kind': 'xpath' if base is ParserScraper else 'regex', 'url': s.url}
        if s.firstStripUrl:
            d['first'] = s.firstStripUrl
        d['image'] = patterns(s.imageSearch)
        if s.prevSearch:
            d['prev'] = patterns(s.prevSearch)
        if s.multipleImagesPerStrip:
            d['multi'] = True
        if s.adult:
            d['adult'] = True
        if s.endOfLife:
            d['ended'] = True
        if s.lang != 'en':
            d['lang'] = s.lang
        if json_image:
            d['imageJson'] = 'url'
        if start == 'indirect':
            d['start'] = 'indirect'
            d['latest'] = patterns(s.latestSearch)
            if getattr(s, 'startUrl', None):
                d['startUrl'] = s.startUrl
        elif start == 'bounce':
            d['start'] = 'bounce'
            d['next'] = patterns(s.nextSearch)
        counts['exported'] += 1
        out.append(d)
    out.sort(key=lambda d: d['name'].lower())
    print(dict(counts), file=sys.stderr)
    with open('DosageComics.json', 'w', encoding='utf-8') as f:
        json.dump(out, f, separators=(',', ':'), ensure_ascii=False)


if __name__ == '__main__':
    main()
