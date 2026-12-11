// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.graphics.Bitmap
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Clear
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Sync
import androidx.compose.material.icons.filled.TravelExplore
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.TextButton
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.PrimaryScrollableTabRow
import androidx.compose.material3.Scaffold
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.material3.Tab
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.comicrack.android.ComicRackApp
import org.comicrack.android.Images
import org.comicrack.android.SyncService
import org.comicrack.sync.Book

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun LibraryScreen(onOpen: (Book) -> Unit, onSettings: () -> Unit, onBrowse: () -> Unit) {
    val app = ComicRackApp.instance
    val context = LocalContext.current
    val state by app.libraryFlow.collectAsStateWithLifecycle()
    val sync by app.syncStatus.collectAsStateWithLifecycle()
    // tab 0 is every book, then the books downloaded to the phone, then the desktop's reading lists
    val hasDownloads = state.downloaded.isNotEmpty()
    val tabs = listOf("All books") + (if (hasDownloads) listOf("Downloaded") else emptyList()) + state.lists.map { it.name }
    val firstList = if (hasDownloads) 2 else 1
    var tab by rememberSaveable { mutableIntStateOf(0) }
    var query by rememberSaveable { mutableStateOf("") }
    val scope = rememberCoroutineScope()
    if (tab >= tabs.size) tab = 0
    val books = when {
        tab == 0 -> state.books
        hasDownloads && tab == 1 -> state.downloaded
        else -> {
            val byId = state.books.associateBy { it.id }
            state.lists[tab - firstList].bookIds.mapNotNull { byId[it] }
        }
    }
    var removing by remember { mutableStateOf<Book?>(null) }

    Scaffold(
        topBar = {
            Column {
                TopAppBar(
                    title = { Text("ComicRack") },
                    actions = {
                        IconButton(onClick = onBrowse) { Icon(Icons.Filled.TravelExplore, contentDescription = "Browse catalogs and cloud drives") }
                        IconButton(onClick = { SyncService.start(context, SyncService.ACTION_SYNC_NOW) }) {
                            Icon(Icons.Filled.Sync, contentDescription = "Sync now")
                        }
                        IconButton(onClick = onSettings) { Icon(Icons.Filled.Settings, contentDescription = "Settings") }
                    }
                )
                if (sync.syncing) LinearProgressIndicator(progress = { sync.progress / 100f }, modifier = Modifier.fillMaxWidth())
                if (tabs.size > 1) {
                    PrimaryScrollableTabRow(selectedTabIndex = tab, edgePadding = 8.dp) {
                        tabs.forEachIndexed { i, name -> Tab(selected = tab == i, onClick = { tab = i }, text = { Text(name) }) }
                    }
                }
            }
        }
    ) { padding ->
        var refreshing by remember { mutableStateOf(false) }
        // pulled down past the top: reload the books and ask ComicRack to sync
        PullToRefreshBox(
            isRefreshing = refreshing,
            onRefresh = {
                refreshing = true
                SyncService.start(context, SyncService.ACTION_SYNC_NOW)
                scope.launch {
                    withContext(Dispatchers.IO) { app.reloadLibrary() }
                    delay(700)
                    refreshing = false
                }
            },
            modifier = Modifier.fillMaxSize().padding(top = padding.calculateTopPadding()),
        ) {
            if (state.books.isEmpty()) {
                // scrollable, so it can be pulled down too
                Box(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(32.dp), contentAlignment = Alignment.Center) {
                    Text(
                        "No comics yet.\n\nIn ComicRack on your PC, open Edit › Devices, add this phone (\"${app.deviceName}\") and choose the lists to sync. Then tap Sync above, pull down here, or sync from ComicRack.\n\nOr tap the globe to browse your PC's library, a catalog or a cloud drive.",
                        textAlign = TextAlign.Center,
                        style = MaterialTheme.typography.bodyLarge,
                    )
                }
            } else {
                LibraryGrid(books, query, { query = it }, padding.calculateBottomPadding(), onOpen) { book ->
                    if (app.local.contains(book)) removing = book
                }
            }
        }
    }
    removing?.let { book ->
        AlertDialog(
            onDismissRequest = { removing = null },
            title = { Text("Remove from phone?") },
            text = { Text("\"${book.info.caption.ifEmpty { book.file.nameWithoutExtension }}\" was downloaded to this phone. Removing it frees the space; you can download it again.") },
            confirmButton = {
                TextButton(onClick = {
                    app.local.delete(book)
                    removing = null
                    app.reloadLibrarySoon()
                }) { Text("Remove") }
            },
            dismissButton = { TextButton(onClick = { removing = null }) { Text("Cancel") } },
        )
    }
}

