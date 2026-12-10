# SPDX-License-Identifier: GPL-2.0
"""Turns HaruNeko website connectors into Downloads tab modules.

HaruNeko (https://github.com/manga-download/haruneko, Unlicense) has about 800 connectors written
in TypeScript. Most are built from a few templates:

- Madara and MangaStream (WordPress themes): the Downloads tab already has modules for these
  themes (Madara.lua and TSReader.lua from HDoujin Downloader), so the sites are added to two
  modules that reuse them: HaruNekoMadara.lua and HaruNekoMangaStream.lua.
- "Common" CSS sites: a title selector, a chapter list selector and a page image selector, with no
  custom code. Each becomes its own module with the selectors converted to XPath.

Sites whose connectors need custom code (their own FetchChapters, FetchPages, ... or selectors with
JavaScript extractors) are left out, as are domains another module already handles.

Usage (needs Python 3.9+ and `pip install cssselect`):
    python export_haruneko.py <haruneko checkout> <ComicRack.Downloader/Modules/lua/haruneko>
"""
import glob
import os
import re
import sys
from collections import Counter

from cssselect import GenericTranslator, SelectorError

LANGUAGES = {
    "Arabic": "Arabic", "Chinese": "Chinese", "English": "English", "French": "French", "German": "German",
    "Indonesian": "Indonesian", "Italian": "Italian", "Japanese": "Japanese", "Korean": "Korean",
    "Polish": "Polish", "Portuguese": "Portuguese", "Russian": "Russian", "Spanish": "Spanish",
    "Thai": "Thai", "Turkish": "Turkish", "Vietnamese": "Vietnamese", "Multilingual": "Multilingual",
}
# Connectors that replace these methods do something the templates can't
CODE_METHODS = ("FetchChapters", "FetchPages", "FetchImage", "FetchManga", "Initialize")
STRING = r"""(?:'((?:[^'\\]|\\.)*)'|"((?:[^"\\]|\\.)*)"|`([^`$]*)`)"""


def decorator_args(source, name):
    """The argument text of @name(...) (balanced parentheses), or None."""
    m = re.search(r"^@" + re.escape(name) + r"(?:<[\w\s|]+>)?\(", source, re.M)
    if not m:
        return None
    depth, i = 1, m.end()
    while i < len(source) and depth:
        c = source[i]
        if c in "'\"`":
            j = i + 1
            while j < len(source) and source[j] != c:
                j += 2 if source[j] == "\\" else 1
            i = j
        elif c == "(":
            depth += 1
        elif c == ")":
            depth -= 1
        i += 1
    return source[m.end():i - 1].strip()


def only_string(args):
    """The value if the arguments are exactly one string literal."""
    m = re.fullmatch(r"\s*" + STRING + r"\s*,?\s*", args or "")
    if not m:
        return None
    return next(g for g in m.groups() if g is not None)


def manga_css_selector(args):
    """@Common.MangaCSS(/pattern/, 'title selector'[, extractor]): the title selector. An extractor only
    changes how the title is cleaned up, so the element's text is close enough."""
    m = re.match(r"\s*/.+?/[a-z]*\s*,\s*" + STRING + r"\s*(?:,|$)", args or "", re.S)
    if not m:
        return None
    return next(g for g in m.groups()[:3] if g is not None)


def chapters_selector(args):
    """@Common.ChaptersSinglePageCSS('selector'[, undefined[, extractor]]). A second argument other than
    undefined means the list is on another page, which needs code."""
    m = re.match(r"\s*(?:<\w+>\s*)?\(?\s*" + STRING + r"\s*(?:,\s*(undefined|false|true)\s*)?(?:,|\)?\s*$)", args or "", re.S)
    if not m:
        return None
    return next(g for g in m.groups()[:3] if g is not None)


def pages_selector(args):
    """@Common.PagesSinglePageCSS('selector'[, element => element.getAttribute('attr')]): the selector
    and the attribute the image address comes from (None: the usual src/data-src)."""
    m = re.fullmatch(r"\s*(?:<\w+>\s*)?\(?\s*" + STRING + r"\s*(.*?)\s*\)?\s*", args or "", re.S)
    if not m:
        return None
    selector = next(g for g in m.groups()[:3] if g is not None)
    rest = m.group(4).strip().lstrip(",").strip()
    if not rest:
        return selector, None
    a = re.fullmatch(r"\(?(\w+)(?:\s*:\s*\w+)?\)?\s*=>\s*\1\.(?:getAttribute|dataset\.)\(?\s*" + STRING + r"?\s*\)?(\w*)\s*,?", rest)
    if not a:
        return None
    attr = next((g for g in a.groups()[1:4] if g is not None), None)
    if not attr and a.group(5):
        attr = "data-" + re.sub(r"([A-Z])", lambda c: "-" + c.group(1).lower(), a.group(5))
    return (selector, attr) if attr else None


