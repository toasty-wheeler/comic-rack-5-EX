# SPDX-License-Identifier: GPL-2.0
"""Builds ComicRack's web comic catalogue (WebComics.json) from dosage's comic list.

dosage (https://github.com/webcomics/dosage, MIT licence) knows how to walk through thousands of web
comics: where the newest strip is, how to find the strip image (XPath or regex) and how to get to
the previous strip. ComicRack's .cbw web comics work the same way, so each comic whose rules are
plain data (no custom Python code) becomes one catalogue entry.

Usage (needs Python 3.9+ and `pip install dosage==<version>`):
    python export_dosage.py ../../ComicRack/Output/WebComics.json
"""
import inspect
import json
import re
import sys
from collections import Counter
from urllib.parse import urljoin

import dosagelib
from dosagelib import helpers, scraper

# Hooks that only change file names or skip pages don't matter to ComicRack; the others replace
# how pages or links are found, which a .cbw file can't express
IGNORED_HOOKS = {"namer", "shouldSkipUrl"}
CODE_HOOKS = ("imageUrlModifier", "link_modifier", "getPrevUrl", "fetchUrls", "extract_image_urls", "getPage", "getComicStrip", "getStrips", "getIndexStripUrl")


def overridden(obj, name):
    """True if a dosage plugin (not the scraper base classes) defines `name`."""
    for cls in type(obj).__mro__:
        if cls.__module__.startswith("dosagelib.plugins") and name in cls.__dict__:
            return True
    return False


def starter_kind(obj):
    if not overridden(obj, "starter"):
        return "default"
    fn = getattr(type(obj), "starter")
    fn = getattr(fn, "__func__", fn)
    if fn is helpers.bounceStarter:
        # The newest strip is on the home page; the bounce only finds its permanent address
        return "default"
    if fn is helpers.indirectStarter:
        return "indirect"
    return "code"


DOSAGE_CLASS = re.compile(r"""d:class\(\s*(['"])([^'"]+)\1\s*\)""")


def convert_xpath(x):
    # dosage's d:class('a') is true when the element has the class a
    x = DOSAGE_CLASS.sub(lambda m: "contains(concat(' ', normalize-space(@class), ' '), ' %s ')" % m.group(2), x)
    # lxml reads "///a" as "//a"; .NET doesn't
    x = re.sub(r"/{3,}", "//", x)
    if "re:" in x or "d:" in x:
        return None  # EXSLT regular expressions and other extensions aren't available in .NET
    return x


def convert_regex(r):
    p = r.pattern if hasattr(r, "pattern") else r
    if not isinstance(p, str):
        return None
    # Python's named groups are written differently in .NET
    p = p.replace("(?P<", "(?<")
    p = re.sub(r"\(\?P=(\w+)\)", r"\\k<\1>", p)
    return p


def patterns(obj, value, parser):
    if value is None:
        return None
    items = list(value) if isinstance(value, (list, tuple)) else [value]
    out = []
    for item in items:
        if parser:
            if not isinstance(item, str):
                return None
            c = convert_xpath(item)
        else:
            c = convert_regex(item)
        if not c:
            return None
        out.append(c)
    return out


def main(target):
    scraper.scrapers.load()
    rules, rule_index, comics = [], {}, []
    skipped = Counter()
    for s in scraper.scrapers.all():
        if getattr(s, "endOfLife", False) and not getattr(s, "firstStripUrl", None):
            skipped["ended, no first strip"] += 1
            continue
        hook = next((h for h in CODE_HOOKS if overridden(s, h)), None)
        if hook:
            skipped["code: " + hook] += 1
            continue
        parser = isinstance(s, scraper.ParserScraper)
        if parser and getattr(s, "css", False):
            skipped["CSS selectors"] += 1
            continue
        if not parser and not isinstance(s, scraper.BasicScraper):
            skipped["other scraper type"] += 1
            continue
        start = starter_kind(s)
        image = patterns(s, getattr(s, "imageSearch", None), parser)
        prev = patterns(s, getattr(s, "prevSearch", None), parser)
        nxt = patterns(s, getattr(s, "nextSearch", None), parser)
        first = getattr(s, "firstStripUrl", None)
        if not image:
            skipped["no usable image rule"] += 1
            continue
        if first and nxt:
            # Forward from the first strip: new strips are found by looking for a next link on the last one
            mode, link, start_url = "next", nxt, urljoin(s.url or "", first)
        elif prev and start == "default" and s.url:
            # Backward from the newest strip on the home page, like dosage itself
            mode, link, start_url = "prev", prev, s.url
        else:
            skipped["no usable start or link rule (%s starter)" % start] += 1
            continue
        rule = {
            "kind": "xpath" if parser else "regex",
            "image": image,
            "link": link,
            "multi": bool(getattr(s, "multipleImagesPerStrip", False)),
        }
        key = json.dumps(rule, sort_keys=True)
        if key not in rule_index:
            rule_index[key] = len(rules)
            rules.append(rule)
        if not start_url.startswith(("http://", "https://")):
            skipped["no absolute start address"] += 1
            continue
        entry = {"name": s.name, "url": start_url, "home": s.url, "mode": mode, "rule": rule_index[key]}
        if getattr(s, "lang", "en") != "en":
            entry["lang"] = s.lang
        if getattr(s, "adult", False):
            entry["adult"] = True
        if getattr(s, "endOfLife", False):
            entry["ended"] = True
        comics.append(entry)
    comics.sort(key=lambda c: c["name"].lower())
    doc = {
        "source": "dosage %s (https://github.com/webcomics/dosage)" % dosagelib.__version__,
        "licence": "MIT. Copyright (C) 2004-2008 Tristan Seligmann and Jonathan Jacobs, (C) 2012-2014 Bastian Kleineidam, (C) 2015-2024 Tobias Gruetzmacher",
        "rules": rules,
        "comics": comics,
    }
    with open(target, "w", encoding="utf-8") as f:
        json.dump(doc, f, ensure_ascii=False, separators=(",", ":"))
    print("%d comics, %d distinct rules" % (len(comics), len(rules)))
    print("modes:", Counter(c["mode"] for c in comics))
    for reason, n in skipped.most_common():
        print("skipped %5d  %s" % (n, reason))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "WebComics.json")
