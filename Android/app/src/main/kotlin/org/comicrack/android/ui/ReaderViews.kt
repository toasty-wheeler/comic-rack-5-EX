// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.graphics.Bitmap
import androidx.compose.animation.core.tween
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.animateScrollBy
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.rememberTransformableState
import androidx.compose.foundation.gestures.transformable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.PagerState
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.snapshots.SnapshotStateMap
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.zIndex
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.comicrack.android.Images
import org.comicrack.sync.ComicArchive
import kotlin.math.abs
import kotlin.math.roundToInt

/** The pages of a book, read on any thread. */
interface PageSource {
    val pageCount: Int
    fun read(index: Int): ByteArray
}

fun ComicArchive.asPageSource(): PageSource = object : PageSource {
    override val pageCount get() = this@asPageSource.pageCount
    override fun read(index: Int) = synchronized(this@asPageSource) { readPage(index) }
}

/** A request to show a page (from the slider); a new serial repeats the same page. */
data class Jump(val page: Int, val serial: Int)

/** Page sizes, found as pages are read; complete once every page has been looked at. */
@Stable
class PageSizes {
    val sizes: SnapshotStateMap<Int, Pair<Int, Int>> = androidx.compose.runtime.mutableStateMapOf()
    var complete by mutableStateOf(false)

    fun isWide(page: Int) = sizes[page]?.let { it.first > it.second } == true

    /** Reads the size of every page not known yet. */
    suspend fun scan(source: PageSource) {
        withContext(Dispatchers.IO) {
            for (i in 0 until source.pageCount) {
                if (sizes.containsKey(i)) continue
                val size = runCatching { Images.size(source.read(i)) }.getOrNull() ?: continue
                withContext(Dispatchers.Main) { sizes[i] = size }
            }
        }
        complete = true
    }
}

/** Taps in the outer thirds go forwards or back (mirrored for right to left); the middle shows the controls. */
private enum class TapZone { Back, Middle, Forward }

private fun zone(x: Float, width: Float, rightToLeft: Boolean): TapZone {
    val third = width / 3
    val left = x < third
    val right = x > width - third
    return when {
        !left && !right -> TapZone.Middle
        left != rightToLeft -> TapZone.Back
        else -> TapZone.Forward
    }
}

