// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.withTransform
import kotlin.math.PI
import kotlin.math.atan2
import kotlin.math.hypot
import kotlin.math.min
import kotlin.math.sin

data class Pt(val x: Float, val y: Float)

/**
 * A page being turned by one corner: the page is folded along a line, the part past the fold
 * (the flap) lies mirrored over the rest of the page, and the next page shows where the flap was.
 *
 * kept: the part of the page still lying flat. flap: the part being lifted, before mirroring.
 * fold: a point on the fold line and the line's angle in degrees; corner: the lifted corner.
 */
class Curl(val kept: List<Pt>, val flap: List<Pt>, val fold: Pt, val foldAngle: Float, val corner: Pt, val tip: Pt)

object CurlGeometry {
    /**
     * progress: 0 = flat, 1 = turned over. The corner is the bottom or top one on the outer edge:
     * the right edge, or the left one for books read right to left.
     */
    fun compute(width: Float, height: Float, progress: Float, fromBottom: Boolean, fromLeft: Boolean): Curl? {
        val p = progress.coerceIn(0f, 1f)
        if (p <= 0f || width <= 0f || height <= 0f) return null
        val cy = if (fromBottom) height else 0f
        val corner = Pt(width, cy)
        // where the corner is carried to: across the page, lifted a little towards the middle
        val lift = (if (fromBottom) -1f else 1f) * height * 0.12f * sin(PI.toFloat() * p)
        val tip = Pt(width - 2f * width * p, cy + lift)
        // the fold is halfway between the corner and where it lands, at right angles to it
        val nx = tip.x - corner.x
        val ny = tip.y - corner.y
        val mid = Pt((corner.x + tip.x) / 2f, (corner.y + tip.y) / 2f)
        val side = { q: Pt -> (q.x - mid.x) * nx + (q.y - mid.y) * ny }
        val rect = listOf(Pt(0f, 0f), Pt(width, 0f), Pt(width, height), Pt(0f, height))
        val kept = clip(rect) { side(it) }
        val flap = clip(rect) { -side(it) }
        val angle = (atan2(nx, -ny) * 180.0 / PI).toFloat()
        if (!fromLeft) return Curl(kept, flap, mid, angle, corner, tip)
        val m = { q: Pt -> Pt(width - q.x, q.y) }
        return Curl(kept.map(m), flap.map(m), m(mid), 180f - angle, m(corner), m(tip))
    }

    /** The part of a convex polygon where f >= 0 (Sutherland–Hodgman, one edge). */
    fun clip(polygon: List<Pt>, f: (Pt) -> Float): List<Pt> {
        val out = ArrayList<Pt>()
        for (i in polygon.indices) {
            val a = polygon[i]
            val b = polygon[(i + 1) % polygon.size]
            val fa = f(a)
            val fb = f(b)
            if (fa >= 0f) out.add(a)
            if ((fa >= 0f) != (fb >= 0f)) {
                val t = fa / (fa - fb)
                out.add(Pt(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t))
            }
        }
        return out
    }

    fun area(polygon: List<Pt>): Float {
        var sum = 0f
        for (i in polygon.indices) {
            val a = polygon[i]
            val b = polygon[(i + 1) % polygon.size]
            sum += a.x * b.y - b.x * a.y
        }
        return kotlin.math.abs(sum) / 2f
    }

    /** The point mirrored across the fold line. */
    fun reflect(q: Pt, curl: Curl): Pt {
        val rad = curl.foldAngle * PI.toFloat() / 180f
        val dx = kotlin.math.cos(rad)
        val dy = sin(rad)
        val vx = q.x - curl.fold.x
        val vy = q.y - curl.fold.y
        val along = vx * dx + vy * dy
        return Pt(curl.fold.x + 2 * along * dx - vx, curl.fold.y + 2 * along * dy - vy)
    }
}

private fun List<Pt>.toPath(at: Offset) = Path().apply {
    forEachIndexed { i, q -> if (i == 0) moveTo(q.x + at.x, q.y + at.y) else lineTo(q.x + at.x, q.y + at.y) }
    close()
}

/**
 * Draws the content as a page being turned. Only [area] (the page, not the screen around it)
 * curls; the content outside it isn't drawn while turning. progress, fromBottom and area are read
 * while drawing, so they may change every frame without recomposing.
 */
fun Modifier.pageCurl(progress: () -> Float, fromBottom: () -> Boolean, fromLeft: Boolean, area: () -> Rect? = { null }): Modifier = drawWithContent {
    val rect = area() ?: Rect(Offset.Zero, size)
    val curl = CurlGeometry.compute(rect.width, rect.height, progress(), fromBottom(), fromLeft)
    if (curl == null) {
        drawContent()
        return@drawWithContent
    }
    val at = rect.topLeft
    val fold = Offset(curl.fold.x + at.x, curl.fold.y + at.y)
    // unit vector from the fold towards the lifted corner
    val cx = curl.corner.x - curl.tip.x
    val cy = curl.corner.y - curl.tip.y
    val len = hypot(cx, cy).coerceAtLeast(1f)
    val toCorner = Offset(cx / len, cy / len)
    val shade = min(rect.width, rect.height) * 0.08f

    if (curl.kept.size >= 3) {
        clipPath(curl.kept.toPath(at)) {
            this@drawWithContent.drawContent()
            // the flap's shadow on the page under it
            drawRect(Brush.linearGradient(listOf(Color.Transparent, Color(0x55000000)), start = fold - toCorner * shade * 2f, end = fold))
        }
    }
    if (curl.flap.size >= 3) {
        val flap = curl.flap.toPath(at)
        // the next page darkens towards the fold
        clipPath(flap) {
            drawRect(Brush.linearGradient(listOf(Color(0x66000000), Color.Transparent), start = fold, end = fold + toCorner * shade))
        }
        // the back of the flap: the page seen through the paper, mirrored across the fold
        withTransform({
            rotate(curl.foldAngle, fold)
            scale(1f, -1f, fold)
            rotate(-curl.foldAngle, fold)
        }) {
            clipPath(flap) {
                this@drawWithContent.drawContent()
                drawRect(Color(0xD9F4F1EA))
                drawRect(Brush.linearGradient(listOf(Color(0x40000000), Color.Transparent, Color(0x14000000)), start = fold, end = fold + toCorner * len / 2f))
            }
        }
    }
}
