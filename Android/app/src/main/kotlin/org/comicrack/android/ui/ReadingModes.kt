// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.content.SharedPreferences

/** How pages are laid out, like ComicRack's page layouts on the desktop. */
enum class PageLayout(val label: String) {
    Single("Single page"),
    Double("Two pages"),
    DoubleLandscape("Two pages in landscape"),
    Scroll("Infinite scroll"),
}

/** How a page (or two-page spread) is sized to the screen, like ComicRack's fit modes. */
enum class PageFit(val label: String) {
    Window("Fit to window"),
    Width("Fit width"),
    Height("Fit height"),
    Original("Original size"),
}

/** How the reader moves to the next page in the paged layouts. */
enum class PageTurn(val label: String) {
    Slide("Slide"),
    None("None"),
    Curl("Page curl"),
}

data class ReadingMode(
    val layout: PageLayout = PageLayout.Single,
    val fit: PageFit = PageFit.Window,
    val turn: PageTurn = PageTurn.Slide,
    /** The page's colours glow around it, instead of black bars. */
    val ambilight: Boolean = true,
) {
    fun save(prefs: SharedPreferences) {
        prefs.edit()
            .putString("reader.layout", layout.name)
            .putString("reader.fit", fit.name)
            .putString("reader.turn", turn.name)
            .putBoolean("reader.ambilight", ambilight)
            .apply()
    }

    companion object {
        fun load(prefs: SharedPreferences): ReadingMode = ReadingMode(
            layout = enumOr(prefs.getString("reader.layout", null), PageLayout.Single),
            fit = enumOr(prefs.getString("reader.fit", null), PageFit.Window),
            turn = enumOr(prefs.getString("reader.turn", null), PageTurn.Slide),
            ambilight = prefs.getBoolean("reader.ambilight", true),
        )

        private inline fun <reified T : Enum<T>> enumOr(name: String?, default: T): T =
            enumValues<T>().firstOrNull { it.name == name } ?: default
    }
}

/**
 * Groups pages into what is shown at once. With two pages, the cover is shown alone (as in a
 * printed book), then pages go in pairs; a wide page (a double-page spread) is always alone.
 */
object Spreads {
    fun build(pageCount: Int, twoPages: Boolean, isWide: (Int) -> Boolean): List<List<Int>> {
        if (!twoPages) return (0 until pageCount).map { listOf(it) }
        val spreads = ArrayList<List<Int>>()
        var i = 0
        while (i < pageCount) {
            if (i == 0 || isWide(i) || i + 1 >= pageCount || isWide(i + 1)) {
                spreads.add(listOf(i))
                i++
            } else {
                spreads.add(listOf(i, i + 1))
                i += 2
            }
        }
        return spreads
    }

    fun indexOf(spreads: List<List<Int>>, page: Int): Int =
        spreads.indexOfFirst { page in it }.takeIf { it >= 0 } ?: 0
}

/** A rectangle in pixels. */
data class Box(val left: Float, val top: Float, val width: Float, val height: Float) {
    val right get() = left + width
    val bottom get() = top + height
}

/**
 * Where the pages of a spread go: their size after the fit mode, side by side at the same height
 * (right to left for manga), in a content area that may be larger than the screen.
 */
object SpreadLayout {
    class Placed(val contentWidth: Float, val contentHeight: Float, val pages: List<Box>)

    /** sizes: each page's width and height in pixels, in reading order. */
    fun place(sizes: List<Pair<Int, Int>>, fit: PageFit, viewWidth: Float, viewHeight: Float, rightToLeft: Boolean): Placed {
        if (sizes.isEmpty() || viewWidth <= 0f || viewHeight <= 0f) return Placed(viewWidth, viewHeight, emptyList())
        // the pages at a common height first
        val height = sizes.maxOf { it.second.coerceAtLeast(1) }.toFloat()
        val widths = sizes.map { (w, h) -> w.coerceAtLeast(1) * height / h.coerceAtLeast(1) }
        val width = widths.sum()
        val scale = when (fit) {
            PageFit.Window -> minOf(viewWidth / width, viewHeight / height)
            PageFit.Width -> viewWidth / width
            PageFit.Height -> viewHeight / height
            PageFit.Original -> 1f
        }
        val w = width * scale
        val h = height * scale
        val contentWidth = maxOf(w, viewWidth)
        val contentHeight = maxOf(h, viewHeight)
        var x = (contentWidth - w) / 2
        val y = (contentHeight - h) / 2
        val boxes = ArrayList<Box>()
        val order = if (rightToLeft) widths.indices.reversed() else widths.indices
        val placed = arrayOfNulls<Box>(widths.size)
        for (i in order) {
            placed[i] = Box(x, y, widths[i] * scale, h)
            x += widths[i] * scale
        }
        placed.forEach { boxes.add(it!!) }
        return Placed(contentWidth, contentHeight, boxes)
    }

    /** The scale a page gets in infinite scroll: fit to window, or the screen's width. */
    fun scrollScale(width: Int, height: Int, fit: PageFit, viewWidth: Float, viewHeight: Float): Float {
        val w = width.coerceAtLeast(1).toFloat()
        val h = height.coerceAtLeast(1).toFloat()
        return when (fit) {
            PageFit.Window, PageFit.Height -> minOf(viewWidth / w, viewHeight / h)
            PageFit.Width -> viewWidth / w
            PageFit.Original -> minOf(1f, viewWidth / w)
        }
    }
}