/**
 * Single and two-page reading: one pager position per spread, turned by swiping or tapping,
 * with a slide, no animation, or a page curl.
 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun PagedReader(
    source: PageSource,
    mode: ReadingMode,
    twoPages: Boolean,
    rightToLeft: Boolean,
    sizes: PageSizes,
    page: Int,
    jump: Jump,
    onPage: (Int) -> Unit,
    onToggleControls: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val spreads = remember(source.pageCount, twoPages, sizes.complete) {
        Spreads.build(source.pageCount, twoPages) { sizes.isWide(it) }
    }
    val currentPage by rememberUpdatedState(page)
    val pager = rememberPagerState(initialPage = Spreads.indexOf(spreads, page)) { spreads.size }
    val scope = rememberCoroutineScope()
    // the curl lifts the corner nearest to where the finger went down
    val touchFromBottom = remember { floatArrayOf(1f) }

    // keep the same page when the spreads change (the page sizes became known, or the layout changed)
    LaunchedEffect(spreads) {
        val target = Spreads.indexOf(spreads, currentPage)
        if (pager.currentPage != target) pager.scrollToPage(target)
        snapshotFlow { pager.settledPage }.collect { index ->
            // the page stays the one asked for while it's in view, so it's still found
            // when the pages pair up differently
            val shown = spreads.getOrNull(index) ?: return@collect
            if (currentPage !in shown) onPage(shown.first())
        }
    }
    LaunchedEffect(jump) {
        val target = Spreads.indexOf(spreads, jump.page)
        if (pager.currentPage != target) pager.scrollToPage(target)
    }

    fun turn(forward: Boolean) {
        val target = pager.currentPage + if (forward) 1 else -1
        if (target !in 0 until spreads.size) return
        scope.launch {
            when (mode.turn) {
                PageTurn.None -> pager.scrollToPage(target)
                PageTurn.Curl -> pager.animateScrollToPage(target, animationSpec = tween(550))
                PageTurn.Slide -> pager.animateScrollToPage(target)
            }
        }
    }

    HorizontalPager(
        state = pager,
        reverseLayout = rightToLeft,
        beyondViewportPageCount = 1,
        modifier = modifier
            .fillMaxSize()
            .pointerInput(Unit) {
                awaitEachGesture {
                    val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                    touchFromBottom[0] = if (down.position.y > size.height / 2f) 1f else 0f
                }
            },
    ) { index ->
        val turnModifier = when (mode.turn) {
            PageTurn.Slide -> Modifier
            PageTurn.None -> Modifier.graphicsLayer {
                // the pages stay put while swiping; the new one shows halfway through the swipe
                val off = pager.offsetOf(index)
                translationX = pinned(off, size.width, rightToLeft)
                alpha = if (abs(off) < 0.5f || off == 0.5f) 1f else 0f
            }
            PageTurn.Curl -> {
                // the page being turned (or turned back) lies on top of the one under it
                val turning by remember(index) { derivedStateOf { pager.offsetOf(index) < 0f } }
                Modifier
                    .zIndex(if (turning) 1f else 0f)
                    .graphicsLayer {
                        val off = pager.offsetOf(index)
                        translationX = pinned(off, size.width, rightToLeft)
                        alpha = if (off > -1f && off < 1f) 1f else 0f
                    }
                    .pageCurl(
                        progress = { (-pager.offsetOf(index)).coerceIn(0f, 1f) },
                        fromBottom = { touchFromBottom[0] > 0.5f },
                        fromLeft = rightToLeft,
                    )
            }
        }
        SpreadView(
            source = source,
            pages = spreads[index],
            fit = mode.fit,
            rightToLeft = rightToLeft,
            sizes = sizes,
            onTurn = ::turn,
            onToggleControls = onToggleControls,
            modifier = turnModifier,
        )
    }
}

private fun PagerState.offsetOf(index: Int): Float = (index - currentPage) - currentPageOffsetFraction

/** Moves a pager page back to where it would lie if it weren't sliding. */
private fun pinned(offset: Float, width: Float, rightToLeft: Boolean) = if (rightToLeft) offset * width else -offset * width

/**
 * One or two pages side by side, sized by the fit mode. Pages larger than the screen scroll,
 * and a forward tap scrolls on through the page before turning it, so fit width reads top to bottom.
 */