def to_xpath(css):
    try:
        return GenericTranslator().css_to_xpath(css, prefix="//")
    except SelectorError:
        return None


def resolve_constants(source, path):
    """Replaces selector constants (const query = '...'; or Template.query from an imported template)
    with their string values, so decorators that use them can be read."""
    folder = os.path.dirname(path)
    values = {}
    def collect(text, prefix):
        for m in re.finditer(r"^(?:export )?const (\w+)\s*=\s*" + STRING + r"\s*;", text, re.M):
            values[prefix + m.group(1)] = next(g for g in m.groups()[1:] if g is not None)
    collect(source, "")
    for m in re.finditer(r"import \* as (\w+) from '(\./[^']+)'", source):
        f = os.path.normpath(os.path.join(folder, m.group(2)))
        for candidate in (f + ".ts", os.path.join(f, "index.ts")):
            if os.path.exists(candidate):
                with open(candidate, encoding="utf-8-sig") as fh:
                    collect(fh.read(), m.group(1) + ".")
                break
    if not values:
        return source
    names = sorted(values, key=len, reverse=True)
    pattern = re.compile(r"(?<![\w.'\"])(" + "|".join(re.escape(n) for n in names) + r")(?![\w(])")
    def quote(v):
        return "'" + v.replace("\\", "\\\\").replace("'", "\\'") + "'"
    out = []
    for line in source.splitlines(True):
        out.append(pattern.sub(lambda m: quote(values[m.group(1)]), line) if line.startswith("@") else line)
    return "".join(out)


def lua(s):
    return "'" + s.replace("\\", "\\\\").replace("'", "\\'") + "'"


def existing_domains(modules_folder):
    domains = set()
    for f in glob.glob(os.path.join(modules_folder, "**", "*.lua"), recursive=True):
        if os.sep + "haruneko" + os.sep in f:
            continue
        with open(f, encoding="utf-8", errors="replace") as fh:
            for m in re.finditer(r"""Domains\s*[.:]\s*Add\s*\(\s*['"]([^'"]+)['"]""", fh.read()):
                domains.add(m.group(1).lower().removeprefix("www."))
    return domains


