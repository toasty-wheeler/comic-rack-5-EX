# ComicRack Reader for Android

An open-source Android reader that syncs with **ComicRack** on your PC over Wi-Fi, replacing the
original ComicRack Android app, which no longer works on current phones.

It speaks the same Wi-Fi sync protocol as the original app, so ComicRack (including ComicRack
Community Edition and comic-rack-5-EX) syncs with it without any change on the PC.

## What it does

- **Sync over Wi-Fi.** ComicRack puts the reading lists you choose on the phone. Your reading
  position, open count, rating and bookmarks go back to ComicRack at the next sync.
- **Library.** Every synced book with its cover and reading progress, plus a tab per reading list in
  the order ComicRack sent it. Pull down at the top to refresh and start a sync; pull down a little
  to show the search field (by series, title, writer or file name).
- **Reader.** Swipe or tap the edges to turn pages, pinch or double-tap to zoom, and tap the middle
  for the page slider, rating and bookmark. Manga marked right-to-left in ComicRack read
  right-to-left.
- **Reading modes**, like ComicRack's on the desktop, from the book button at the top of the reader.
  They're kept for every book:
  - Page layout: **Single page**, **Two pages** (the cover alone, then pairs; a double-page spread
    is always alone), **Two pages in landscape** (single in portrait), or **Infinite scroll** (every
    page one under the other, like a webtoon).
  - Fit: **Fit to window**, **Fit width**, **Fit height** or **Original size**. A page larger than the
    screen scrolls, and tapping forwards scrolls on through it before turning the page, so fit
    width reads top to bottom.
  - Page turn: **Slide**, **None** (the page changes without moving), or **Page curl**: the page
    folds over from the corner nearest your finger and follows it, showing the next page under it.
    Right-to-left books curl from the left. Only the page curls, not the screen around it.
  - Around the page: **Ambilight** (like a TV's ambilight: the space around the page glows in the colour of the nearest
    stretch of page edge, fading away from the page) or
    **Black**.
- Taps forgive a shaky finger: a tap that moves a little still turns the page or shows the
  controls, which slide in from the edges along with the phone's status and navigation bars.
- **Books show up as they sync**, whether the sync was started on the phone or by ComicRack.
- **Browse** (the globe at the top of the library) reaches books that aren't synced:
  - **Catalogs (OPDS):** ComicRack's own (turn it on in ComicRack's **Preferences › Libraries ›
    Reading Apps (OPDS)**; once the phone has synced, the app offers it with the PC's address filled
    in), or any other OPDS catalog such as Komga, Kavita or Calibre-Web. Browse its folders, search,
    and for each book choose **Read now**, which streams the pages one at a time
    ([OPDS-PSE](https://github.com/anansi-project/opds-pse)) and starts where you stopped in
    ComicRack, or **Download** to keep it on the phone. CBR and PDF books are downloaded page by
    page, as a CBZ the phone can read.
  - **Cloud and network drives (WebDAV):** Nextcloud, ownCloud, pCloud, Koofr, most NAS drives.
  - **Folders:** Android's folder picker, which lists the phone, SD cards and the cloud apps that
    share folders with other apps. **Copy files to the phone** works with apps that only share
    single files, such as Google Drive.
  - iCloud Drive has no Android app: keep those comics in ComicRack on the PC (see its cloud
    folders) and read them through its catalog.
  - Books copied or downloaded to the phone appear under **Downloaded** in the library and keep
    their reading position on the phone. They aren't sent to ComicRack by the sync; long-press one
    to remove it. Only CBZ (ZIP) files can be read from folders and drives.

## Syncing

1. Connect the phone and the PC to the same Wi-Fi network, and open the app.
2. In ComicRack, open **Edit › Devices**, add the phone and choose the lists to sync.
3. Tap **Sync** in the app, or sync from ComicRack.

If ComicRack doesn't find the phone (some routers block the multicast it uses), enter the phone's
address in ComicRack's **Preferences › Advanced › Wireless Setup**, or the PC's address in the app's
settings.

While the app is open, a notification shows that sync is on; turn it off there or in the app's
settings.

## Security

The sync protocol has no password: anyone on the same network who can reach port 7614 can read and
replace the synced comics while sync is on. The app only accepts connections from local network
addresses, refuses file names outside its sync folder, and refuses XML with a DTD. Turn sync off on
networks you don't trust.

Catalog and WebDAV passwords are kept in the app's private storage (app backups are off). They're
only sent to the address you entered, never to other servers that covers or files may come from.
The app warns before saving an `http://` address outside your home network, where the password
would travel unprotected.

## Building

The project has two modules:

- `sync-core`: the sync protocol, the book information files, reading lists and archive reading.
  Plain Kotlin with no Android dependencies, so it builds and tests anywhere:
  `./gradlew :sync-core:test`.
- `app`: the Android app (Jetpack Compose). Needs the Android SDK: `./gradlew :app:assembleDebug`.
  `./gradlew :app:testDebugUnitTest` tests the page layouts and the page curl, and draws the reader
  with Robolectric (no device or emulator) into `app/build/screenshots`.

Run these from the `Android` folder. GitHub Actions (`.github/workflows/android.yml`) builds both
whenever something in `Android/` changes and keeps the APKs as a build artifact; tagging a commit
`android-v…` attaches the APK to a release. Release builds are signed with the debug key until a release key
is configured.

`./gradlew :sync-core:runTestServer -Pfolder=<folder>` runs the sync server on a PC, for testing
against a real ComicRack.

## How the protocol works

The phone is the server. The desktop connects to TCP port 7614 once per command, sends a command byte
and its arguments, and reads the answer (big-endian integers, strings as a length and UTF-8 bytes).
The phone announces itself by sending `ComicRack:<id>` to the multicast group 224.34.123.90 port
7615, and asks for a sync with `ComicRack:<id>:Sync`.

The sync folder holds:

- `comicrack.ini`: the phone's identity. ComicRack checks a SHA-1 hash of its fields.
- `<book>.cbp`: each book, a ZIP of JPEG or WebP pages made by ComicRack.
- `<book>.cbp.xml`: each book's information, ComicRack's own ComicBook XML. The app changes only
  the fields it edits, and sets `ComicInfoIsDirty` and the matching `ExtraSyncInformation` flags,
  which ComicRack requires before it copies a change into its library.
- `sync_information.xml`: the reading lists and the books in each.

The protocol was implemented from ComicRack's open-source desktop code (`WirelessSyncProvider.cs`,
`SyncProviderBase.cs` and `StorageSync.cs`), and the sync was tested against that code.

## Licence

GPL v2, like the rest of this repository. See [LICENSE.txt](../LICENSE.txt).