private fun Book.matches(query: String): Boolean {
    val words = query.trim().split(Regex("\\s+")).filter { it.isNotEmpty() }
    val text = listOf(info.caption, info.series, info.title, info.writer, file.nameWithoutExtension).joinToString(" ")
    return words.all { text.contains(it, ignoreCase = true) }
}

/**
 * The covers, with a search field above them that's hidden until you pull the grid down a little,
 * like iOS. Left half shown, it slides back up or fully into view.
 */
@Composable
private fun LibraryGrid(books: List<Book>, query: String, onQuery: (String) -> Unit, bottom: Dp, onOpen: (Book) -> Unit, onLongPress: (Book) -> Unit) {
    val shown = if (query.isBlank()) books else books.filter { it.matches(query) }
    // item 0 is the search field: start on item 1, so it's just out of view
    val grid = rememberLazyGridState(initialFirstVisibleItemIndex = if (query.isEmpty()) 1 else 0)
    val searching by rememberUpdatedState(query.isNotEmpty())
    LaunchedEffect(grid) {
        snapshotFlow { grid.isScrollInProgress }.collect { scrolling ->
            if (scrolling || grid.firstVisibleItemIndex != 0 || grid.firstVisibleItemScrollOffset == 0) return@collect
            val height = grid.layoutInfo.visibleItemsInfo.firstOrNull { it.index == 0 }?.size?.height ?: return@collect
            if (grid.firstVisibleItemScrollOffset > height / 2 && !searching) grid.animateScrollToItem(1) else grid.animateScrollToItem(0)
        }
    }
    LazyVerticalGrid(
        state = grid,
        columns = GridCells.Adaptive(110.dp),
        contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 8.dp, bottom = bottom + 12.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
        modifier = Modifier.fillMaxSize(),
    ) {
        item(key = "search", span = { GridItemSpan(maxLineSpan) }) {
            OutlinedTextField(
                value = query,
                onValueChange = onQuery,
                placeholder = { Text("Search") },
                leadingIcon = { Icon(Icons.Filled.Search, contentDescription = null) },
                trailingIcon = {
                    if (query.isNotEmpty()) IconButton(onClick = { onQuery("") }) { Icon(Icons.Filled.Clear, contentDescription = "Clear search") }
                },
                singleLine = true,
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth(),
            )
        }
        if (shown.isEmpty()) {
            item(key = "empty", span = { GridItemSpan(maxLineSpan) }) {
                Text(
                    if (query.isNotBlank()) "No books match \"$query\"." else "This list is empty.",
                    textAlign = TextAlign.Center,
                    style = MaterialTheme.typography.bodyLarge,
                    modifier = Modifier.fillMaxWidth().padding(32.dp),
                )
            }
        }
        items(shown, key = { it.file.path }) { book -> BookTile(book, { onLongPress(book) }) { onOpen(book) } }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun BookTile(book: Book, onLongPress: () -> Unit, onClick: () -> Unit) {
    val context = LocalContext.current
    var cover by remember(book.file.name, book.file.lastModified()) { mutableStateOf<Bitmap?>(null) }
    LaunchedEffect(book.file.name, book.file.lastModified()) {
        cover = withContext(Dispatchers.IO) { Images.cover(book, context.cacheDir) }
    }
    val info = book.info
    val pages = info.pageCount
    val read = if (pages > 0 && info.openedCount > 0) ((info.lastPageRead + 1) * 100 / pages).coerceIn(0, 100) else 0
    Column(Modifier.combinedClickable(onClick = onClick, onLongClick = onLongPress)) {
        Box(Modifier.fillMaxWidth().aspectRatio(2f / 3f).clip(RoundedCornerShape(6.dp)).background(Color(0xFF2A2A2A))) {
            cover?.let { Image(it.asImageBitmap(), contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize()) }
            if (read in 1..99) {
                LinearProgressIndicator(progress = { read / 100f }, modifier = Modifier.fillMaxWidth().align(Alignment.BottomCenter))
            }
            if (read >= 100) {
                Text("✓", color = Color.White, modifier = Modifier.align(Alignment.TopEnd).background(MaterialTheme.colorScheme.primary, RoundedCornerShape(bottomStart = 6.dp)).padding(horizontal = 6.dp))
            }
        }
        Spacer(Modifier.height(4.dp))
        Text(info.caption.ifEmpty { book.file.nameWithoutExtension }, style = MaterialTheme.typography.bodySmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
    }
}
