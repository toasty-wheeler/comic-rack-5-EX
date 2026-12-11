// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.view.View
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasProgressBarRangeInfo
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipeUp
import androidx.compose.ui.unit.dp
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.ByteArrayOutputStream
import java.io.File

/** Pages with a big number and a coloured frame, so layouts are easy to see. */
class FakeBook(private val sizes: List<Pair<Int, Int>>) : PageSource {
    override val pageCount get() = sizes.size

    override fun read(index: Int): ByteArray {
        val (w, h) = sizes[index]
        val bitmap = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        val hue = (index * 47f) % 360f
        canvas.drawColor(android.graphics.Color.HSVToColor(floatArrayOf(hue, 0.25f, 1f)))
        val paint = Paint(Paint.ANTI_ALIAS_FLAG)
        paint.color = android.graphics.Color.HSVToColor(floatArrayOf(hue, 0.8f, 0.6f))
        paint.style = Paint.Style.STROKE
        paint.strokeWidth = w / 30f
        canvas.drawRect(0f, 0f, w.toFloat(), h.toFloat(), paint)
        // panels
        val rows = (h / (w * 0.5f)).toInt().coerceIn(2, 12)
        paint.strokeWidth = w / 120f
        for (r in 0 until rows) {
            val top = h * r / rows.toFloat() + w * 0.05f
            canvas.drawRect(w * 0.06f, top, w * 0.94f, top + h / rows.toFloat() - w * 0.05f, paint)
        }
        paint.style = Paint.Style.FILL
        paint.textSize = minOf(w, h) / 3f
        paint.textAlign = Paint.Align.CENTER
        canvas.drawText("${index + 1}", w / 2f, h / 2f + paint.textSize / 3, paint)
        return ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }
}

/** One page, red at the top and blue at the bottom, to see where the ambilight takes its colours from. */
class TwoToneBook : PageSource {
    override val pageCount get() = 1

    override fun read(index: Int): ByteArray {
        val bitmap = Bitmap.createBitmap(800, 1230, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        canvas.drawColor(android.graphics.Color.rgb(220, 30, 30))
        val paint = Paint().apply { color = android.graphics.Color.rgb(30, 60, 220) }
        canvas.drawRect(0f, 615f, 800f, 1230f, paint)
        return ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }
}

@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [34], qualifiers = "w360dp-h760dp-xhdpi")
class ReaderScreenshotTest {
    @get:Rule
    val compose = createComposeRule()

    private val comic = FakeBook(listOf(800 to 1230) + List(7) { 800 to 1230 } + listOf(1600 to 1230) + List(3) { 800 to 1230 })

    private fun show(
        book: PageSource,
        mode: ReadingMode,
        start: Int = 0,
        rightToLeft: Boolean = false,
        controls: Boolean = false,
        modes: Boolean = false,
    ) {
        // the loading spinners never stop, so time only moves when the test moves it
        compose.mainClock.autoAdvance = false
        compose.setContent {
            var current by remember { mutableIntStateOf(start) }
            var jump by remember { mutableStateOf(Jump(start, 0)) }
            var m by remember { mutableStateOf(mode) }
            ReaderContent(
                source = book,
                caption = "Test Comic #1",
                rightToLeft = rightToLeft,
                mode = m,
                onModeChange = { m = it },
                page = current,
                onPage = { current = it },
                jump = jump,
                onJump = { current = it; jump = Jump(it, jump.serial + 1) },
                rating = 4f,
                onRating = {},
                bookmarked = false,
                onBookmark = {},
                onClose = {},
                showControlsAtStart = controls,
                showModesAtStart = modes,
            )
        }
        settle()
    }

    /** Lets the pages load (they're read on other threads) and animations finish. */
    /** Whether the page is on screen (the pages next to it are laid out too, off screen). */
    private fun shown(page: Int): Boolean {
        val screen = compose.onRoot().fetchSemanticsNode().boundsInRoot
        return compose.onAllNodes(hasContentDescription("Page $page"), useUnmergedTree = true).fetchSemanticsNodes()
            .any { it.boundsInRoot.overlaps(screen) && it.boundsInRoot.width > 1f }
    }