def main(haruneko, target):
    websites = os.path.join(haruneko, "web", "src", "engine", "websites")
    modules_folder = os.path.dirname(os.path.abspath(target))
    taken = existing_domains(modules_folder)
    madara, stream, css_sites = [], [], []
    skipped = Counter()
    for path in sorted(glob.glob(os.path.join(websites, "*.ts"))):
        if path.endswith("_e2e.ts"):
            continue
        with open(path, encoding="utf-8-sig") as fh:
            src = fh.read()
        if "export default class" not in src:
            continue
        ctor = re.search(r"super\(\s*" + STRING + r"\s*,\s*" + STRING + r"\s*,\s*" + STRING + r"(.*?)\);", src, re.S)
        if not ctor:
            skipped["no constructor"] += 1
            continue
        g = [x for x in ctor.groups()[:9] if x is not None]
        ident, title, url = g[0], g[1], g[2]
        tags = ctor.group(10)
        lang = next((LANGUAGES[m] for m in re.findall(r"Tags\.Language\.(\w+)", tags) if m in LANGUAGES), "English")
        adult = bool(re.search(r"Tags\.Rating\.(Pornographic|Erotica)", tags))
        host = re.sub(r"^https?://", "", url).split("/")[0].lower().removeprefix("www.")
        if not host or "{" in host:
            skipped["no fixed domain"] += 1
            continue
        if host in taken:
            skipped["domain already supported"] += 1
            continue
        if any(re.search(r"public override (?:async )?%s\(" % m, src) for m in CODE_METHODS):
            skipped["custom code"] += 1
            continue
        decorators = set(re.findall(r"^@(\w+)\.", src, re.M))
        src = resolve_constants(src, path)
        site = {"id": ident, "title": title, "url": url, "host": host, "lang": lang, "adult": adult}
        if decorators == {"Madara"} or decorators == {"Madara", "Common"} and not decorator_args(src, "Common.MangaCSS"):
            madara.append(site)
            taken.add(host)
            continue
        if decorators == {"MangaStream"} or decorators == {"MangaStream", "Common"} and not decorator_args(src, "Common.MangaCSS"):
            stream.append(site)
            taken.add(host)
            continue
        title_css = manga_css_selector(decorator_args(src, "Common.MangaCSS"))
        chapters_css = chapters_selector(decorator_args(src, "Common.ChaptersSinglePageCSS"))
        pages = pages_selector(decorator_args(src, "Common.PagesSinglePageCSS"))
        pages_css, pages_attr = pages or (None, None)
        if decorators - {"Common"}:
            skipped["other template (%s)" % ", ".join(sorted(decorators - {"Common"}))] += 1
            continue
        single = chapters_css is None and decorator_args(src, "Common.ChaptersUniqueFromManga") is not None
        if not (title_css and (chapters_css or single) and pages_css):
            skipped["needs code or JavaScript"] += 1
            continue
        xp = [to_xpath(s) if s else "" for s in (title_css, chapters_css, pages_css)]
        xp[1] = xp[1] if chapters_css else True
        if not all(xp):
            skipped["selector can't be converted"] += 1
            continue
        site.update(title_xpath=xp[0], chapters_xpath=xp[1] if chapters_css else None, pages_xpath=xp[2], pages_attr=pages_attr)
        css_sites.append(site)
        taken.add(host)

    os.makedirs(target, exist_ok=True)
    for f in glob.glob(os.path.join(target, "*.lua")):
        os.remove(f)
    header = "-- Generated by tools/haruneko/export_haruneko.py from HaruNeko (https://github.com/manga-download/haruneko, Unlicense).\n-- Don't edit: changes are lost when it is generated again.\n\n"
    for name, base, sites in (("HaruNekoMadara", "Madara", madara), ("HaruNekoMangaStream", "TSReader", stream)):
        out = [header, 'require("%s")\n\n' % base, "function Register()\n\n    module.Name = %s\n" % lua(name)]
        for lang in sorted({s["lang"] for s in sites}):
            out.append("\n    module = module.New()\n    module.Language = %s\n" % lua(lang))
            for s in sorted((s for s in sites if s["lang"] == lang), key=lambda s: s["host"]):
                out.append("    module.Domains.Add(%s, %s)\n" % (lua(s["host"]), lua(s["title"])))
            out.append("    RegisterModule(module)\n")
        out.append("\nend\n")
        with open(os.path.join(target, name + ".lua"), "w", encoding="utf-8") as fh:
            fh.write("".join(out))
    for s in css_sites:
        name = "HaruNeko" + re.sub(r"\W", "", s["id"].title())
        chapters = (f"""function GetChapters()

    for node in dom.SelectElements({lua(s["chapters_xpath"])}) do
        local href = node.GetAttribute('href')
        if isempty(href) then href = node.SelectValue('.//a/@href') end
        if not isempty(href) then chapters.Add(href, node.InnerText:trim()) end
    end

    -- Sites list the newest chapter first
    chapters.Reverse()

end

""") if s["chapters_xpath"] else ""
        code = f"""{header}function Register()

    module.Name = {lua(s["title"])}
    module.Language = {lua(s["lang"])}
    module.Adult = {"true" if s["adult"] else "false"}

    module.Domains.Add({lua(s["host"])}, {lua(s["title"])})

end

function GetInfo()

    local title = dom.SelectElement({lua(s["title_xpath"])})
    info.Title = title.GetAttribute('content')
    if isempty(info.Title) then info.Title = title.InnerText:trim() end

end

{chapters}function GetPages()

    for img in dom.SelectElements({lua(s["pages_xpath"])}) do
        if img.GetAttribute('src') == '' and img.GetAttribute('data-src') == '' then
            local inner = img.SelectElement('.//img')
            if not isempty(inner) then img = inner end
        end
        local src = {("img.GetAttribute(" + lua(s["pages_attr"]) + ")") if s["pages_attr"] else "''"}
        if isempty(src) then src = img.GetAttribute('data-src') end
        if isempty(src) then src = img.GetAttribute('data-lazy-src') end
        if isempty(src) then src = img.GetAttribute('src') end
        if not isempty(src) then pages.Add(src:trim()) end
    end

end
"""
        with open(os.path.join(target, name + ".lua"), "w", encoding="utf-8") as fh:
            fh.write(code)
    print("Madara sites: %d, MangaStream sites: %d, CSS sites: %d (total %d)" % (len(madara), len(stream), len(css_sites), len(madara) + len(stream) + len(css_sites)))
    for reason, n in skipped.most_common():
        print("skipped %4d  %s" % (n, reason))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
