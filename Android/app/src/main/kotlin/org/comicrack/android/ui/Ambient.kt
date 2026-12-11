// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import kotlin.math.exp
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.roundToInt

/** A small picture as ARGB pixels, row by row. */
class ColorGrid(val width: Int, val height: Int, val argb: IntArray) {
    init {
        require(width > 0 && height > 0 && argb.size == width * height)
    }

    operator fun get(x: Int, y: Int): Int = argb[y.coerceIn(0, height - 1) * width + x.coerceIn(0, width - 1)]
}

/**
 * The glow around the pages, like a monitor's ambilight: each spot outside the pages takes the
 * colour of the nearest stretch of page edge (averaged a little way into the page, as an LED zone
 * would see it) and fades with the distance from the page. Plain Kotlin, so it's tested without Android.
 */
object Ambient {
    /**
     * pages: each page shrunk to a few dozen pixels across; boxes: where they are on a screen of
     * viewWidth x viewHeight. Returns a grid [columns] wide covering the whole screen.
     */
    fun glow(pages: List<ColorGrid>, boxes: List<Box>, viewWidth: Float, viewHeight: Float, columns: Int = 36): ColorGrid {
        val rows = max(1, (columns * viewHeight / viewWidth).roundToInt())
        val out = IntArray(columns * rows)
        if (pages.isEmpty() || pages.size != boxes.size || viewWidth <= 0f || viewHeight <= 0f) return ColorGrid(columns, rows, out.also { it.fill(BLACK) })
        val edges = pages.map { blur(it, 1) }
        val cellW = viewWidth / columns
        val cellH = viewHeight / rows
        // how far the light carries: about a third of the screen's long side
        val reach = max(viewWidth, viewHeight) * 0.3f
        for (row in 0 until rows) {
            val cy = (row + 0.5f) * cellH
            for (col in 0 until columns) {
                val cx = (col + 0.5f) * cellW
                // the nearest page, and the nearest point on its edge
                var best = 0
                var bestDistance = Float.MAX_VALUE
                for (i in boxes.indices) {
                    val b = boxes[i]
                    val dx = max(max(b.left - cx, 0f), cx - b.right)
                    val dy = max(max(b.top - cy, 0f), cy - b.bottom)
                    val d = hypot(dx, dy)
                    if (d < bestDistance) {
                        bestDistance = d
                        best = i
                    }
                }
                val b = boxes[best]
                val grid = edges[best]
                val u = ((cx.coerceIn(b.left, b.right) - b.left) / b.width.coerceAtLeast(1f) * grid.width).toInt()
                val v = ((cy.coerceIn(b.top, b.bottom) - b.top) / b.height.coerceAtLeast(1f) * grid.height).toInt()
                val light = 0.12f + 0.78f * exp(-bestDistance / reach)
                out[row * columns + col] = scale(grid[u, v], light)
            }
        }
        // soften the steps between zones
        return blur(blur(ColorGrid(columns, rows, out), 1), 1)
    }

    private const val BLACK = 0xFF000000.toInt()

    private fun scale(argb: Int, k: Float): Int {
        val r = ((argb shr 16 and 0xFF) * k).toInt().coerceIn(0, 255)
        val g = ((argb shr 8 and 0xFF) * k).toInt().coerceIn(0, 255)
        val b = ((argb and 0xFF) * k).toInt().coerceIn(0, 255)
        return BLACK or (r shl 16) or (g shl 8) or b
    }

    /** A box blur, edges repeated. */
    fun blur(grid: ColorGrid, radius: Int): ColorGrid {
        val out = IntArray(grid.argb.size)
        for (y in 0 until grid.height) for (x in 0 until grid.width) {
            var r = 0
            var g = 0
            var b = 0
            var n = 0
            for (dy in -radius..radius) for (dx in -radius..radius) {
                val c = grid[x + dx, y + dy]
                r += c shr 16 and 0xFF
                g += c shr 8 and 0xFF
                b += c and 0xFF
                n++
            }
            out[y * grid.width + x] = BLACK or ((r / n) shl 16) or ((g / n) shl 8) or (b / n)
        }
        return ColorGrid(grid.width, grid.height, out)
    }
}