    private fun settle(done: () -> Boolean = { true }) {
        val until = System.currentTimeMillis() + 20_000
        var quiet = 0
        while (System.currentTimeMillis() < until && quiet < 5) {
            compose.mainClock.advanceTimeBy(100)
            Thread.sleep(15)
            val loading = compose.onAllNodes(hasProgressBarRangeInfo(ProgressBarRangeInfo.Indeterminate), useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty()
            val pages = compose.onAllNodes(hasContentDescription("Page ", substring = true), useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty()
            quiet = if (!loading && pages && done()) quiet + 1 else 0
        }
        compose.mainClock.advanceTimeBy(1000)
    }

    private fun save(name: String): Bitmap {
        val image = capture()
        val dir = File(System.getProperty("screenshots.dir") ?: "build/screenshots").apply { mkdirs() }
        File(dir, "$name.png").outputStream().use { image.compress(Bitmap.CompressFormat.PNG, 100, it) }
        return image
    }

    /** Draws every window (the reading mode sheet is one of its own) into one picture. */
    @Suppress("UNCHECKED_CAST")
    private fun capture(): Bitmap {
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
        return image!!
    }

    /** The share of pixels that aren't the black background. */
    private fun covered(image: Bitmap): Float {
        var n = 0
        val step = 4
        var total = 0
        for (y in 0 until image.height step step) for (x in 0 until image.width step step) {
            total++
            if (image.getPixel(x, y) and 0xFFFFFF > 0x101010) n++
        }
        return n / total.toFloat()
    }

    @Test
    fun singlePageFitToWindow() {
        show(comic, ReadingMode(PageLayout.Single, PageFit.Window, ambilight = false), controls = true)
        val image = save("01-single-fit-window")
        val c = covered(image)
        assertTrue("page fills the width, not the height: $c", c in 0.5f..0.95f)
    }

    @Test
    fun ambilightFillsTheBars() {
        show(comic, ReadingMode(PageLayout.Single, PageFit.Window, ambilight = true), start = 4)
        val image = save("01b-ambilight")
        // the bars above and below the page glow in its colours instead of staying black
        val bar = image.getPixel(image.width / 2, image.height / 20)
        assertTrue("bar colour ${Integer.toHexString(bar)}", bar and 0xFFFFFF > 0x101010)
        assertTrue(covered(image) > 0.97f)
    }

    @Test
    fun ambilightFollowsTheEdges() {
        show(TwoToneBook(), ReadingMode(PageLayout.Single, PageFit.Window, ambilight = true))
        val image = save("01c-ambilight-edges")
        val above = image.getPixel(image.width / 2, image.height / 12)
        val below = image.getPixel(image.width / 2, image.height * 11 / 12)
        val r = { c: Int -> c shr 16 and 0xFF }
        val b = { c: Int -> c and 0xFF }
        assertTrue("above ${Integer.toHexString(above)}", r(above) > 2 * b(above) && r(above) > 40)
        assertTrue("below ${Integer.toHexString(below)}", b(below) > 2 * r(below) && b(below) > 40)
    }

    @Test
    fun aShakyTapShowsTheControls() {
        show(comic, ReadingMode(PageLayout.Single, PageFit.Window, PageTurn.Slide), start = 2)
        assertTrue(compose.onAllNodes(hasContentDescription("Reading mode")).fetchSemanticsNodes().isEmpty())
        compose.onRoot().performTouchInput {
            down(center)
            moveBy(Offset(9.dp.toPx(), 4.dp.toPx()))
            moveBy(Offset(-3.dp.toPx(), 6.dp.toPx()))
            up()
        }
        settle()
        assertTrue("controls shown", compose.onAllNodes(hasContentDescription("Reading mode")).fetchSemanticsNodes().isNotEmpty())
        assertTrue("still page 3", shown(3))
        save("13-shaky-tap-controls")
    }

    @Test
    fun aShakyTapAtTheEdgeTurnsThePage() {
        show(comic, ReadingMode(PageLayout.Single, PageFit.Window, PageTurn.Slide), start = 2)
        compose.onRoot().performTouchInput {
            down(Offset(width * 0.9f, height * 0.5f))
            moveBy(Offset(-12.dp.toPx(), 5.dp.toPx()))
            up()
        }
        settle { shown(4) && !shown(3) }
        assertTrue("on page 4", shown(4) && !shown(3))
    }

    @Test
    fun fitWidthOfATallPage() {
        show(FakeBook(listOf(800 to 2600, 800 to 2600)), ReadingMode(PageLayout.Single, PageFit.Width))
        val image = save("02-single-fit-width")
        assertTrue(covered(image) > 0.97f)
    }

    @Test
    fun twoPagesWithTheCoverAlone() {
        show(comic, ReadingMode(PageLayout.Double, PageFit.Window), start = 3)
        save("03-two-pages")
    }

    @Test
    @Config(qualifiers = "w760dp-h360dp-xhdpi")
    fun twoPagesInLandscape() {
        show(comic, ReadingMode(PageLayout.DoubleLandscape, PageFit.Window), start = 1)
        val image = save("04-two-pages-landscape")
        assertTrue(covered(image) > 0.5f)
    }

    @Test
    @Config(qualifiers = "w760dp-h360dp-xhdpi")
    fun wideSpreadIsAlone() {
        show(comic, ReadingMode(PageLayout.DoubleLandscape, PageFit.Window), start = 8)
        // the pages pair up again once every page's size is known
        settle { !shown(8) }
        save("05-wide-page-alone")
        assertTrue(shown(9))
        assertTrue(!shown(8) && !shown(10))
    }

    @Test
    fun infiniteScroll() {
        show(comic, ReadingMode(PageLayout.Scroll, PageFit.Width), start = 0)
        compose.onRoot().performTouchInput { swipeUp(startY = bottom * 0.9f, endY = bottom * 0.2f, durationMillis = 400) }
        settle()
        val image = save("06-infinite-scroll")
        assertTrue(covered(image) > 0.97f)
    }

    @Test
    fun pageCurlHalfway() {
        show(comic, ReadingMode(PageLayout.Single, PageFit.Window, PageTurn.Curl), start = 2)
        compose.onRoot().performTouchInput {
            down(Offset(width * 0.95f, height * 0.8f))
            moveTo(Offset(width * 0.6f, height * 0.78f))
            moveTo(Offset(width * 0.35f, height * 0.75f))
        }
        settle()
        save("07-page-curl")
        compose.onRoot().performTouchInput { up() }
        settle()
        save("08-page-curl-done")
    }

    @Test
    fun mangaPageCurl() {
        show(comic, ReadingMode(PageLayout.Single, PageFit.Window, PageTurn.Curl), start = 2, rightToLeft = true)
        compose.onRoot().performTouchInput {
            down(Offset(width * 0.05f, height * 0.2f))
            moveTo(Offset(width * 0.4f, height * 0.22f))
            moveTo(Offset(width * 0.6f, height * 0.25f))
        }
        settle()
        save("09-page-curl-manga")
        assertTrue("the next page shows under the curl", shown(4))
        compose.onRoot().performTouchInput { up() }
    }

    @Test
    fun noAnimationKeepsThePageStill() {
        show(comic, ReadingMode(PageLayout.Single, PageFit.Window, PageTurn.None), start = 2)
        val before = save("10-none-before")
        compose.onRoot().performTouchInput {
            down(Offset(width * 0.9f, height * 0.5f))
            moveTo(Offset(width * 0.75f, height * 0.5f))
        }
        settle()
        val during = save("11-none-during-swipe")
        compose.onRoot().performTouchInput { up() }
        // a short swipe: the same page, unmoved
        assertEquals(before.getPixel(before.width / 2, before.height / 2), during.getPixel(during.width / 2, during.height / 2))
    }

    @Test
    fun readingModeSheet() {
        show(comic, ReadingMode(PageLayout.Single, PageFit.Window, PageTurn.Curl), modes = true)
        save("12-reading-mode-sheet")
    }
}