@Composable
fun SpreadView(
    source: PageSource,
    pages: List<Int>,
    fit: PageFit,
    rightToLeft: Boolean,
    sizes: PageSizes,
    onTurn: (Boolean) -> Unit,
    onToggleControls: () -> Unit,
    modifier: Modifier = Modifier,
) {
    BoxWithConstraints(modifier.fillMaxSize().background(Color.Black), contentAlignment = Alignment.Center) {
        val density = LocalDensity.current
        val viewWidth = with(density) { maxWidth.toPx() }
        val viewHeight = with(density) { maxHeight.toPx() }
        var bitmaps by remember(pages) { mutableStateOf<List<Bitmap?>?>(null) }
        LaunchedEffect(pages, fit, viewWidth, viewHeight) {
            val loaded = withContext(Dispatchers.IO) {
                val bytes = pages.map { runCatching { source.read(it) }.getOrNull() }
                val natural = bytes.map { b -> b?.let { Images.size(it) } ?: (viewWidth.toInt() to viewHeight.toInt()) }
                withContext(Dispatchers.Main) { pages.forEachIndexed { i, p -> if (bytes[i] != null) sizes.sizes[p] = natural[i] } }
                val placed = SpreadLayout.place(natural, fit, viewWidth, viewHeight, rightToLeft)
                bytes.mapIndexed { i, b ->
                    // zoomed pages stay sharp up to twice their size on screen
                    b?.let { runCatching { Images.decode(it, (placed.pages[i].width * 2).toInt(), (placed.pages[i].height * 2).toInt()) }.getOrNull() }
                }
            }
            bitmaps = loaded
        }
        val images = bitmaps
        if (images == null) {
            CircularProgressIndicator()
            return@BoxWithConstraints
        }
        val placed = remember(images, fit, viewWidth, viewHeight) {
            SpreadLayout.place(images.map { b -> b?.let { it.width to it.height } ?: (viewWidth.toInt() to viewHeight.toInt()) }, fit, viewWidth, viewHeight, rightToLeft)
        }
        val vertical = rememberScrollState()
        val horizontal = rememberScrollState()
        // manga starts at the right of a wide spread
        LaunchedEffect(placed) { if (rightToLeft) horizontal.scrollTo(horizontal.maxValue) }
        val scope = rememberCoroutineScope()
        var scale by remember(pages) { mutableFloatStateOf(1f) }
        var offsetX by remember(pages) { mutableFloatStateOf(0f) }
        var offsetY by remember(pages) { mutableFloatStateOf(0f) }
        val transform = rememberTransformableState { zoom, pan, _ ->
            scale = (scale * zoom).coerceIn(1f, 5f)
            if (scale == 1f) {
                offsetX = 0f
                offsetY = 0f
            } else {
                val maxX = viewWidth * (scale - 1) / 2
                val maxY = viewHeight * (scale - 1) / 2
                offsetX = (offsetX + pan.x).coerceIn(-maxX, maxX)
                offsetY = (offsetY + pan.y).coerceIn(-maxY, maxY)
            }
        }

        fun step(forward: Boolean) {
            val down = viewHeight * 0.85f
            val across = viewWidth * 0.85f
            // across in reading order: to the right, or to the left for manga
            val acrossDir = if (rightToLeft) -1f else 1f
            val canDown = vertical.value < vertical.maxValue
            val canUp = vertical.value > 0
            val canOn = if (rightToLeft) horizontal.value > 0 else horizontal.value < horizontal.maxValue
            val canBack = if (rightToLeft) horizontal.value < horizontal.maxValue else horizontal.value > 0
            scope.launch {
                when {
                    scale > 1f -> onTurn(forward)
                    forward && canDown -> vertical.animateScrollBy(down)
                    forward && canOn -> {
                        launch { vertical.animateScrollTo(0) }
                        horizontal.animateScrollBy(across * acrossDir)
                    }
                    !forward && canUp -> vertical.animateScrollBy(-down)
                    !forward && canBack -> {
                        launch { vertical.animateScrollTo(vertical.maxValue) }
                        horizontal.animateScrollBy(-across * acrossDir)
                    }
                    else -> onTurn(forward)
                }
            }
        }

        Box(
            Modifier
                .fillMaxSize()
                .pointerInput(pages, rightToLeft) {
                    detectTapGestures(
                        onDoubleTap = {
                            if (scale > 1f) {
                                scale = 1f; offsetX = 0f; offsetY = 0f
                            } else {
                                scale = 2.5f
                            }
                        },
                        onTap = {
                            when (zone(it.x, size.width.toFloat(), rightToLeft)) {
                                TapZone.Middle -> onToggleControls()
                                TapZone.Forward -> step(true)
                                TapZone.Back -> step(false)
                            }
                        },
                    )
                }
                // only take over drags while zoomed in, so swiping still turns pages
                .transformable(transform, canPan = { scale > 1f })
                .graphicsLayer {
                    scaleX = scale
                    scaleY = scale
                    translationX = offsetX
                    translationY = offsetY
                }
                .verticalScroll(vertical, enabled = scale == 1f)
                // only when the pages are wider than the screen: a horizontal scroll inside a
                // right-to-left pager takes its swipes even when it has nothing to scroll
                .then(if (placed.contentWidth > viewWidth + 1f) Modifier.horizontalScroll(horizontal, enabled = scale == 1f) else Modifier),
        ) {
            Box(Modifier.size(with(density) { placed.contentWidth.toDp() }, with(density) { placed.contentHeight.toDp() })) {
                placed.pages.forEachIndexed { i, box ->
                    val bitmap = images[i] ?: return@forEachIndexed
                    Image(
                        bitmap = bitmap.asImageBitmap(),
                        contentDescription = "Page ${pages[i] + 1}",
                        contentScale = ContentScale.FillBounds,
                        modifier = Modifier
                            .offset { IntOffset(box.left.roundToInt(), box.top.roundToInt()) }
                            .size(with(density) { box.width.toDp() }, with(density) { box.height.toDp() }),
                    )
                }
            }
        }
    }
}

