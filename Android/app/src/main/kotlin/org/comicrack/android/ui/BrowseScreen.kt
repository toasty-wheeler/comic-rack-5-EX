// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.content.Intent
import android.graphics.Bitmap
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.OpenableColumns
import android.util.LruCache
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Cloud
import androidx.compose.material.icons.filled.Computer
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Storage
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.comicrack.android.ComicRackApp
import org.comicrack.android.DeviceFolder
import org.comicrack.android.Downloads
import org.comicrack.android.Images
import org.comicrack.android.Sources
import org.comicrack.cloud.RemoteItem
import org.comicrack.cloud.WebDavClient
import org.comicrack.cloud.WebDavServer
import org.comicrack.opds.OpdsAuthException
import org.comicrack.opds.OpdsCatalog
import org.comicrack.opds.OpdsClient
import org.comicrack.opds.OpdsEntry
import org.comicrack.opds.OpdsFeed

/** Where the browser is: the list of sources, or a folder inside one of them. */
sealed interface Place {
    data class Catalog(val catalog: OpdsCatalog, val urls: List<String>) : Place
    data class Dav(val server: WebDavServer, val urls: List<String>) : Place
    data class Folder(val folder: DeviceFolder, val ids: List<Pair<String, String>>) : Place
}

/**
 * Catalogs (ComicRack's own OPDS server, or Komga, Kavita, Calibre-Web...), WebDAV servers and
 * folders the phone can reach. Books are streamed or copied to the phone, where they're read like
 * synced ones.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BrowseScreen(state: BrowseState, onClose: () -> Unit, onOpenBook: (String) -> Unit, onStream: (OpdsCatalog, OpdsEntry) -> Unit) {
    var place by state::place
    BackHandler {
        place = when (val p = place) {
            null -> { onClose(); null }
            is Place.Catalog -> if (p.urls.size > 1) p.copy(urls = p.urls.dropLast(1)) else null
            is Place.Dav -> if (p.urls.size > 1) p.copy(urls = p.urls.dropLast(1)) else null
            is Place.Folder -> if (p.ids.size > 1) p.copy(ids = p.ids.dropLast(1)) else null
        }
    }
    Column(Modifier.fillMaxSize()) {
        Box(Modifier.weight(1f)) {
            when (val p = place) {
                null -> SourcesHome(onClose) { place = it }
                is Place.Catalog -> CatalogBrowser(p, { place = it }, onOpenBook, onStream)
                is Place.Dav -> DavBrowser(p, { place = it }, onOpenBook)
                is Place.Folder -> FolderBrowser(p, { place = it }, onOpenBook)
            }
        }
        DownloadsBar()
    }
}

/** Where the browser was, kept while a book is read so closing it comes back to the same folder. */
class BrowseState {
    var place by mutableStateOf<Place?>(null)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SourcesHome(onClose: () -> Unit, go: (Place) -> Unit) {
    val app = ComicRackApp.instance
    val context = LocalContext.current
    val sources by app.sources.flow.collectAsStateWithLifecycle()
    var editing by remember { mutableStateOf<Editing?>(null) }
    val scope = rememberCoroutineScope()

    val pickFolder = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        runCatching { context.contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        val name = runCatching {
            val doc = DocumentsContract.buildDocumentUriUsingTree(uri, DocumentsContract.getTreeDocumentId(uri))
            context.contentResolver.query(doc, arrayOf(DocumentsContract.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use {
                if (it.moveToFirst()) it.getString(0) else null
            }
        }.getOrNull() ?: "Folder"
        app.sources.put(DeviceFolder(app.sources.newId(), name, uri.toString()))
    }
    val pickFiles = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        scope.launch {
            for (uri in uris) {
                val (name, size) = withContext(Dispatchers.IO) { nameAndSize(context, uri) }
                app.downloads.start("file:$uri", name, done = {}) { progress -> Downloads.device(context, uri, name, size, progress) }
            }
        }
    }

    Scaffold(topBar = {
        TopAppBar(
            title = { Text("Browse") },
            navigationIcon = { IconButton(onClick = onClose) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") } },
        )
    }) { padding ->
        LazyColumn(Modifier.fillMaxSize().padding(padding), contentPadding = PaddingValues(bottom = 24.dp)) {
            val pc = app.lastDesktop
            if (pc.isNotEmpty() && sources.catalogs.none { runCatching { java.net.URI(it.url).host }.getOrNull() == pc }) {
                item {
                    Card(Modifier.fillMaxWidth().padding(16.dp)) {
                        Column(Modifier.padding(16.dp)) {
                            Text("Your PC's whole library", style = MaterialTheme.typography.titleMedium)
                            Text(
                                "Browse everything in ComicRack on $pc, not only the synced lists, and read books without syncing them. " +
                                    "Turn it on in ComicRack: Preferences › Libraries › Reading Apps (OPDS).",
                                style = MaterialTheme.typography.bodyMedium,
                            )
                            Spacer(Modifier.height(8.dp))
                            Button(onClick = {
                                editing = Editing.Catalog(OpdsCatalog(app.sources.newId(), "ComicRack", "http://$pc:${Sources.COMICRACK_OPDS_PORT}/opds", "comicrack"), isNew = true)
                            }) { Text("Add ComicRack") }
                        }
                    }
                }
            }
            item { Section("Catalogs (OPDS)") }
            items(sources.catalogs, key = { it.id }) { c ->
                SourceRow(Icons.Filled.Computer, c.name, c.url, { go(Place.Catalog(c, listOf(c.url))) }, { editing = Editing.Catalog(c, false) }) { app.sources.remove(c.id) }
            }
            item {
                TextButton(onClick = { editing = Editing.Catalog(OpdsCatalog(app.sources.newId(), "", "https://"), true) }, modifier = Modifier.padding(horizontal = 8.dp)) {
                    Text("Add a catalog")
                }
            }
            item { Section("Cloud and network drives (WebDAV)") }
            items(sources.servers, key = { it.id }) { s ->
                SourceRow(Icons.Filled.Cloud, s.name, s.url, { go(Place.Dav(s, listOf(WebDavClient(s).rootUrl))) }, { editing = Editing.Dav(s, false) }) { app.sources.remove(s.id) }
            }
            item {
                TextButton(onClick = { editing = Editing.Dav(WebDavServer(app.sources.newId(), "", "https://"), true) }, modifier = Modifier.padding(horizontal = 8.dp)) {
                    Text("Add a WebDAV drive")
                }
            }
            item { Section("Folders") }
            items(sources.folders, key = { it.id }) { f ->
                SourceRow(Icons.Filled.Folder, f.name, "Picked folder", { go(Place.Folder(f, listOf(rootId(f) to f.name))) }, null) {
                    runCatching { context.contentResolver.releasePersistableUriPermission(Uri.parse(f.uri), Intent.FLAG_GRANT_READ_URI_PERMISSION) }
                    app.sources.remove(f.id)
                }
            }
            item {
                Row(Modifier.padding(horizontal = 8.dp)) {
                    TextButton(onClick = { pickFolder.launch(null) }) { Text("Add a folder") }
                    TextButton(onClick = { pickFiles.launch(arrayOf("*/*")) }) { Text("Copy files to the phone") }
                }
            }
            item {
                Text(
                    "Cloud drives: \"Add a folder\" opens Android's folder picker, which lists the phone, SD cards and the cloud apps " +
                        "that share folders with other apps. Apps that only share single files (Google Drive, for example) work with " +
                        "\"Copy files to the phone\". Nextcloud, ownCloud, pCloud, Koofr and most NAS drives also work as WebDAV drives. " +
                        "iCloud Drive has no Android app: keep those comics in ComicRack on the PC and read them through its catalog.\n\n" +
                        "Books copied or downloaded to the phone appear under Downloaded in your library. Only CBZ (ZIP) books can be read " +
                        "from files; ComicRack's catalog also sends CBR and PDF books, page by page.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(16.dp),
                )
            }
        }
    }
    editing?.let { e -> SourceDialog(e, onDismiss = { editing = null }) }
}

private sealed interface Editing {
    data class Catalog(val catalog: OpdsCatalog, val isNew: Boolean) : Editing
    data class Dav(val server: WebDavServer, val isNew: Boolean) : Editing
}

@Composable
private fun SourceDialog(editing: Editing, onDismiss: () -> Unit) {
    val app = ComicRackApp.instance
    val (id, name0, url0, user0, pass0) = when (editing) {
        is Editing.Catalog -> with(editing.catalog) { listOf(id, name, url, userName, password) }
        is Editing.Dav -> with(editing.server) { listOf(id, name, url, userName, password) }
    }
    var name by remember { mutableStateOf(name0) }
    var url by remember { mutableStateOf(url0) }
    var user by remember { mutableStateOf(user0) }
    var password by remember { mutableStateOf(pass0) }
    val isCatalog = editing is Editing.Catalog
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(if (isCatalog) "Catalog" else "WebDAV drive") },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(name, { name = it }, label = { Text("Name") }, singleLine = true)
                OutlinedTextField(
                    url, { url = it }, label = { Text("Address") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                    supportingText = {
                        Text(
                            if (isCatalog) "ComicRack shows its address in Preferences › Libraries › Reading Apps (OPDS)."
                            else "Nextcloud: https://your.server/remote.php/dav/files/USER/"
                        )
                    },
                )
                OutlinedTextField(user, { user = it }, label = { Text("User name") }, singleLine = true)
                OutlinedTextField(
                    password, { password = it }, label = { Text("Password") }, singleLine = true,
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                )
                if (url.startsWith("http://") && !isLocalAddress(url)) {
                    Text(
                        "This address isn't on your home network and doesn't use https, so the password would be sent unprotected.",
                        color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall,
                    )
                }
            }
        },
        confirmButton = {
            TextButton(
                enabled = url.startsWith("http://") || url.startsWith("https://"),
                onClick = {
                    val label = name.trim().ifEmpty { runCatching { java.net.URI(url.trim()).host }.getOrNull() ?: "Server" }
                    if (isCatalog) app.sources.put(OpdsCatalog(id, label, url.trim(), user.trim(), password))
                    else app.sources.put(WebDavServer(id, label, url.trim(), user.trim(), password))
                    onDismiss()
                },
            ) { Text("Save") }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancel") } },
    )
}

private fun isLocalAddress(url: String): Boolean {
    val host = runCatching { java.net.URI(url).host }.getOrNull() ?: return false
    return host == "localhost" || host.endsWith(".local") || Regex("""^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|127\.)""").containsMatchIn(host)
}

@Composable
private fun Section(title: String) {
    Text(title, style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.primary, modifier = Modifier.padding(start = 16.dp, top = 16.dp, bottom = 4.dp))
}

@Composable
private fun SourceRow(icon: androidx.compose.ui.graphics.vector.ImageVector, title: String, subtitle: String, onClick: () -> Unit, onEdit: (() -> Unit)?, onRemove: () -> Unit) {
    var menu by remember { mutableStateOf(false) }
    ListItem(
        headlineContent = { Text(title) },
        supportingContent = { Text(subtitle, maxLines = 1, overflow = TextOverflow.Ellipsis) },
        leadingContent = { Icon(icon, null) },
        trailingContent = {
            Box {
                IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, "More") }
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                    if (onEdit != null) DropdownMenuItem(text = { Text("Edit") }, onClick = { menu = false; onEdit() })
                    DropdownMenuItem(text = { Text("Remove") }, onClick = { menu = false; onRemove() })
                }
            }
        },
        modifier = Modifier.clickable(onClick = onClick),
    )
}

