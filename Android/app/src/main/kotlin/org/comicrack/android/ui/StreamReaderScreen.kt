// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.app.Activity
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import org.comicrack.android.ComicRackApp
import org.comicrack.android.StreamSource
import org.comicrack.opds.OpdsCatalog
import org.comicrack.opds.OpdsClient
import org.comicrack.opds.OpdsEntry

/**
 * Reads a catalog book without downloading it: pages come one at a time (OPDS-PSE) as they're
 * shown. It starts where ComicRack says you stopped, or where you stopped streaming it here.
 */
@Composable
fun StreamReaderScreen(catalog: OpdsCatalog, entry: OpdsEntry, onClose: () -> Unit) {
    val app = ComicRackApp.instance
    val context = LocalContext.current
    val stream = entry.stream ?: return onClose()
    val width = remember { context.resources.displayMetrics.let { maxOf(it.widthPixels, it.heightPixels) }.coerceAtMost(2048) }
    val source = remember(entry.id) { StreamSource(OpdsClient(catalog), entry, width, context.cacheDir) }
    val key = catalog.url + "\n" + entry.id
    val start = remember(entry.id) {
        val here = app.streamPosition(key)
        (if (here >= 0) here else stream.lastRead).coerceIn(0, (stream.pageCount - 1).coerceAtLeast(0))
    }
    var page by remember { mutableIntStateOf(start) }
    var jump by remember { mutableStateOf(Jump(start, 0)) }
    var mode by remember { mutableStateOf(app.readingMode) }

    val view = LocalView.current
    val bars = remember(view) {
        (view.context as? Activity)?.window?.let { window ->
            WindowCompat.getInsetsController(window, view).apply {
                systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        }
    }
    DisposableEffect(bars) { onDispose { bars?.show(WindowInsetsCompat.Type.systemBars()) } }

    ReaderContent(
        source = source,
        caption = entry.title,
        rightToLeft = false,
        mode = mode,
        onModeChange = { mode = it; app.readingMode = it },
        page = page,
        onPage = { page = it; app.setStreamPosition(key, it) },
        jump = jump,
        onJump = { page = it; jump = Jump(it, jump.serial + 1); app.setStreamPosition(key, it) },
        rating = 0f,
        onRating = {},
        bookmarked = false,
        onBookmark = {},
        onClose = onClose,
        onControlsVisible = { visible ->
            if (visible) bars?.show(WindowInsetsCompat.Type.systemBars()) else bars?.hide(WindowInsetsCompat.Type.systemBars())
        },
        canRate = false,
    )
}
