// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.graphics.Bitmap
import android.graphics.Canvas
import android.view.View
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.material3.darkColorScheme
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import org.comicrack.android.ComicRackApp
import org.comicrack.cloud.WebDavServer
import org.comicrack.opds.OpdsCatalog
import org.comicrack.opds.OpdsEntry
import org.comicrack.sync.ComicArchive
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.File

/**
 * The browser against real servers: ComicRack's OPDS server (OPDS_URL, user "reader", password
 * "secret") and a WebDAV server (WEBDAV_URL, same login, with "Saga 2.cbz" and a "Marvel" folder).
 * Skipped when they aren't given. Screenshots go to build/screenshots.
 */
@OptIn(ExperimentalTestApi::class)
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [34], qualifiers = "w360dp-h760dp-xhdpi")
class BrowseScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val orange = Color(0xFFE8681F)

    @Test
    fun browseStreamAndDownloadFromComicRack() {
        val url = System.getenv("OPDS_URL")
        assumeTrue("OPDS_URL not set", url != null)
        val app = ComicRackApp.instance
        app.lastDesktop = "192.168.1.20"
        app.sources.put(OpdsCatalog("pc", "ComicRack on my PC", url!!, "reader", "secret"))
        var streamed by mutableStateOf<Pair<OpdsCatalog, OpdsEntry>?>(null)
        var opened: String? = null
        val state = BrowseState()
        compose.setContent {
            MaterialTheme(colorScheme = darkColorScheme(primary = orange)) {
                val s = streamed
                if (s != null) StreamReaderScreen(s.first, s.second, onClose = { streamed = null })
                else BrowseScreen(state, onClose = {}, onOpenBook = { opened = it }, onStream = { c, e -> streamed = c to e })
            }
        }
        compose.waitUntilAtLeastOneExists(hasText("Add ComicRack"), 10_000)
        save("browse-home")

        compose.onNodeWithText("ComicRack on my PC").performClick()
        compose.waitUntilAtLeastOneExists(hasText("All Comics"), 20_000)
        save("browse-catalog")
        compose.onNodeWithText("All Comics").performClick()
        compose.waitUntilAtLeastOneExists(hasText("Saga #10 (2012)"), 20_000)
        waitIdle()
        save("browse-all-comics")

        compose.onNodeWithText("Saga #1 (2012)").performClick()
        compose.waitUntilAtLeastOneExists(hasText("Read now"), 10_000)
        waitIdle()
        save("browse-book-sheet")

        // download it: a CBZ is saved as it is
        compose.onNodeWithText("Download").performClick()
        compose.waitUntil(30_000) { app.local.books().any { it.info.title == "Saga #1 (2012)" } }
        val book = app.local.books().first { it.info.title == "Saga #1 (2012)" }
        ComicArchive(book.file).use { assertTrue(it.pageCount > 0) }
        compose.waitUntilAtLeastOneExists(hasText("Open"), 10_000)
        compose.onNodeWithText("Open").performClick()
        compose.waitUntil(5_000) { opened != null }
        assertEquals(book.file.path, opened)

        // stream another one
        compose.onNodeWithText("Saga #2 (2012)").performClick()
        compose.waitUntilAtLeastOneExists(hasText("Read now"), 10_000)
        compose.onNodeWithText("Read now").performClick()
        compose.waitUntil(5_000) { streamed != null }
        assertEquals("Saga #2 (2012)", streamed!!.second.title)
        // the first page comes from the server, then shows
        compose.waitUntil(30_000) {
            compose.onAllNodes(androidx.compose.ui.test.hasContentDescription("Page ", substring = true), useUnmergedTree = true)
                .fetchSemanticsNodes().isNotEmpty()
        }
        waitIdle()
        save("browse-streaming")
        val cached = File(app.cacheDir, "stream").walk().filter { it.name.endsWith(".img") }.toList()
        assertTrue("streamed pages are cached: $cached", cached.isNotEmpty())
    }

    @Test
    fun copyFromWebDav() {
        val url = System.getenv("WEBDAV_URL")
        assumeTrue("WEBDAV_URL not set", url != null)
        val app = ComicRackApp.instance
        app.sources.put(WebDavServer("dav", "Nextcloud", url!!, "reader", "secret"))
        var opened: String? = null
        compose.setContent {
            MaterialTheme(colorScheme = darkColorScheme(primary = orange)) {
                BrowseScreen(BrowseState(), onClose = {}, onOpenBook = { opened = it }, onStream = { _, _ -> })
            }
        }
        compose.waitUntilAtLeastOneExists(hasText("Nextcloud"), 10_000)
        compose.onNodeWithText("Nextcloud").performClick()
        compose.waitUntilAtLeastOneExists(hasText("Saga 2.cbz"), 20_000)
        waitIdle()
        save("browse-webdav")
        compose.onNodeWithText("Saga 2.cbz").performClick()
        // the download finishes on another thread and opens the book on the main thread
        compose.waitUntil(30_000) {
            org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
            opened != null || app.downloads.jobs.value.values.any { it.error != null }
        }
        assertEquals(null, app.downloads.jobs.value.values.firstOrNull()?.error)
        val book = app.findBook(opened!!)!!
        assertEquals("Saga 2", book.info.title)
        ComicArchive(book.file).use { assertEquals(3, it.pageCount) }
    }

    private fun waitIdle() {
        Thread.sleep(800)
        compose.waitForIdle()
    }

    @Suppress("UNCHECKED_CAST")
    private fun save(name: String) {
        var image: Bitmap? = null
        compose.runOnUiThread {
            val global = Class.forName("android.view.WindowManagerGlobal")
            val instance = global.getMethod("getInstance").invoke(null)
            val field = global.getDeclaredField("mViews").apply { isAccessible = true }
            val views = (field.get(instance) as List<View>).filter { it.isShown && it.width > 0 }
            val first = views.first()
            val bitmap = Bitmap.createBitmap(first.width, first.height, Bitmap.Config.ARGB_8888)
            val canvas = Canvas(bitmap)
            val origin = IntArray(2).also { first.getLocationOnScreen(it) }
            for (view in views) {
                val at = IntArray(2).also { view.getLocationOnScreen(it) }
                canvas.save()
                canvas.translate((at[0] - origin[0]).toFloat(), (at[1] - origin[1]).toFloat())
                view.draw(canvas)
                canvas.restore()
            }
            image = bitmap
        }
        val dir = File(System.getProperty("screenshots.dir") ?: "build/screenshots").apply { mkdirs() }
        File(dir, "$name.png").outputStream().use { image!!.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }
}
