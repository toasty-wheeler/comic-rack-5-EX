// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs

class ReadingModesTest {
    @Test
    fun singlePagesAreOneEach() {
        assertEquals(listOf(listOf(0), listOf(1), listOf(2)), Spreads.build(3, twoPages = false) { false })
    }

    @Test
    fun twoPagesKeepTheCoverAloneAndPairTheRest() {
        assertEquals(listOf(listOf(0), listOf(1, 2), listOf(3, 4), listOf(5)), Spreads.build(6, twoPages = true) { false })
    }

    @Test
    fun widePagesAreAlone() {
        // page 3 is a double-page spread: 1 and 2 pair, 3 alone, 4 and 5 pair
        assertEquals(listOf(listOf(0), listOf(1, 2), listOf(3), listOf(4, 5)), Spreads.build(6, twoPages = true) { it == 3 })
        // page 2 wide: 1 can't pair with it
        assertEquals(listOf(listOf(0), listOf(1), listOf(2), listOf(3, 4)), Spreads.build(5, twoPages = true) { it == 2 })
    }

    @Test
    fun aPageIsFoundInItsSpread() {
        val spreads = Spreads.build(6, twoPages = true) { false }
        assertEquals(0, Spreads.indexOf(spreads, 0))
        assertEquals(1, Spreads.indexOf(spreads, 2))
        assertEquals(3, Spreads.indexOf(spreads, 5))
        assertEquals(0, Spreads.indexOf(spreads, 99))
    }

    @Test
    fun fitToWindowFitsBothWays() {
        val placed = SpreadLayout.place(listOf(1000 to 1500), PageFit.Window, 1080f, 2400f, rightToLeft = false)
        val page = placed.pages.single()
        assertEquals(1080f, page.width, 0.5f)
        assertEquals(1620f, page.height, 0.5f)
        assertEquals(1080f, placed.contentWidth, 0.5f)
        assertEquals(2400f, placed.contentHeight, 0.5f)
        assertEquals(390f, page.top, 0.5f)
    }

    @Test
    fun fitWidthScrollsDown() {
        val placed = SpreadLayout.place(listOf(800 to 3000), PageFit.Width, 1080f, 2400f, rightToLeft = false)
        assertEquals(1080f, placed.pages.single().width, 0.5f)
        assertEquals(4050f, placed.contentHeight, 0.5f)
    }

    @Test
    fun fitHeightScrollsAcross() {
        val placed = SpreadLayout.place(listOf(3000 to 1500), PageFit.Height, 1080f, 2400f, rightToLeft = false)
        assertEquals(4800f, placed.contentWidth, 0.5f)
        assertEquals(2400f, placed.pages.single().height, 0.5f)
    }

    @Test
    fun originalSizeIsUnscaled() {
        val placed = SpreadLayout.place(listOf(500 to 700), PageFit.Original, 1080f, 2400f, rightToLeft = false)
        assertEquals(500f, placed.pages.single().width, 0.5f)
        assertEquals(290f, placed.pages.single().left, 0.5f)
    }

    @Test
    fun twoPagesGoSideBySideAtOneHeight() {
        // the second page is smaller: it's scaled to the first one's height
        val placed = SpreadLayout.place(listOf(1000 to 1500, 500 to 750), PageFit.Window, 2000f, 1500f, rightToLeft = false)
        val (left, right) = placed.pages
        assertEquals(left.height, right.height, 0.5f)
        assertEquals(1000f, left.width, 0.5f)
        assertEquals(left.right, right.left, 0.5f)
    }

    @Test
    fun mangaPutsTheFirstPageOnTheRight() {
        val placed = SpreadLayout.place(listOf(1000 to 1500, 1000 to 1500), PageFit.Window, 2000f, 1500f, rightToLeft = true)
        val (first, second) = placed.pages
        assertTrue(first.left > second.left)
        assertEquals(second.right, first.left, 0.5f)
    }

    @Test
    fun infiniteScrollFitsWidth() {
        assertEquals(1.08f, SpreadLayout.scrollScale(1000, 1500, PageFit.Width, 1080f, 2400f), 0.001f)
        assertEquals(0.5f, SpreadLayout.scrollScale(800, 4800, PageFit.Window, 1080f, 2400f), 0.001f)
        assertEquals(1f, SpreadLayout.scrollScale(800, 1200, PageFit.Original, 1080f, 2400f), 0.001f)
    }

    @Test
    fun aFlatPageHasNoCurl() {
        assertNull(CurlGeometry.compute(1000f, 1500f, 0f, fromBottom = true, fromLeft = false))
    }

    @Test
    fun theCurlSplitsThePage() {
        for (p in listOf(0.1f, 0.3f, 0.5f, 0.8f, 0.95f)) {
            for (bottom in listOf(true, false)) {
                val curl = CurlGeometry.compute(1000f, 1500f, p, bottom, fromLeft = false)!!
                val total = CurlGeometry.area(curl.kept) + CurlGeometry.area(curl.flap)
                assertEquals("area at $p", 1_500_000f, total, 10f)
                // the lifted corner lands on the tip
                val landed = CurlGeometry.reflect(curl.corner, curl)
                assertEquals(curl.tip.x, landed.x, 0.5f)
                assertEquals(curl.tip.y, landed.y, 0.5f)
                // the opposite edge stays flat
                val inner = Pt(0f, if (bottom) 0f else 1500f)
                assertTrue("$p $bottom", curl.kept.any { abs(it.x - inner.x) < 0.5f && abs(it.y - inner.y) < 0.5f })
            }
        }
    }

    @Test
    fun theCurlGrowsAsThePageTurns() {
        val flaps = listOf(0.1f, 0.4f, 0.7f, 0.99f).map { CurlGeometry.area(CurlGeometry.compute(1000f, 1500f, it, true, false)!!.flap) }
        assertEquals(flaps.sorted(), flaps)
        // turned over completely, nothing of the page is left lying flat
        assertTrue(CurlGeometry.area(CurlGeometry.compute(1000f, 1500f, 1f, true, false)!!.kept) < 1f)
    }

    @Test
    fun mangaCurlsFromTheLeft() {
        val ltr = CurlGeometry.compute(1000f, 1500f, 0.4f, fromBottom = true, fromLeft = false)!!
        val rtl = CurlGeometry.compute(1000f, 1500f, 0.4f, fromBottom = true, fromLeft = true)!!
        assertEquals(0f, rtl.corner.x, 0.01f)
        assertEquals(1000f - ltr.tip.x, rtl.tip.x, 0.01f)
        assertEquals(CurlGeometry.area(ltr.flap), CurlGeometry.area(rtl.flap), 1f)
        val landed = CurlGeometry.reflect(rtl.corner, rtl)
        assertEquals(rtl.tip.x, landed.x, 0.5f)
        assertEquals(rtl.tip.y, landed.y, 0.5f)
    }
}