/** Infinite scroll: every page one under the other, like a webtoon. */
@Composable
fun ScrollReader(
    source: PageSource,
    fit: PageFit,
    rightToLeft: Boolean,
    sizes: PageSizes,
    page: Int,
    jump: Jump,
    onPage: (Int) -> Unit,
    onToggleControls: () -> Unit,
    modifier: Modifier = Modifier,
    list: LazyListState = rememberLazyListState(initialFirstVisibleItemIndex = page),
) {
    BoxWithConstraints(modifier.fillMaxSize().background(Color.Black)) {
        val density = LocalDensity.current
        val viewWidth = with(density) { maxWidth.toPx() }
        val viewHeight = with(density) { maxHeight.toPx() }
        val scope = rememberCoroutineScope()
        LaunchedEffect(jump) {
            if (list.firstVisibleItemIndex != jump.page) list.scrollToItem(jump.page)
        }
        LaunchedEffect(list) {
            // the page across the middle of the screen
            snapshotFlow {
                val info = list.layoutInfo
                val middle = (info.viewportStartOffset + info.viewportEndOffset) / 2
                info.visibleItemsInfo.firstOrNull { it.offset + it.size > middle }?.index ?: list.firstVisibleItemIndex
            }.distinctUntilChanged().collect(onPage)
        }
        LazyColumn(
            state = list,
            horizontalAlignment = Alignment.CenterHorizontally,
            modifier = Modifier
                .fillMaxSize()
                .pointerInput(rightToLeft) {
                    detectTapGestures { tap ->
                        when (zone(tap.x, size.width.toFloat(), rightToLeft)) {
                            TapZone.Middle -> onToggleControls()
                            TapZone.Forward -> scope.launch { list.animateScrollBy(viewHeight * 0.85f) }
                            TapZone.Back -> scope.launch { list.animateScrollBy(-viewHeight * 0.85f) }
                        }
                    }
                },
        ) {
            items(source.pageCount) { index ->
                ScrollPage(source, index, fit, viewWidth, viewHeight, sizes)
            }
        }
    }
}

@Composable
private fun ScrollPage(source: PageSource, index: Int, fit: PageFit, viewWidth: Float, viewHeight: Float, sizes: PageSizes) {
    val density = LocalDensity.current
    val known = sizes.sizes[index]
    var bitmap by remember(index) { mutableStateOf<Bitmap?>(null) }
    LaunchedEffect(index, fit, viewWidth) {
        bitmap = withContext(Dispatchers.IO) {
            runCatching {
                val bytes = source.read(index)
                val (w, h) = Images.size(bytes) ?: return@runCatching null
                withContext(Dispatchers.Main) { sizes.sizes[index] = w to h }
                val scale = SpreadLayout.scrollScale(w, h, fit, viewWidth, viewHeight)
                // a little sharper than the screen, without holding many large bitmaps
                Images.decode(bytes, (w * scale * 1.5f).toInt(), (h * scale * 1.5f).toInt())
            }.getOrNull()
        }
    }
    if (known == null) {
        // until its size is known, a page takes a screen
        Box(Modifier.fillMaxWidth().height(with(density) { viewHeight.toDp() }), contentAlignment = Alignment.Center) {
            CircularProgressIndicator()
        }
        return
    }
    val scale = SpreadLayout.scrollScale(known.first, known.second, fit, viewWidth, viewHeight)
    val width = with(density) { (known.first * scale).toDp() }
    val height = with(density) { (known.second * scale).toDp() }
    val image = bitmap
    if (image == null) {
        Box(Modifier.size(width, height), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
    } else {
        Image(
            bitmap = image.asImageBitmap(),
            contentDescription = "Page ${index + 1}",
            contentScale = ContentScale.FillBounds,
            modifier = Modifier.size(width, height),
        )
    }
}
