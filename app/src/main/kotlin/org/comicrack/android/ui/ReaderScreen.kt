// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.graphics.Bitmap
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.rememberTransformableState
import androidx.compose.foundation.gestures.transformable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Bookmark
import androidx.compose.material.icons.filled.BookmarkBorder
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.filled.StarBorder
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.comicrack.android.ComicRackApp
import org.comicrack.android.Images
import org.comicrack.sync.ComicArchive

/**
 * Reads one synced book. The page, open count, rating and bookmarks are written to the book's
 * information file as they change, and go back to ComicRack at the next sync.
 */
@Composable
fun ReaderScreen(bookFile: String, onClose: () -> Unit) {
    val app = ComicRackApp.instance
    val book = remember(bookFile) { app.library.books().firstOrNull { it.file.name == bookFile } }
    if (book == null) {
        LaunchedEffect(Unit) { onClose() }
        return
    }
    val archive = remember(bookFile) { runCatching { ComicArchive(book.file) }.getOrNull() }
    DisposableEffect(bookFile) {
        onDispose {
            archive?.close()
            app.reloadLibrary()
        }
    }
    if (archive == null || archive.pageCount == 0) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { Text("This book can't be opened.", color = Color.White) }
        return
    }
    val info = book.info
    val scope = rememberCoroutineScope()
    fun save() = scope.launch(Dispatchers.IO) { runCatching { app.library.save(book) } }

    val start = info.currentPage.coerceIn(0, archive.pageCount - 1)
    val pager = rememberPagerState(initialPage = start) { archive.pageCount }
    var showControls by remember { mutableStateOf(false) }
    var rating by remember { mutableFloatStateOf(info.rating) }
    var bookmarkVersion by remember { mutableIntStateOf(0) }

    LaunchedEffect(bookFile) {
        info.markOpened()
        save()
        snapshotFlow { pager.settledPage }.collect { page ->
            info.setReadingPosition(page)
            save()
        }
    }

    Box(Modifier.fillMaxSize().background(Color.Black)) {
        HorizontalPager(
            state = pager,
            reverseLayout = info.rightToLeft,
            beyondViewportPageCount = 1,
            modifier = Modifier.fillMaxSize(),
        ) { index ->
            PageView(archive, index) { tapX, width ->
                // tap the outer thirds to turn pages, the middle to show the controls
                val third = width / 3
                val forward = if (info.rightToLeft) tapX < third else tapX > width - third
                val back = if (info.rightToLeft) tapX > width - third else tapX < third
                when {
                    forward && pager.currentPage < archive.pageCount - 1 -> scope.launch { pager.animateScrollToPage(pager.currentPage + 1) }
                    back && pager.currentPage > 0 -> scope.launch { pager.animateScrollToPage(pager.currentPage - 1) }
                    !forward && !back -> showControls = !showControls
                }
            }
        }

        AnimatedVisibility(visible = showControls, modifier = Modifier.align(Alignment.TopCenter)) {
            val page = pager.currentPage
            val bookmarked = remember(page, bookmarkVersion) { info.pages.any { it.image == page && !it.bookmark.isNullOrEmpty() } }
            Row(
                Modifier.fillMaxWidth().background(Color(0xCC000000)).statusBarsPadding().padding(4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                IconButton(onClick = onClose) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back", tint = Color.White) }
                Text(info.caption, color = Color.White, maxLines = 1, modifier = Modifier.weight(1f))
                IconButton(onClick = {
                    info.setBookmark(page, if (bookmarked) null else "Page ${page + 1}")
                    bookmarkVersion++
                    save()
                }) {
                    Icon(if (bookmarked) Icons.Filled.Bookmark else Icons.Filled.BookmarkBorder, "Bookmark", tint = Color.White)
                }
            }
        }

        AnimatedVisibility(visible = showControls, modifier = Modifier.align(Alignment.BottomCenter)) {
            Column(Modifier.fillMaxWidth().background(Color(0xCC000000)).navigationBarsPadding().padding(horizontal = 16.dp, vertical = 8.dp)) {
                Row(horizontalArrangement = Arrangement.Center, modifier = Modifier.fillMaxWidth()) {
                    for (star in 1..5) {
                        IconButton(onClick = {
                            rating = if (rating == star.toFloat()) 0f else star.toFloat()
                            info.setRating(rating)
                            save()
                        }) {
                            Icon(if (rating >= star) Icons.Filled.Star else Icons.Filled.StarBorder, "$star stars", tint = MaterialTheme.colorScheme.primary)
                        }
                    }
                }
                Text("${pager.currentPage + 1} / ${archive.pageCount}", color = Color.White, modifier = Modifier.align(Alignment.CenterHorizontally))
                if (archive.pageCount > 1) {
                    Slider(
                        value = pager.currentPage.toFloat(),
                        onValueChange = { scope.launch { pager.scrollToPage(it.toInt()) } },
                        valueRange = 0f..(archive.pageCount - 1).toFloat(),
                        modifier = Modifier.graphicsLayer { if (info.rightToLeft) scaleX = -1f },
                    )
                }
            }
        }
    }
}

@Composable
private fun PageView(archive: ComicArchive, index: Int, onTap: (Float, Float) -> Unit) {
    BoxWithConstraints(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        val density = LocalDensity.current
        val widthPx = with(density) { maxWidth.toPx() }
        val heightPx = with(density) { maxHeight.toPx() }
        var bitmap by remember(index) { mutableStateOf<Bitmap?>(null) }
        LaunchedEffect(index) {
            bitmap = withContext(Dispatchers.IO) {
                runCatching {
                    // zoomed pages stay sharp up to twice the screen size
                    Images.decode(synchronized(archive) { archive.readPage(index) }, (widthPx * 2).toInt(), (heightPx * 2).toInt())
                }.getOrNull()
            }
        }
        var scale by remember(index) { mutableFloatStateOf(1f) }
        var offsetX by remember(index) { mutableFloatStateOf(0f) }
        var offsetY by remember(index) { mutableFloatStateOf(0f) }
        val transform = rememberTransformableState { zoom, pan, _ ->
            scale = (scale * zoom).coerceIn(1f, 5f)
            if (scale == 1f) {
                offsetX = 0f
                offsetY = 0f
            } else {
                val maxX = widthPx * (scale - 1) / 2
                val maxY = heightPx * (scale - 1) / 2
                offsetX = (offsetX + pan.x).coerceIn(-maxX, maxX)
                offsetY = (offsetY + pan.y).coerceIn(-maxY, maxY)
            }
        }
        val image = bitmap
        if (image == null) {
            CircularProgressIndicator()
        } else {
            Image(
                bitmap = image.asImageBitmap(),
                contentDescription = "Page ${index + 1}",
                contentScale = ContentScale.Fit,
                modifier = Modifier
                    .fillMaxSize()
                    .pointerInput(index) {
                        detectTapGestures(
                            onDoubleTap = {
                                if (scale > 1f) {
                                    scale = 1f; offsetX = 0f; offsetY = 0f
                                } else {
                                    scale = 2.5f
                                }
                            },
                            onTap = { onTap(it.x, size.width.toFloat()) },
                        )
                    }
                    // only take over drags while zoomed in, so swiping still turns pages
                    .transformable(transform, canPan = { scale > 1f })
                    .graphicsLayer {
                        scaleX = scale
                        scaleY = scale
                        translationX = offsetX
                        translationY = offsetY
                    },
            )
        }
    }
}
