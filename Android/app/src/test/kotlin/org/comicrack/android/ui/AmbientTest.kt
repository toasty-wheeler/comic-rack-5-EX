// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class AmbientTest {
    private val red = 0xFFFF0000.toInt()
    private val blue = 0xFF0000FF.toInt()
    private val green = 0xFF00FF00.toInt()

    private fun r(c: Int) = c shr 16 and 0xFF
    private fun g(c: Int) = c shr 8 and 0xFF
    private fun b(c: Int) = c and 0xFF

    /** A 20x30 page: top half red, bottom half blue, with a green stripe down its left edge. */
    private fun page(): ColorGrid {
        val argb = IntArray(20 * 30) { i ->
            val x = i % 20
            val y = i / 20
            when {
                x < 3 -> green
                y < 15 -> red
                else -> blue
            }
        }
        return ColorGrid(20, 30, argb)
    }

    @Test
    fun theGlowTakesTheColourOfTheNearestEdge() {
        // a page in the middle of a tall screen, with bars above and below and a strip at each side
        val box = Box(40f, 200f, 320f, 480f)
        val glow = Ambient.glow(listOf(page()), listOf(box), 400f, 880f, columns = 40)
        val above = glow[30, 4]
        val below = glow[30, glow.height - 5]
        val left = glow[0, glow.height / 2]
        assertTrue("above ${Integer.toHexString(above)}", r(above) > 2 * b(above) && r(above) > 60)
        assertTrue("below ${Integer.toHexString(below)}", b(below) > 2 * r(below) && b(below) > 60)
        assertTrue("left ${Integer.toHexString(left)}", g(left) > 2 * r(left) && g(left) > 2 * b(left))
    }

    @Test
    fun itFadesAwayFromThePage() {
        val box = Box(40f, 200f, 320f, 480f)
        val glow = Ambient.glow(listOf(page()), listOf(box), 400f, 880f, columns = 40)
        val near = glow[30, 18] // just above the page
        val far = glow[30, 1] // at the top of the screen
        assertTrue("near ${r(near)} far ${r(far)}", r(near) > r(far))
    }

    @Test
    fun twoPagesEachLightTheirOwnSide() {
        val redPage = ColorGrid(4, 6, IntArray(24) { red })
        val bluePage = ColorGrid(4, 6, IntArray(24) { blue })
        val boxes = listOf(Box(0f, 300f, 200f, 300f), Box(200f, 300f, 200f, 300f))
        val glow = Ambient.glow(listOf(redPage, bluePage), boxes, 400f, 900f, columns = 20)
        val leftTop = glow[3, 3]
        val rightTop = glow[16, 3]
        assertTrue(r(leftTop) > b(leftTop))
        assertTrue(b(rightTop) > r(rightTop))
    }

    @Test
    fun noPagesIsBlack() {
        val glow = Ambient.glow(emptyList(), emptyList(), 400f, 800f, columns = 10)
        assertEquals(20, glow.height)
        assertTrue(glow.argb.all { it == 0xFF000000.toInt() })
    }
}
