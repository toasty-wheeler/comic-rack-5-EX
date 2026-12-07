"""Exports the supported-sites table of manga-downloader's README
(https://github.com/elboletaire/manga-downloader) to MangaDownloaderSites.json, which ComicRack
shows in its Supported Sites list. Only the site names and notes are taken, no code.

    python export_manga_downloader_sites.py [README.md]

Without an argument the README is read from GitHub.
"""
import json
import os
import re
import sys
import urllib.request

README_URL = "https://raw.githubusercontent.com/elboletaire/manga-downloader/main/README.md"

ROW = re.compile(r"^\|\s*\[(?P<domain>[^\]]+)\]\((?P<url>[^)]+)\)\s*(?P<star>\\\*)?\s*\|\s*(?P<notes>[^|]*)\|")


def main():
    if len(sys.argv) > 1:
        with open(sys.argv[1], encoding="utf-8") as f:
            text = f.read()
    else:
        with urllib.request.urlopen(README_URL) as r:
            text = r.read().decode("utf-8")
    sites = []
    for line in text.splitlines():
        m = ROW.match(line)
        if m:
            sites.append({
                "domain": m["domain"].strip().lower(),
                "url": m["url"].strip(),
                "notes": m["notes"].strip(),
                "browser": bool(m["star"]),
            })
    if len(sites) < 100:
        sys.exit(f"Only {len(sites)} sites found; the README's table changed")
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "MangaDownloaderSites.json")
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        json.dump(sites, f, ensure_ascii=False, indent=0)
    print(f"{len(sites)} sites, {sum(s['browser'] for s in sites)} need its browser mode -> {out}")


if __name__ == "__main__":
    main()
