// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.graphics.Bitmap
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.animateScrollBy
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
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
import androidx.compose.runtime.DisposableEffect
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
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.ClipOp
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.FilterQuality
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.zIndex
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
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

enum class TapAction { Back, Forward, Toggle, Zoom }

/**
 * Taps that forgive a finger that moves a little while it's down: up to 24dp counts as a tap,
 * even if the pager or a scroll already took the movement. Watches without consuming, so swipes,
 * scrolls and pinches work as before. The edges act at once; the middle waits a moment, as a
 * second tap there zooms.
 */
fun Modifier.readerTaps(rightToLeft: Boolean, onAction: (TapAction) -> Unit): Modifier = pointerInput(rightToLeft) {
    val slop = 24.dp.toPx()
    val doubleTap = minOf(viewConfiguration.doubleTapTimeoutMillis, 250L)
    coroutineScope {
        var pendingToggle: Job? = null
        var lastUp = 0L
        var lastPosition = Offset.Zero
        awaitEachGesture {
            val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
            var far = false
            var pinch = false
            var upTime = -1L
            while (true) {
                val event = awaitPointerEvent(PointerEventPass.Initial)
                if (event.changes.count { it.pressed } > 1) pinch = true
                val change = event.changes.firstOrNull { it.id == down.id } ?: break
                if ((change.position - down.position).getDistance() > slop) far = true
                if (!change.pressed) {
                    upTime = change.uptimeMillis
                    break
                }
            }
            if (upTime < 0 || far || pinch || upTime - down.uptimeMillis > 600) return@awaitEachGesture
            when (zone(down.position.x, size.width.toFloat(), rightToLeft)) {
                TapZone.Back -> onAction(TapAction.Back)
                TapZone.Forward -> onAction(TapAction.Forward)
                TapZone.Middle -> {
                    val second = pendingToggle?.isActive == true && down.uptimeMillis - lastUp <= doubleTap + 50 &&
                        (down.position - lastPosition).getDistance() < slop * 2
                    if (second) {
                        pendingToggle?.cancel()
                        pendingToggle = null
                        onAction(TapAction.Zoom)
                    } else {
                        lastUp = upTime
                        lastPosition = down.position
                        pendingToggle = launch {
                            delay(doubleTap)
                            onAction(TapAction.Toggle)
                        }
                    }
                }
            }
        }
    }
}

/** Sends taps to the spread on screen, which may first scroll through its page or zoom. */
class TapRouter {
    val handlers = HashMap<Int, (TapAction) -> Unit>()
}

/** The turning page: how far it's turned, and by which corner. */
class CurlSpec(val progress: () -> Float, val fromBottom: () -> Boolean, val fromLeft: Boolean)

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
    val router = remember { TapRouter() }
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
            }
            // on the pager, not the pages: pages move with a swipe, so a swipe would look like a tap to them
            .readerTaps(rightToLeft) { action ->
                if (action == TapAction.Toggle) {
                    onToggleControls()
                } else {
                    val handler = router.handlers[pager.currentPage]
                    when {
                        handler != null -> handler(action)
                        action == TapAction.Forward -> turn(true)
                        action == TapAction.Back -> turn(false)
                    }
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
            }
        }
        val curl = if (mode.turn != PageTurn.Curl) null else remember(index, rightToLeft) {
            CurlSpec(
                progress = { (-pager.offsetOf(index)).coerceIn(0f, 1f) },
                fromBottom = { touchFromBottom[0] > 0.5f },
                fromLeft = rightToLeft,
            )
        }
        SpreadView(
            source = source,
            pages = spreads[index],
            fit = mode.fit,
            ambilight = mode.ambilight,
            rightToLeft = rightToLeft,
            sizes = sizes,
            onTurn = ::turn,
            router = router,
            index = index,
            curl = curl,
            modifier = turnModifier,
        )
    }
}

private fun PagerState.offsetOf(index: Int): Float = (index - currentPage) - currentPageOffsetFraction

