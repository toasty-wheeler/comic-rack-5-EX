// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.content.res.Configuration
import android.app.Activity
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.FastOutLinearInEasing
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.AutoStories
import androidx.compose.material.icons.filled.Bookmark
import androidx.compose.material.icons.filled.BookmarkBorder
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.filled.StarBorder
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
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
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.unit.dp
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.launch
import org.comicrack.android.ComicRackApp
import org.comicrack.sync.ComicArchive

/**
 * Reads one synced book. The page, open count, rating and bookmarks are written to the book's
 * information file as they change, and go back to ComicRack at the next sync.
 */
@Composable
fun ReaderScreen(bookFile: String, onClose: () -> Unit) {
    val app = ComicRackApp.instance
    // the book's file path: a synced book or one downloaded to the phone
    val book = remember(bookFile) { app.findBook(bookFile) }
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
    fun save() = scope.launch(Dispatchers.IO) { runCatching { app.saveBook(book) } }

    val source = remember(archive) { archive.asPageSource() }
    var mode by remember { mutableStateOf(app.readingMode) }
    val start = info.currentPage.coerceIn(0, archive.pageCount - 1)
    var page by remember { mutableIntStateOf(start) }
    var jump by remember { mutableStateOf(Jump(start, 0)) }
    var rating by remember { mutableFloatStateOf(info.rating) }
    var bookmarkVersion by remember { mutableIntStateOf(0) }

    // full screen while reading; the status and navigation bars come back with the controls
    val view = LocalView.current
    val bars = remember(view) {
        (view.context as? Activity)?.window?.let { window ->
            WindowCompat.getInsetsController(window, view).apply {
                systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        }
    }
    DisposableEffect(bars) {
        onDispose { bars?.show(WindowInsetsCompat.Type.systemBars()) }
    }

    LaunchedEffect(bookFile) {
        info.markOpened()
        save()
        snapshotFlow { page }.drop(1).collect {
            info.setReadingPosition(it)
            save()
        }
    }

    ReaderContent(
        source = source,
        caption = info.caption,
        rightToLeft = info.rightToLeft,
        mode = mode,
        onModeChange = {
            mode = it
            app.readingMode = it
        },
        page = page,
        onPage = { page = it },
        jump = jump,
        onJump = {
            page = it
            jump = Jump(it, jump.serial + 1)
        },
        rating = rating,
        onRating = {
            rating = it
            info.setRating(it)
            save()
        },
        bookmarked = remember(page, bookmarkVersion) { info.pages.any { it.image == page && !it.bookmark.isNullOrEmpty() } },
        onBookmark = { on ->
            info.setBookmark(page, if (on) "Page ${page + 1}" else null)
            bookmarkVersion++
            save()
        },
        onClose = onClose,
        onControlsVisible = { visible ->
            if (visible) bars?.show(WindowInsetsCompat.Type.systemBars()) else bars?.hide(WindowInsetsCompat.Type.systemBars())
        },
    )
}

/** The reader without the book file around it, so it can be shown with any pages. */
@Composable
fun ReaderContent(
    source: PageSource,
    caption: String,
    rightToLeft: Boolean,
    mode: ReadingMode,
    onModeChange: (ReadingMode) -> Unit,
    page: Int,
    onPage: (Int) -> Unit,
    jump: Jump,
    onJump: (Int) -> Unit,
    rating: Float,
    onRating: (Float) -> Unit,
    bookmarked: Boolean,
    onBookmark: (Boolean) -> Unit,
    onClose: () -> Unit,
    showControlsAtStart: Boolean = false,
    showModesAtStart: Boolean = false,
    onControlsVisible: (Boolean) -> Unit = {},
    /** Off for streamed books, which have nowhere to keep a rating or bookmarks. */
    canRate: Boolean = true,
) {
    var showControls by remember { mutableStateOf(showControlsAtStart) }
    var showModes by remember { mutableStateOf(showModesAtStart) }
    LaunchedEffect(showControls) { onControlsVisible(showControls) }
    val sizes = remember(source) { PageSizes() }
    val landscape = LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE
    val twoPages = mode.layout == PageLayout.Double || (mode.layout == PageLayout.DoubleLandscape && landscape)
    // two pages need to know which pages are wide, and infinite scroll how tall each page is
    LaunchedEffect(source, twoPages, mode.layout) {
        if (twoPages || mode.layout == PageLayout.Scroll) sizes.scan(source)
    }

    Box(Modifier.fillMaxSize().background(Color.Black)) {
        if (mode.layout == PageLayout.Scroll) {
            ScrollReader(source, mode.fit, rightToLeft, sizes, page, jump, onPage, { showControls = !showControls })
        } else {
            PagedReader(source, mode, twoPages, rightToLeft, sizes, page, jump, onPage, { showControls = !showControls })
        }

        // the bars slide in from the screen's edges and fade, quick to go and a little slower to come
        AnimatedVisibility(
            visible = showControls,
            modifier = Modifier.align(Alignment.TopCenter),
            enter = slideInVertically(tween(280, easing = LinearOutSlowInEasing)) { -it } + fadeIn(tween(220)),
            exit = slideOutVertically(tween(200, easing = FastOutLinearInEasing)) { -it } + fadeOut(tween(180)),
        ) {
            Row(
                Modifier
                    .fillMaxWidth()
                    .background(Brush.verticalGradient(listOf(Color(0xEE000000), Color(0xB3000000))))
                    .statusBarsPadding()
                    .padding(4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                IconButton(onClick = onClose) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back", tint = Color.White) }
                Text(caption, color = Color.White, maxLines = 1, modifier = Modifier.weight(1f))
                IconButton(onClick = { showModes = true }) { Icon(Icons.Filled.AutoStories, "Reading mode", tint = Color.White) }
                if (canRate) {
                    IconButton(onClick = { onBookmark(!bookmarked) }) {
                        Icon(if (bookmarked) Icons.Filled.Bookmark else Icons.Filled.BookmarkBorder, "Bookmark", tint = Color.White)
                    }
                }
            }
        }

        AnimatedVisibility(
            visible = showControls,
            modifier = Modifier.align(Alignment.BottomCenter),
            enter = slideInVertically(tween(280, easing = LinearOutSlowInEasing)) { it } + fadeIn(tween(220)),
            exit = slideOutVertically(tween(200, easing = FastOutLinearInEasing)) { it } + fadeOut(tween(180)),
        ) {
            Column(
                Modifier
                    .fillMaxWidth()
                    .background(Brush.verticalGradient(listOf(Color(0xB3000000), Color(0xEE000000))))
                    .navigationBarsPadding()
                    .padding(horizontal = 16.dp, vertical = 8.dp),
            ) {
                if (canRate) Row(horizontalArrangement = Arrangement.Center, modifier = Modifier.fillMaxWidth()) {
                    for (star in 1..5) {
                        IconButton(onClick = { onRating(if (rating == star.toFloat()) 0f else star.toFloat()) }) {
                            Icon(if (rating >= star) Icons.Filled.Star else Icons.Filled.StarBorder, "$star stars", tint = MaterialTheme.colorScheme.primary)
                        }
                    }
                }
                Text("${page + 1} / ${source.pageCount}", color = Color.White, modifier = Modifier.align(Alignment.CenterHorizontally))
                if (source.pageCount > 1) {
                    Slider(
                        value = page.toFloat(),
                        onValueChange = { onJump(it.toInt()) },
                        valueRange = 0f..(source.pageCount - 1).toFloat(),
                        modifier = Modifier.graphicsLayer { if (rightToLeft) scaleX = -1f },
                    )
                }
            }
        }

        if (showModes) {
            ReadingModeSheet(mode, onModeChange) { showModes = false }
        }
    }
}

/** Page layout, fit and page turn, like ComicRack's View menu. */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun ReadingModeSheet(mode: ReadingMode, onChange: (ReadingMode) -> Unit, onDismiss: () -> Unit) {
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 24.dp)) {
            ModeSection("Page layout", PageLayout.entries, mode.layout, { it.label }) { onChange(mode.copy(layout = it)) }
            ModeSection("Fit", PageFit.entries, mode.fit, { it.label }) { onChange(mode.copy(fit = it)) }
            ModeSection("Page turn", PageTurn.entries, mode.turn, { it.label }, enabled = mode.layout != PageLayout.Scroll) {
                onChange(mode.copy(turn = it))
            }
            ModeSection("Around the page", listOf(true, false), mode.ambilight, { if (it) "Ambilight" else "Black" }, enabled = mode.layout != PageLayout.Scroll) {
                onChange(mode.copy(ambilight = it))
            }
            if (mode.layout == PageLayout.Scroll) {
                Text(
                    "Infinite scroll has no page turns or ambilight.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(top = 4.dp),
                )
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun <T> ModeSection(title: String, values: List<T>, selected: T, label: (T) -> String, enabled: Boolean = true, pick: (T) -> Unit) {
    Text(title, style = MaterialTheme.typography.titleSmall, modifier = Modifier.padding(top = 12.dp, bottom = 4.dp))
    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        for (value in values) {
            FilterChip(
                selected = value == selected,
                onClick = { pick(value) },
                label = { Text(label(value)) },
                enabled = enabled,
            )
        }
    }
}
