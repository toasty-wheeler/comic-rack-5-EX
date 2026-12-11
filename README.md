# comic-rack-5-EX

A fork of [ComicRack Community Edition](https://github.com/maforget/ComicRackCE) by maforget. Everything below the line is the upstream README. The download links there are for upstream builds and do not include the changes listed here.

## What this fork changes

### Downloads tab
- A **Downloads** tab (next to Folders) downloads galleries and series from a pasted link, using the open-source [HDoujin Downloader site modules](https://github.com/HDoujinDownloader/HDoujinDownloader-modules) (MIT). The modules run in an embedded Lua engine; the HDoujin Downloader app itself is not used.
- About 190 more sites come from [HaruNeko](https://github.com/manga-download/haruneko) (Unlicense), in `Modules/lua/haruneko/`. Madara and MangaStream sites reuse the existing theme modules; sites that HaruNeko describes only with page selectors get their own module. Sites whose HaruNeko connector needs custom code, or that a module already covers, are left out. `tools/haruneko/export_haruneko.py` regenerates them from a newer HaruNeko checkout.
- You can pick chapters, choose the output format (CBZ, CB7, CBT, PDF or folder, with ComicInfo.xml metadata) and update modules. Downloads can be added to the library automatically, and copied links can be picked up from the clipboard.
- About 20 modules (Hitomi, MangaFire, MangaPark, ReadComicOnline and others) depend on a closed-source HDoujin function and do not work; the Downloads tab says so instead of failing silently. Sites behind a Cloudflare bot check can't be downloaded directly either; the browser extension is the way to send those. Such a download shows an **Open in Browser** button (also on double-click and in the right-click menu) that opens the page in your browser, ready for the extension.
- **manga-downloader** ([elboletaire/manga-downloader](https://github.com/elboletaire/manga-downloader), AGPL-3.0, about 600 sites) can be added from the Downloads tab ("Get manga-downloader"). It is a separate program, downloaded from its GitHub releases and checked against the release's SHA-256 list; ComicRack does not include its code. ComicRack runs it for links no site module supports, when a module fails, and to follow webcomics on those sites. Its sites are listed in Supported Sites (exported from its README by `ComicRack.Downloader/MangaDownloaderSites/export_manga_downloader_sites.py`), along with comics-downloader's. Its browser mode, which drives a browser through Cloudflare checks, is kept off; those sites point to the browser extension instead. CB7 and CBT are saved as CBZ with it.
- **comics-downloader** ([Girbons/comics-downloader](https://github.com/Girbons/comics-downloader), MIT) can be added the same way ("Get comics-downloader"). It handles ReadComicOnline, ReadAllComics, ComicExtra, MangaDex, MangaKakalot, Manganato and MangaTown, and ComicRack uses it for links on those sites that no site module can download. The project publishes no checksums, so ComicRack pins the SHA-256 of the release it was tested with and asks before installing a newer, unverified one. It saves CBZ (or PDF); the other formats are saved as CBZ.
- **Kapowarr** ([Casvt/Kapowarr](https://github.com/Casvt/Kapowarr), GPL-3.0): **Preferences › Libraries › Kapowarr** connects to your own Kapowarr server (address plus API key, or a login). You can browse its library, add volumes from ComicVine, start a search for missing issues and watch its download queue. Kapowarr downloads the files itself; **Watch Kapowarr's Folders in ComicRack** turns its root folders into watched library folders. If Kapowarr runs on another computer or in Docker, you pick the local or network path for each one. The API key is stored encrypted for your Windows account (DPAPI). ComicRack does not change Kapowarr's settings, so it never turns on FlareSolverr.
- Modules that broke because a site changed are fixed with patched copies (`Modules/patches`), which are used only while the upstream module is still the broken version.
- **Convert pages to WebP** re-encodes downloaded JPEG and PNG pages as WebP at the quality you set (default Q80, about half the size with no visible difference; hover over the option for a guide to the other values). A page is only replaced when the WebP is smaller; pages that are already WebP, GIFs and transparent PNGs are kept, and PDF output is not converted. The approach and size figures come from the [ComicRack WebP Optimizer](https://github.com/RayRayElite/comicrack-webp-optimizer) plugin (MIT); the conversion uses ComicRack's bundled libwebp, so Python and the plugin aren't needed.
- **No double downloads.** ComicRack keeps a download history of everything it downloads, whichever downloader fetched it, and also checks the library, whose books keep their source page in the Web field. A link that is already in the list, was downloaded before or is in the library asks before downloading it again. A gallery whose file already exists under the same name is skipped. For a series, chapters you already have are skipped (or left unticked in the chapter list), so downloading a series again only fetches new chapters. Retry on a skipped job downloads it anyway. Moving or deleting a downloaded file makes it count as not downloaded.
- **The download list and history are kept the way HDoujin Downloader keeps them**, in `Downloader\` in ComicRack's settings folder:
  - `queue.manga` is the list, in HDoujin's download list format;
  - `database.db` is a SQLite database with HDoujin's history table, plus each download's log;
  - `backup.manga` and `backups\[time] startup.zip` are made at each start, and the newest 3 are kept.

  Finished downloads stay listed after a restart, and interrupted ones start again. **Import from HDoujin Downloader…** (right-click the download list) reads HDoujin's list and history without changing them. Imported downloads it hadn't finished are added stopped, and history entries count only while their file still exists.
- A **browser extension** (`BrowserExtension/`, Chromium MV3) sends the comic on the current page to ComicRack. The browser fetches the page and images when you click; ComicRack reads the metadata and adds the book to the library. The extension talks only to a local bridge on `127.0.0.1` and never passes cookies or sessions to ComicRack. Clicking it on more pages adds them to a queue, which keeps downloading in the background when you leave or close the tab. It also handles two sites that only answer web browsers: **GoComics** strip pages (saved as "Comic yyyy-mm-dd" in the comic's folder) and **GetComics** posts, whose download buttons are followed to GetComics' own server, Pixeldrain or MediaFire (Mega and torrents are skipped); the archives are filed in the series' folder and packs of several comics are unpacked. Pasting either site's link into ComicRack points you to the extension.
  - The toolbar icon is ComicRack's, with a green dot on pages ComicRack has a site module for, and a green ✓ on comics you already downloaded. Clicking a ✓ page asks first; click again (or use the notification's button) to download a second copy.

### Webcomics (Downloads tab)
- The Downloads tab is split into two halves, **Downloads** and **Webcomics**. Click a half's header to fold it away and give its space to the other; drag the splitter between them to change the split. Both are remembered.
- Follow webcomics: paste a comic's page (or its RSS/Atom feed) and click **Follow**. ComicRack finds the comic's feed by itself; sites without a feed are followed through their download module's chapter list.
- The list is checked in the background (every 60 minutes by default, also when the tab was never opened). New episodes are shown in bold, counted on the tab ("Downloads (3)") and on the Webcomics header ("3 new"), and announced with a Windows notification; clicking it opens the Webcomics half.
- **Comic List** has about 1900 webcomics from the [dosage](https://github.com/webcomics/dosage) project (MIT). Its comic definitions (where each site keeps the strip image and the link to the previous strip) are exported to `Webcomics/Dosage/DosageComics.json` by `export_dosage.py`. You can follow any of them, even without a feed, or **Download Whole Archive**, which saves every strip from the first to the newest in books of 100 strips (canceling keeps what was read). Pasting a strip page of a listed comic also works. Strips are read slowly from each site, with ComicRack's own user agent, and robots.txt rules aimed at dosage or ComicRack are respected. GoComics is left out because it refuses everything that isn't a web browser, and ComicRack doesn't pretend to be one. Adult comics are hidden unless you ask for them.
- Episodes open in the browser, or can be downloaded. Per comic, new episodes can be downloaded automatically.

### Web comics (.cbw books)
- **Browse Web Comics…** (the Webcomics half of the Downloads tab, and the File and Tools menus) lists about 1,800 web comics ComicRack can read, with search and language, ended and 18+ filters. Choosing one saves it as a `.cbw` web comic and adds it to the library. The list and each site's reading rules come from [dosage](https://github.com/webcomics/dosage) (MIT licence); `tools/webcomics/export_dosage.py` rebuilds `WebComics.json` from a newer dosage. Comics whose dosage rules need custom code are left out.
- **Add Web Comic…** (File and Tools menus, the Webcomics half of the Downloads tab, and right-click on a download or a News item) makes a web comic (`.cbw`) from a comic's web page or its RSS/Atom feed. Paste an address and press Detect: ComicRack finds the strip image, the "next" and "first" links, checks them on a second page and shows the first pages before you save.
  - If the comic's pages have a "next" link, the web comic starts at the first page and follows the links, so it has the whole archive. If they don't, it reads the pages the feed lists (older ones drop off as the feed moves on).
  - Pasting a feed address into the Downloads tab opens Add Web Comic.
  - The patterns can be edited by hand if a site needs it.
- Web comics are checked for new pages every hour while ComicRack runs (File > Check Web Comics Every Hour, on by default).
- `.cbw` files can now use XPath as well as regular expressions (`Kind="XPath"` on a part), take the link from a numbered regex group (`Group="1"`), and walk back from the newest page with a "previous" link (`Previous="true"` on the link part).
- **Each webcomic keeps its pages in its `.cbw`.** Every followed webcomic gets a `.cbw` in the download folder's `Web Comics` folder ("Open Web Comic" in its right-click menu). Its episodes go into that file however they are downloaded: by site modules, dosage, the browser extension, manga-downloader or comics-downloader. CBZ, CBR, CB7 and folder downloads are moved into it; PDFs are kept as they are. Pages already in the file aren't added again, and a whole-archive download skips strips the file already has. Reading a `.cbw` saves the pages it reads from the site, so the comic stays readable when the site changes or goes offline.
- Web comic pages are now kept in the internet cache, as was intended. Before, every page was downloaded again each time a web comic was opened or updated, and a web comic couldn't open while its site was down.
- Web comics only work for sites that send the comic in the page itself. Pages built by JavaScript, or behind a bot check, can't be read.

### Explorer
- Hovering over a `.cbz` or `.cbr` file in Explorer shows its ComicInfo.xml details, and the preview pane (Alt+P) shows its pages. This is the [Comic Shell Extension](https://github.com/theotocopulitos/comicInfoTooltip) by theotocopulitos, used under the same licence as ComicRack with the author's permission; its source is in `ShellExtension/` and the build compiles it.
- It is on by default and installed for your Windows account only, without administrator rights. Turn it off in Preferences > Advanced > Explorer Integration. Explorer may need a restart before the change shows. It needs 64-bit Windows.

### Reading apps (OPDS)
- ComicRack can serve your library as an [OPDS 1.2](https://specs.opds.io/opds-1.2) catalog to reading apps such as Panels, Chunky, KyBook or Moon+ Reader. Turn it on in **Preferences › Libraries › Reading Apps (OPDS)**, choose a password, and add the address shown there (for example `http://192.168.1.20:7630/opds`) to the app as an OPDS catalog.
- Apps can browse Continue Reading, Recently Added, Series, Publishers and your reading lists (folders, lists and smart lists), search, download the book files (resumable), and read page by page without downloading through [OPDS-PSE](https://github.com/anansi-project/opds-pse) page streaming, which also tells them where you stopped reading in ComicRack.
- The catalog asks for the user name and password (HTTP Basic sign-in; the password is stored only as a salted hash) and by default answers only devices on the local network. It uses plain HTTP, so don't open its port to the internet. Windows may ask whether ComicRack may accept connections the first time. No administrator rights are needed.

### Android app
- **ComicRack Reader**, in `Android/`, is a new open-source Android app that syncs with ComicRack over Wi-Fi using the original app's protocol, so no setup on the PC changes: add the phone in Edit › Devices and choose the lists to sync. Reading position, ratings and bookmarks come back at each sync. It has a library with your reading lists and a page reader with zoom and right-to-left manga, and ComicRack's reading modes made for phones: single page, two pages (or two in landscape only) and infinite scroll; fit to window, width or height, or original size; and pages that slide, change at once, or turn with a page curl. It can also browse ComicRack's whole library through the OPDS catalog, streaming books without syncing them or downloading them to the phone, and reach other OPDS catalogs, WebDAV drives (Nextcloud, pCloud, NAS) and the cloud apps on the phone. See [Android/README.md](Android/README.md); the APK is built by GitHub Actions.

### Cloud drives
- **Preferences › Libraries › Book Folders › Add Cloud Folder...** lists the cloud drives synced to this PC: OneDrive, iCloud Drive (iCloud for Windows), Dropbox, Google Drive, Box, pCloud, MEGA, Nextcloud, and any other app that uses Windows' cloud files. Pick one, then the folder with your comics in it.
- Files that are only in the cloud (not downloaded to this PC yet) are added by their file name and left in the cloud until you open them, so scanning a cloud folder doesn't download the whole library. Their covers appear once they've been opened. To download every book while scanning instead, tick "Download online-only cloud files to read their information while scanning".
- On the phone, ComicRack Reader reaches cloud drives too (see Android app above).

### Getting comics to a phone or tablet
There are three ways to connect: straight from the PC, through a server on your home network, or through a cloud drive. The numbers match the table below.

**Straight from the PC**

```mermaid
flowchart LR
    PC["💻 PC<br/>ComicRack"]
    App["📱 Phone or tablet<br/>ComicRack Reader"]
    Other["📱 Other OPDS apps<br/>Panels · Chunky · KyBook"]

    PC <== "① Wi-Fi sync, downloaded<br/>progress comes back" ==> App
    PC == "② OPDS, streamed<br/>page by page" ==> App
    PC == "③ OPDS, downloaded" ==> App
    PC -- "OPDS, streamed<br/>or downloaded" --> Other
```

**With a local server in between**

```mermaid
flowchart LR
    PC["💻 PC<br/>ComicRack"]
    Server[("🗄️ Local server<br/>NAS · Nextcloud<br/>Komga · Kavita")]
    App["📱 Phone or tablet<br/>ComicRack Reader"]

    PC <-- "library folder on<br/>a network share" --> Server
    Server -- "④ WebDAV, downloaded" --> App
    Server -- "⑤ OPDS (Komga, Kavita)<br/>streamed or downloaded" --> App
```

**Through a cloud drive**

```mermaid
flowchart LR
    PC["💻 PC<br/>ComicRack"]
    Cloud[("☁️ Cloud drive<br/>OneDrive · iCloud Drive<br/>Dropbox · Google Drive")]
    App["📱 Phone or tablet<br/>ComicRack Reader"]

    PC <-- "cloud folder on the PC<br/>online-only files stay in the cloud" --> Cloud
    Cloud -- "⑥ cloud app on the phone<br/>copied (not iCloud)" --> App
```

| | How | Streamed or downloaded | Reading progress back to ComicRack | Works away from home |
|---|---|---|---|---|
| ① | Wi-Fi sync (phone port 7614) | Downloaded: the lists you choose in Edit › Devices | Yes, at the next sync | Yes, for reading; syncing needs the home network |
| ② | ComicRack's OPDS catalog (PC port 7630) | Streamed, page by page | No (starts where you stopped in ComicRack) | No |
| ③ | ComicRack's OPDS catalog | Downloaded, one book at a time | No | Yes, once downloaded |
| ④ | WebDAV drive on a NAS or Nextcloud | Downloaded (CBZ only) | No | If the server is reachable from outside |
| ⑤ | Komga or Kavita's OPDS catalog | Streamed or downloaded | No (they keep their own) | If the server is reachable from outside |
| ⑥ | The cloud drive's app on the phone, through Android's folder picker or "Copy files to the phone" | Downloaded (CBZ only) | No | Yes |

### Library
- Library folders are watched by default. New, moved or renamed books are imported once they are fully written.
- When the library is empty, an arrow points to the Downloads tab and a short guide explains it, with a button to choose your library folder. That folder is watched and downloads are saved there.
- Scrolling stays smooth in very large libraries (tested with 30,000 books):
  - wheel scrolling runs at the display's refresh rate;
  - only the newly revealed strip is repainted;
  - covers that are still loading no longer cause hitches.
- Covers grow slightly when hovered and stay larger while selected (thumbnail view).
- Middle-click opens a book in a new tab.

### Reader
- Touchpad swipe and pinch work like in a browser, with smooth, eased wheel scrolling.
- Mouse back/forward buttons turn pages.
- CDisplay-style hotkeys:
  - arrow keys pan, then turn the page;
  - Home/End go to the first/last page;
  - Backspace goes back;
  - Shift+wheel, and left button+wheel, turn pages;
  - Ctrl +/- zoom.
- The open book's tab is highlighted. The tab bar's scroll arrows work, and the horizontal mouse wheel scrolls the tabs.

### Interface and startup
- New **Auto** theme (the default) follows the Windows light/dark setting. Includes dark-mode fixes.
- Faster startup: about 2.9 s down to 1.7 s, from a multicore JIT profile, a non-blocking splash screen and tabs created only when first opened.

### Fixes
- Crash when closing ComicRack (OpenGL resources were freed from the finalizer thread).
- The library list flashed or stayed black after the reader had been open.
- Crash when closing the book info dialog.
- `dotnet build ComicRack.sln` works from the command line.

---

<div align="center">

# ComicRack Community Edition

<b><u><span style='font-size:14.0pt'>👇 Download Links 👇</span></u></b>

<!--
<p>
<a href="https://github.com/maforget/ComicRack_AmazonScrapper/releases/latest/download/ComicRackCESetup.zip" alt="Latest Release (ZIP)">
  <img src="https://img.shields.io/github/v/release/maforget/ComicRackCE?logo=GitHub&label=latest%20release%20(zip) /></a>
<a href="https://github.com/maforget/ComicRack_AmazonScrapper/releases/latest/download/ComicRackCESetup.exe" alt="Latest Release (EXE)">
  <img src="https://img.shields.io/github/v/release/maforget/ComicRackCE?logo=GitHub&label=latest%20release%20(installer)" /></a> 
<br>
  <img src="https://img.shields.io/github/release-date/maforget/ComicRackCE?logo=github&label=Released" /></a>     
-->

<a href="https://github.com/maforget/ComicRackCE/releases/download/nightly/ComicRackCE_nightly.zip" alt="Nightly (ZIP)">
  <img src="https://img.shields.io/github/v/release/maforget/ComicRackCE?include_prereleases&logo=GitHub&label=Zip" /></a>
<a href="https://github.com/maforget/ComicRackCE/releases/download/nightly/ComicRackCESetup_nightly.exe" alt="Nightly (EXE)">
  <img src="https://img.shields.io/github/v/release/maforget/ComicRackCE?include_prereleases&logo=GitHub&label=Installer" /></a>
<br>
  <img src="https://img.shields.io/github/release-date-pre/maforget/ComicRackCE?logo=github&display_date=created_at&label=Released" /></a>   
</p>

[![ComicRack Community Edition](https://github.com/maforget/ComicRackCE/assets/11904426/4748925c-662f-4ccd-bfb7-62ec46ae881e)](#readme)
</div>

---

This project aims to revive the legendary Comic Manager, ComicRack, which hasn't been updated in 10 years. Despite attempts to contact the original author, Markus Eisenstöck (cYo), the app was removed from stores, and users had to rely on cracked versions. If Markus reappears and requests this project to be taken down, I will comply.

To support the community, I am releasing the decompiled version as a Community Edition. Although commercial use can't be prevented, I discourage rebranding and selling it. Please keep expectations realistic; major overhauls, like rewriting the entire program or UI, aren't on the horizon. As a hobbyist programmer, I can handle most code but with time. If you're eager for a new feature, I encourage you to consider implementing it yourself—it's what makes this the Community Edition.

New Features are listed [here](https://github.com/maforget/ComicRackCE/wiki/New-Features). The complete changelog is [here](https://raw.githubusercontent.com/maforget/ComicRackCE/master/ComicRack/Output/Changes.txt).

## Community Collaboration
To collaborate, open an Issue on the tracker or use GitHub discussions. Start with small, focused Pull Requests, avoiding large, vague commits. ChatGPT can help with small code snippets but not with complete rewrites. Use Visual Studio 2022 Community Edition for development, as it's more suitable than VS Code.

To help translate the application, check out the [localization wiki page](https://github.com/maforget/ComicRackCE/wiki/Localization).

## Installation
To install, download the [nightly installer](https://github.com/maforget/ComicRackCE/releases/download/nightly/ComicRackCESetup_nightly.exe "Nightly Release"), double-click it, and follow the instructions. <br />
You can also install it via winget `winget install ComicRackCE`.

> [!CAUTION]
> Because of a change with Microsoft Visual C++ Redistributable 2015-2022, if you use the HEIF/AVIF files you will need to have at a minimum version `14.44.35207.0` installed. This should be done automatically by the installer, but if you are using the ZIP file, please be advise that you will need to update it manually. More info [here](https://github.com/maforget/ComicRackCE/issues/106).
>
> Link to latest Visual C++ Redistributable 2015-2022: https://aka.ms/vs/17/release/vc_redist.x64.exe

>[!IMPORTANT]
>* This build is currently under development and may undergo daily changes. Bugs resulting from the decompiling process may still exist, so exercise caution when upgrading.
>* Users have reported false positives from Windows Defender and not every version can be submitted for removal.
>    * Builds provided are automatically compiled by GitHub servers, ensuring that the downloaded file matches the code in this repository.
>* The installer and binaries aren't signed, so it might be blocked by Smart App Control, requiring you to disable it.
>* SmartScreen might also popup, requiring you to click More Info → Run Anyway to run the installer. This is again only because of the lack of signature.

>[!WARNING]
>* This version introduces new smart list fields not found in classic ComicRack. Do not open a database that utilizes these fields in an older version, as it will reset your database.
>* Always maintain backups.
>* Some files have moved location, when using the installer the old files should be deleted automatically. If you aren't using the installer, it is recommended to delete the existing files before hand.

>[!TIP]
>* Before installing the Community Edition, uninstalling the original ComicRack is suggested to avoid duplicates in the Open With menu.
>* There is now a built-in [Backup Manager](https://github.com/maforget/ComicRackCE/wiki/Backup-Manager) to help you backup your database.
>* Use the News window within the application to stay informed about the latest builds.
>* Check the [ComicRackCE wiki](https://github.com/maforget/ComicRackCE/wiki) for additional tips and information.

### Upgrading from classic ComicRack

ComicRack Community Edition uses a different data directory than classic ComicRack. In order to transfer your data over:

1. Run ComicRack Community Edition from the link on your Desktop or Start Menu.
2. Once ComicRack has loaded, close it again (check the system tray), this is to create the required folders.
3. Open Windows Explorer.
2. Copy and paste `%appdata%\cYo\ComicRack` into the address bar and press enter. You'll see your existing ComicRack data. Consider making a backup of this directory just in case.
3. Copy all of the contents of this directory.
4. Navigate one directory up and open the `ComicRack Community Edition` directory.
5. Paste your data into this directory and overwrite any existing files.
6. Open ComicRack Community Edition and all your comics/scripts should be there.

Remember that changes in one, will not carry over to the other.

> [!NOTE]
> You might want to update the background & paper texture settings in Book Display Settings (and in any saved Workspaces). Since the path of the textures are hardcoded they will still refer to the original ComicRack install location.

## Plugins

Check out my plugins for ComicRack Community Edition:

- **[Android Client](https://github.com/maforget/ComicRackKeygen/releases/tag/1.0)**: Works with the Community Edition and Android 14 (requires ADB installation for 14+). ~Includes a Keygen and Support Pack for the original ComicRack, but these are~ (no longer needed for the Community Edition).
- **[Amazon Scraper](https://github.com/maforget/ComicRack_AmazonScrapper)**: Scrapes data from Amazon books (formerly Comixology library).
- **[Data Manager](https://github.com/maforget/CRDataManager)**: Lets you manipulate ComicRack data and fixes bugs from the latest v2 release.
- <del> **[Backup Manager](https://github.com/maforget/cr-backup-manager)**: Automates the backup of the ComicRack library file, supporting the Community Edition, Portable mode, and alternate configurations.</del> It is now built-in directly in the program.
- **[MangaUpdate Mini Scraper](https://github.com/maforget/ComicRack_MangaUpdateScraper)**: A mini scraper for mangaupdates.com, fetching genres (additional fields can be enabled manually).
- **[Bédéthèque Scraper v2](https://github.com/maforget/Bedetheque-Scrapper-2)**: Scrapes data from the French BD site Bédéthèque.
- **[Find Image Resolution](https://github.com/maforget/ComicRack_FindImageResolution)**: Determines the resolution of a comic. Right-click => Automation => Find Image Resolution (.NET). Configuration is in File => Automation => Find Image Resolution (.NET) Config.
- **[fullscreen.py](https://gist.githubusercontent.com/maforget/186a99205140acd3f7d3328ad1466e62/raw/8c7c0ecab28fb9a6037adbe19ff553e3597cccd6/fullscreen.py)**: Automatically fullscreens the application when opening a book or starting the app (depending on your settings). Copy the file to `%programfiles%\ComicRack Community Edition\Scripts` or `%appdata%\cYo\ComicRack Community Edition\Scripts`.
- **[DrawCheckedThumbnails.py](https://gist.githubusercontent.com/maforget/5167a4fa73a07cdace8334bb97c28e6b/raw/03bd69b2981ad95d7fedf8833a98aec055b8d969/DrawCheckedThumbnails.py)**: Draws a red checkmark in the upper-left corner of the thumbnail for comics that are marked as checked. Copy the file to `%programfiles%\ComicRack Community Edition\Scripts` or `%appdata%\cYo\ComicRack Community Edition\Scripts`.
- **[comicrack-copy-move-field](https://github.com/maforget/comicrack-copy-move-field)**: Moves or copies info from one field to another, either replacing or appending to the destination field. Updates include support for copying or moving dates.

**You should also consider installing the [ComicVine Scraper](https://github.com/cbanack/comic-vine-scraper/releases/latest), [Library Organizer](https://github.com/Stonepaw/comicrack-library-organizer/releases/latest) and [FromDucks](https://github.com/ducksmanager/ComicRack_FromDucks) plugins.**