/** Moves a pager page back to where it would lie if it weren't sliding. */
private fun pinned(offset: Float, width: Float, rightToLeft: Boolean) = if (rightToLeft) offset * width else -offset * width

/**
 * The page shrunk to [width] pixels across by halving it again and again, so each pixel is the
 * average of its part of the page rather than one pixel picked from it.
 */
private fun shrink(bitmap: Bitmap, width: Int = 20): ColorGrid {
    var b = bitmap
    while (b.width / 2 >= width && b.height / 2 >= 2) b = Bitmap.createScaledBitmap(b, b.width / 2, b.height / 2, true)
    val height = (width * bitmap.height / bitmap.width.toFloat()).roundToInt().coerceAtLeast(1)
    val small = Bitmap.createScaledBitmap(b, width, height, true)
    val pixels = IntArray(width * height)
    small.getPixels(pixels, 0, width, 0, 0, width, height)
    return ColorGrid(width, height, pixels)
}

/** The ambilight for a whole screen: see [Ambient.glow]. Drawn stretched over the screen, smoothly. */
private fun ambientOf(bitmaps: List<Bitmap?>, boxes: List<Box>, viewWidth: Float, viewHeight: Float): ImageBitmap? {
    val pages = bitmaps.map { b -> b?.let { shrink(it) } ?: return null }
    val glow = Ambient.glow(pages, boxes, viewWidth, viewHeight)
    return Bitmap.createBitmap(glow.argb, glow.width, glow.height, Bitmap.Config.ARGB_8888).asImageBitmap()
}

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
    modifier: Modifier = Modifier,
    ambilight: Boolean = true,
    router: TapRouter? = null,
    index: Int = 0,
    curl: CurlSpec? = null,
) {
    BoxWithConstraints(modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        val density = LocalDensity.current
        val viewWidth = with(density) { maxWidth.toPx() }
        val viewHeight = with(density) { maxHeight.toPx() }
        var bitmaps by remember(pages) { mutableStateOf<List<Bitmap?>?>(null) }
        var ambient by remember(pages) { mutableStateOf<ImageBitmap?>(null) }
        LaunchedEffect(pages, fit, viewWidth, viewHeight) {
            var where: List<Box> = emptyList()
            val loaded = withContext(Dispatchers.IO) {
                val bytes = pages.map { runCatching { source.read(it) }.getOrNull() }
                val natural = bytes.map { b -> b?.let { Images.size(it) } ?: (viewWidth.toInt() to viewHeight.toInt()) }
                withContext(Dispatchers.Main) { pages.forEachIndexed { i, p -> if (bytes[i] != null) sizes.sizes[p] = natural[i] } }
                val placed = SpreadLayout.place(natural, fit, viewWidth, viewHeight, rightToLeft)
                where = placed.pages
                bytes.mapIndexed { i, b ->
                    // zoomed pages stay sharp up to twice their size on screen
                    b?.let { runCatching { Images.decode(it, (placed.pages[i].width * 2).toInt(), (placed.pages[i].height * 2).toInt()) }.getOrNull() }
                }
            }
            ambient = withContext(Dispatchers.Default) { runCatching { ambientOf(loaded, where, viewWidth, viewHeight) }.getOrNull() }
            bitmaps = loaded
        }
        val images = bitmaps
        val placed = remember(images, fit, viewWidth, viewHeight) {
            images?.let { list ->
                SpreadLayout.place(list.map { b -> b?.let { it.width to it.height } ?: (viewWidth.toInt() to viewHeight.toInt()) }, fit, viewWidth, viewHeight, rightToLeft)
            }
        }
        val vertical = rememberScrollState()
        val horizontal = rememberScrollState()
        var scale by remember(pages) { mutableFloatStateOf(1f) }
        var offsetX by remember(pages) { mutableFloatStateOf(0f) }
        var offsetY by remember(pages) { mutableFloatStateOf(0f) }
        val scrollsAcross = placed != null && placed.contentWidth > viewWidth + 1f

        // where the pages are on screen, after scrolling and zooming: the part that curls
        fun pageArea(): Rect {
            val p = placed ?: return Rect(0f, 0f, viewWidth, viewHeight)
            if (p.pages.isEmpty()) return Rect(0f, 0f, viewWidth, viewHeight)
            val dx = if (scrollsAcross) horizontal.value.toFloat() else 0f
            val dy = vertical.value.toFloat()
            fun zx(x: Float) = (x - viewWidth / 2) * scale + viewWidth / 2 + offsetX
            fun zy(y: Float) = (y - viewHeight / 2) * scale + viewHeight / 2 + offsetY
            return Rect(
                zx(p.pages.minOf { it.left } - dx).coerceIn(0f, viewWidth),
                zy(p.pages.minOf { it.top } - dy).coerceIn(0f, viewHeight),
                zx(p.pages.maxOf { it.right } - dx).coerceIn(0f, viewWidth),
                zy(p.pages.maxOf { it.bottom } - dy).coerceIn(0f, viewHeight),
            )
        }

        // the background: black, or the ambilight. While the page curls, it fades to the next
        // page's background, and has a hole where the page was so the next page shows through.
        Canvas(Modifier.fillMaxSize()) {
            val progress = curl?.progress?.invoke() ?: 0f
            val alpha = 1f - progress
            fun paint() {
                drawRect(Color.Black, alpha = alpha)
                val glow = ambient
                if (ambilight && glow != null) {
                    drawImage(
                        glow,
                        dstSize = IntSize(size.width.roundToInt(), size.height.roundToInt()),
                        alpha = alpha,
                        filterQuality = FilterQuality.Low,
                    )
                }
            }
            if (progress > 0f) {
                val hole = pageArea()
                clipRect(hole.left, hole.top, hole.right, hole.bottom, ClipOp.Difference) { paint() }
            } else {
                paint()
            }
        }

        if (images == null || placed == null) {
            CircularProgressIndicator()
            return@BoxWithConstraints
        }
        // manga starts at the right of a wide spread
        LaunchedEffect(placed) { if (rightToLeft) horizontal.scrollTo(horizontal.maxValue) }
        val scope = rememberCoroutineScope()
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
            val canOn = scrollsAcross && if (rightToLeft) horizontal.value > 0 else horizontal.value < horizontal.maxValue
            val canBack = scrollsAcross && if (rightToLeft) horizontal.value < horizontal.maxValue else horizontal.value > 0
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

        val handler by rememberUpdatedState<(TapAction) -> Unit> { action ->
            when (action) {
                TapAction.Forward -> step(true)
                TapAction.Back -> step(false)
                TapAction.Zoom -> if (scale > 1f) {
                    scale = 1f; offsetX = 0f; offsetY = 0f
                } else {
                    scale = 2.5f
                }
                TapAction.Toggle -> {}
            }
        }
        if (router != null) {
            DisposableEffect(router, index) {
                val h: (TapAction) -> Unit = { handler(it) }
                router.handlers[index] = h
                onDispose { if (router.handlers[index] === h) router.handlers.remove(index) }
            }
        }

        Box(
            Modifier
                .fillMaxSize()
                .then(if (curl != null) Modifier.pageCurl(curl.progress, curl.fromBottom, curl.fromLeft) { pageArea() } else Modifier)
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
                .then(if (scrollsAcross) Modifier.horizontalScroll(horizontal, enabled = scale == 1f) else Modifier),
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
                .readerTaps(rightToLeft) { action ->
                    when (action) {
                        TapAction.Toggle -> onToggleControls()
                        TapAction.Forward -> scope.launch { list.animateScrollBy(viewHeight * 0.85f) }
                        TapAction.Back -> scope.launch { list.animateScrollBy(-viewHeight * 0.85f) }
                        TapAction.Zoom -> {}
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
