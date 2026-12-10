// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.graphics.Bitmap
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Sync
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.PrimaryScrollableTabRow
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Tab
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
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
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.comicrack.android.ComicRackApp
import org.comicrack.android.Images
import org.comicrack.android.SyncService
import org.comicrack.sync.Book

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun LibraryScreen(onOpen: (Book) -> Unit, onSettings: () -> Unit) {
    val app = ComicRackApp.instance
    val context = LocalContext.current
    val state by app.libraryFlow.collectAsStateWithLifecycle()
    val sync by app.syncStatus.collectAsStateWithLifecycle()
    // tab 0 is every book; the others are the desktop's reading lists, in their order
    val tabs = listOf("All books") + state.lists.map { it.name }
    var tab by rememberSaveable { mutableIntStateOf(0) }
    if (tab >= tabs.size) tab = 0
    val books = if (tab == 0) state.books else {
        val byId = state.books.associateBy { it.id }
        state.lists[tab - 1].bookIds.mapNotNull { byId[it] }
    }

    Scaffold(
        topBar = {
            Column {
                TopAppBar(
                    title = { Text("ComicRack") },
                    actions = {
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
        if (books.isEmpty()) {
            Box(Modifier.fillMaxSize().padding(padding).padding(32.dp), contentAlignment = Alignment.Center) {
                Text(
                    if (state.books.isEmpty())
                        "No comics yet.\n\nIn ComicRack on your PC, open Edit › Devices, add this phone (\"${app.deviceName}\") and choose the lists to sync. Then tap Sync above, or sync from ComicRack."
                    else "This list is empty.",
                    textAlign = TextAlign.Center,
                    style = MaterialTheme.typography.bodyLarge,
                )
            }
        } else {
            LazyVerticalGrid(
                columns = GridCells.Adaptive(110.dp),
                contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = padding.calculateTopPadding() + 12.dp, bottom = padding.calculateBottomPadding() + 12.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                items(books, key = { it.file.name }) { book -> BookTile(book) { onOpen(book) } }
            }
        }
    }
}

@Composable
private fun BookTile(book: Book, onClick: () -> Unit) {
    val context = LocalContext.current
    var cover by remember(book.file.name, book.file.lastModified()) { mutableStateOf<Bitmap?>(null) }
    LaunchedEffect(book.file.name, book.file.lastModified()) {
        cover = withContext(Dispatchers.IO) { Images.cover(book, context.cacheDir) }
    }
    val info = book.info
    val pages = info.pageCount
    val read = if (pages > 0 && info.openedCount > 0) ((info.lastPageRead + 1) * 100 / pages).coerceIn(0, 100) else 0
    Column(Modifier.clickable(onClick = onClick)) {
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