/** A screen of a source: a title bar with back, and a list that can say it's loading or failed. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun BrowserFrame(
    title: String,
    onBack: () -> Unit,
    loading: Boolean,
    error: String?,
    onRetry: () -> Unit,
    actions: @Composable () -> Unit = {},
    top: @Composable () -> Unit = {},
    content: androidx.compose.foundation.lazy.LazyListScope.() -> Unit,
) {
    Scaffold(topBar = {
        Column {
            TopAppBar(
                title = { Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                navigationIcon = { IconButton(onClick = onBack) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") } },
                actions = { actions() },
            )
            if (loading) LinearProgressIndicator(Modifier.fillMaxWidth())
            top()
        }
    }) { padding ->
        if (error != null) {
            Column(Modifier.fillMaxSize().padding(padding).padding(24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text(error)
                Button(onClick = onRetry) { Text("Try again") }
            }
        } else {
            LazyColumn(Modifier.fillMaxSize().padding(padding), contentPadding = PaddingValues(bottom = 24.dp), content = content)
        }
    }
}

@Composable
private fun CatalogBrowser(place: Place.Catalog, go: (Place?) -> Unit, onOpenBook: (String) -> Unit, onStream: (OpdsCatalog, OpdsEntry) -> Unit) {
    val client = remember(place.catalog) { OpdsClient(place.catalog) }
    val url = place.urls.last()
    var feed by remember(url) { mutableStateOf<OpdsFeed?>(null) }
    var entries by remember(url) { mutableStateOf<List<OpdsEntry>>(emptyList()) }
    var next by remember(url) { mutableStateOf<String?>(null) }
    var error by remember(url) { mutableStateOf<String?>(null) }
    var loading by remember(url) { mutableStateOf(true) }
    var attempt by remember(url) { mutableIntStateOf(0) }
    var searching by remember { mutableStateOf(false) }
    var query by remember { mutableStateOf("") }
    var selected by remember { mutableStateOf<OpdsEntry?>(null) }
    val scope = rememberCoroutineScope()

    LaunchedEffect(url, attempt) {
        loading = true
        error = null
        runCatching { withContext(Dispatchers.IO) { client.feed(url) } }
            .onSuccess { feed = it; entries = it.entries; next = it.next }
            .onFailure { error = describe(it) }
        loading = false
    }
    fun loadMore() {
        val more = next ?: return
        if (loading) return
        loading = true
        next = null
        scope.launch {
            runCatching { withContext(Dispatchers.IO) { client.feed(more) } }
                .onSuccess { entries = entries + it.entries; next = it.next }
                .onFailure { next = more }
            loading = false
        }
    }
    fun back() = go(if (place.urls.size > 1) place.copy(urls = place.urls.dropLast(1)) else null)

    BrowserFrame(
        title = feed?.title?.ifEmpty { null } ?: place.catalog.name,
        onBack = ::back,
        loading = loading,
        error = error,
        onRetry = { attempt++ },
        actions = {
            if (feed?.search != null || place.urls.size > 1) IconButton(onClick = { searching = !searching }) { Icon(Icons.Filled.Search, "Search") }
        },
        top = {
            if (searching) {
                OutlinedTextField(
                    query, { query = it }, placeholder = { Text("Search ${place.catalog.name}") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = {
                        val q = query.trim()
                        if (q.isEmpty()) return@KeyboardActions
                        scope.launch {
                            // the search is described by the catalog's first page
                            val searchUrl = runCatching {
                                withContext(Dispatchers.IO) {
                                    val f = feed?.takeIf { it.search != null } ?: client.feed(place.urls.first())
                                    client.searchUrl(f, q)
                                }
                            }.getOrNull()
                            if (searchUrl != null) {
                                searching = false
                                go(place.copy(urls = place.urls + searchUrl))
                            } else error = "This catalog can't search."
                        }
                    }),
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp),
                )
            }
        },
    ) {
        if (!loading && entries.isEmpty() && error == null) item { Text("Nothing here.", Modifier.padding(24.dp)) }
        items(entries.size) { i ->
            val entry = entries[i]
            if (i >= entries.size - 5) LaunchedEffect(i, next) { loadMore() }
            EntryRow(client, entry) {
                val nav = entry.navigation
                if (entry.isBook) selected = entry else if (nav != null) go(place.copy(urls = place.urls + nav.href))
            }
        }
    }
    selected?.let { entry ->
        BookSheet(client, entry, onDismiss = { selected = null }, onOpenBook = onOpenBook, onStream = { onStream(place.catalog, entry) })
    }
}

private val thumbnails = LruCache<String, Bitmap>(80)

@Composable
private fun RemoteImage(client: OpdsClient, url: String?, modifier: Modifier, maxWidth: Int = 160) {
    var bitmap by remember(url) { mutableStateOf(url?.let { thumbnails.get(it) }) }
    LaunchedEffect(url) {
        if (url == null || bitmap != null) return@LaunchedEffect
        bitmap = withContext(Dispatchers.IO) {
            runCatching { Images.decode(client.bytes(url, 8 * 1024 * 1024), maxWidth, maxWidth * 3 / 2) }.getOrNull()
        }?.also { thumbnails.put(url, it) }
    }
    Box(modifier.clip(RoundedCornerShape(4.dp)).background(Color(0xFF2A2A2A))) {
        bitmap?.let { Image(it.asImageBitmap(), null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize()) }
    }
}

@Composable
private fun EntryRow(client: OpdsClient, entry: OpdsEntry, onClick: () -> Unit) {
    ListItem(
        headlineContent = { Text(entry.title, maxLines = 2, overflow = TextOverflow.Ellipsis) },
        supportingContent = {
            val parts = listOfNotNull(
                entry.authors.joinToString(", ").ifEmpty { null },
                entry.stream?.pageCount?.takeIf { it > 0 }?.let { "$it pages" },
                if (!entry.isBook) entry.summary.ifEmpty { null } else null,
            )
            if (parts.isNotEmpty()) Text(parts.joinToString(" · "), maxLines = 2, overflow = TextOverflow.Ellipsis)
        },
        leadingContent = {
            if (entry.isBook) RemoteImage(client, entry.thumbnail ?: entry.cover, Modifier.width(44.dp).height(66.dp))
            else Icon(Icons.Filled.Folder, null)
        },
        modifier = Modifier.clickable(onClick = onClick),
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun BookSheet(client: OpdsClient, entry: OpdsEntry, onDismiss: () -> Unit, onOpenBook: (String) -> Unit, onStream: () -> Unit) {
    val app = ComicRackApp.instance
    val context = LocalContext.current
    val key = Downloads.opdsKey(entry)
    val jobs by app.downloads.jobs.collectAsStateWithLifecycle()
    val library by app.libraryFlow.collectAsStateWithLifecycle()
    val downloaded = remember(library) { library.downloaded.firstOrNull { it.info.source == key } }
    val job = jobs[key]
    val width = remember { context.resources.displayMetrics.let { maxOf(it.widthPixels, it.heightPixels) }.coerceAtMost(2048) }
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(Modifier.padding(horizontal = 20.dp).padding(bottom = 24.dp).verticalScroll(rememberScrollState())) {
            Row {
                RemoteImage(client, entry.cover, Modifier.width(110.dp).height(165.dp), maxWidth = 400)
                Spacer(Modifier.width(16.dp))
                Column(Modifier.weight(1f)) {
                    Text(entry.title, style = MaterialTheme.typography.titleMedium)
                    if (entry.authors.isNotEmpty()) Text(entry.authors.joinToString(", "), style = MaterialTheme.typography.bodyMedium)
                    entry.stream?.pageCount?.takeIf { it > 0 }?.let { Text("$it pages", style = MaterialTheme.typography.bodySmall) }
                    entry.acquisition?.length?.takeIf { it > 0 }?.let {
                        Text(android.text.format.Formatter.formatShortFileSize(context, it), style = MaterialTheme.typography.bodySmall)
                    }
                }
            }
            Spacer(Modifier.height(16.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                when {
                    downloaded != null -> Button(onClick = { onDismiss(); onOpenBook(downloaded.file.path) }) { Text("Open") }
                    entry.stream != null -> Button(onClick = { onDismiss(); onStream() }) { Text("Read now") }
                }
                if (downloaded == null && job == null && (entry.acquisition != null || entry.stream != null)) {
                    OutlinedButton(onClick = {
                        app.downloads.start(key, entry.title, done = {}) { progress -> Downloads.opds(client, entry, width, progress) }
                    }) { Text("Download") }
                }
            }
            if (entry.stream != null && downloaded == null) {
                Text(
                    "Read now streams the pages, so you need to stay on the same network. Download keeps the book on the phone.",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(top = 8.dp),
                )
            }
            job?.let {
                Spacer(Modifier.height(12.dp))
                if (it.error != null) Text(it.error, color = MaterialTheme.colorScheme.error)
                else LinearProgressIndicator(progress = { it.progress }, modifier = Modifier.fillMaxWidth())
            }
            if (entry.summary.isNotEmpty()) {
                Spacer(Modifier.height(16.dp))
                Text(entry.summary.replace(Regex("<[^>]+>"), ""), style = MaterialTheme.typography.bodyMedium)
            }
        }
    }
}

@Composable
private fun DavBrowser(place: Place.Dav, go: (Place?) -> Unit, onOpenBook: (String) -> Unit) {
    val app = ComicRackApp.instance
    val client = remember(place.server) { WebDavClient(place.server) }
    val url = place.urls.last()
    var items by remember(url) { mutableStateOf<List<RemoteItem>>(emptyList()) }
    var error by remember(url) { mutableStateOf<String?>(null) }
    var loading by remember(url) { mutableStateOf(true) }
    var attempt by remember(url) { mutableIntStateOf(0) }
    LaunchedEffect(url, attempt) {
        loading = true
        error = null
        runCatching { withContext(Dispatchers.IO) { client.list(url) } }
            .onSuccess { items = it.filter { i -> i.isFolder || Downloads.isComicFile(i.name) } }
            .onFailure { error = describe(it) }
        loading = false
    }
    val title = if (place.urls.size == 1) place.server.name else java.net.URLDecoder.decode(url.trimEnd('/').substringAfterLast('/'), "UTF-8")
    BrowserFrame(title, { go(if (place.urls.size > 1) place.copy(urls = place.urls.dropLast(1)) else null) }, loading, error, { attempt++ }) {
        if (!loading && items.isEmpty() && error == null) item { Text("No folders or comics here.", Modifier.padding(24.dp)) }
        items(items, key = { it.url }) { item ->
            FileRow(item.name, item.isFolder, item.size) {
                if (item.isFolder) go(place.copy(urls = place.urls + item.url))
                else app.downloads.start("webdav:" + item.url, item.name, done = { onOpenBook(it.file.path) }) { progress ->
                    Downloads.webDav(client, item, progress)
                }
            }
        }
    }
}

private data class DocItem(val id: String, val name: String, val isFolder: Boolean, val size: Long)

@Composable
private fun FolderBrowser(place: Place.Folder, go: (Place?) -> Unit, onOpenBook: (String) -> Unit) {
    val app = ComicRackApp.instance
    val context = LocalContext.current
    val tree = remember(place.folder) { Uri.parse(place.folder.uri) }
    val (docId, title) = place.ids.last()
    var items by remember(docId) { mutableStateOf<List<DocItem>>(emptyList()) }
    var error by remember(docId) { mutableStateOf<String?>(null) }
    var loading by remember(docId) { mutableStateOf(true) }
    var attempt by remember(docId) { mutableIntStateOf(0) }
    LaunchedEffect(docId, attempt) {
        loading = true
        error = null
        runCatching {
            withContext(Dispatchers.IO) {
                val children = DocumentsContract.buildChildDocumentsUriUsingTree(tree, docId)
                val columns = arrayOf(
                    DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                    DocumentsContract.Document.COLUMN_MIME_TYPE, DocumentsContract.Document.COLUMN_SIZE,
                )
                val list = mutableListOf<DocItem>()
                context.contentResolver.query(children, columns, null, null, null)?.use { c ->
                    while (c.moveToNext()) {
                        val name = c.getString(1) ?: continue
                        val folder = c.getString(2) == DocumentsContract.Document.MIME_TYPE_DIR
                        if (folder || Downloads.isComicFile(name)) list += DocItem(c.getString(0), name, folder, if (c.isNull(3)) 0 else c.getLong(3))
                    }
                }
                list.sortedWith(compareBy<DocItem> { !it.isFolder }.thenComparator { a, b -> org.comicrack.sync.ComicArchive.naturalCompare(a.name, b.name) })
            }
        }.onSuccess { items = it }.onFailure { error = "Can't open this folder. Remove it and add it again.\n(${it.message})" }
        loading = false
    }
    BrowserFrame(title, { go(if (place.ids.size > 1) place.copy(ids = place.ids.dropLast(1)) else null) }, loading, error, { attempt++ }) {
        if (!loading && items.isEmpty() && error == null) item { Text("No folders or comics here.", Modifier.padding(24.dp)) }
        items(items, key = { it.id }) { item ->
            FileRow(item.name, item.isFolder, item.size) {
                if (item.isFolder) go(place.copy(ids = place.ids + (item.id to item.name)))
                else {
                    val uri = DocumentsContract.buildDocumentUriUsingTree(tree, item.id)
                    app.downloads.start("file:$uri", item.name, done = { onOpenBook(it.file.path) }) { progress ->
                        Downloads.device(context, uri, item.name, item.size, progress)
                    }
                }
            }
        }
    }
}

@Composable
private fun FileRow(name: String, isFolder: Boolean, size: Long, onClick: () -> Unit) {
    val context = LocalContext.current
    val readable = isFolder || Downloads.isReadableFile(name)
    ListItem(
        headlineContent = { Text(name, maxLines = 2, overflow = TextOverflow.Ellipsis, color = if (readable) Color.Unspecified else MaterialTheme.colorScheme.onSurfaceVariant) },
        supportingContent = {
            if (!isFolder) Text(
                (if (size > 0) android.text.format.Formatter.formatShortFileSize(context, size) else "") +
                    (if (!readable) "  ·  Only CBZ can be read on the phone" else ""),
            )
        },
        leadingContent = { Icon(if (isFolder) Icons.Filled.Folder else Icons.Filled.Storage, null) },
        modifier = if (readable) Modifier.clickable(onClick = onClick) else Modifier,
    )
}

/** The downloads in progress, and the ones that failed, at the bottom of the browser. */
@Composable
private fun DownloadsBar() {
    val app = ComicRackApp.instance
    val jobs by app.downloads.jobs.collectAsStateWithLifecycle()
    if (jobs.isEmpty()) return
    Column(Modifier.fillMaxWidth().background(MaterialTheme.colorScheme.surfaceVariant).padding(horizontal = 16.dp, vertical = 8.dp)) {
        HorizontalDivider()
        for (job in jobs.values) {
            Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(vertical = 4.dp)) {
                Column(Modifier.weight(1f)) {
                    Text(job.title, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.bodyMedium)
                    if (job.error != null) Text(job.error, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
                    else LinearProgressIndicator(progress = { job.progress }, modifier = Modifier.fillMaxWidth().padding(top = 4.dp))
                }
                if (job.error != null) TextButton(onClick = { app.downloads.dismiss(job.key) }) { Text("OK") }
            }
        }
    }
}

private fun rootId(folder: DeviceFolder): String = DocumentsContract.getTreeDocumentId(Uri.parse(folder.uri))

private fun nameAndSize(context: android.content.Context, uri: Uri): Pair<String, Long> =
    context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
        if (c.moveToFirst()) (c.getString(0) ?: "Comic") to (if (c.isNull(1)) 0L else c.getLong(1)) else null
    } ?: ("Comic" to 0L)

private fun describe(e: Throwable): String = when (e) {
    is OpdsAuthException -> e.message + ". Go back, tap ⋮ › Edit and check the user name and password."
    is java.net.ConnectException, is java.net.SocketTimeoutException, is java.net.NoRouteToHostException ->
        "Can't reach the server. Check that it's running and that the phone is on the same network."
    is java.net.UnknownHostException -> "Can't find that server. Check the address."
    else -> e.message ?: e.javaClass.simpleName
}
