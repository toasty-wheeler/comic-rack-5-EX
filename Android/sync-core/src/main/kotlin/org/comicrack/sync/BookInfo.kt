// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import org.w3c.dom.Document
import org.w3c.dom.Element
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.time.temporal.ChronoUnit
import javax.xml.transform.OutputKeys
import javax.xml.transform.TransformerFactory
import javax.xml.transform.dom.DOMSource
import javax.xml.transform.stream.StreamResult

/** One page's entry in the book information. */
data class PageInfo(val image: Int, val type: String?, val bookmark: String?)

/**
 * A book's information file (<book>.cbp.xml): ComicRack's ComicBook XML. Only the fields the
 * phone changes are touched; everything else is kept as the desktop wrote it.
 *
 * A change only reaches the desktop if the file says so: ComicInfoIsDirty is set and the matching
 * ExtraSyncInformation flag is turned on (ReadingStateChanged, InformationChanged, BookmarksChanged).
 */
class BookInfo private constructor(private val document: Document) {
    private val root: Element = document.documentElement

    val id: String get() = root.getAttribute("Id")
    val series: String get() = text("Series")
    val title: String get() = text("Title")
    val number: String get() = text("Number")
    val volume: String get() = text("Volume")
    val year: String get() = text("Year")
    val writer: String get() = text("Writer")
    val summary: String get() = text("Summary")
    val pageCount: Int get() = text("PageCount").toIntOrNull() ?: 0

    /** Right-to-left reading (ComicRack's Manga value YesAndRightToLeft). */
    val rightToLeft: Boolean get() = text("Manga") == "YesAndRightToLeft"

    val currentPage: Int get() = text("CurrentPage").toIntOrNull() ?: 0
    val lastPageRead: Int get() = text("LastPageRead").toIntOrNull() ?: 0
    val openedCount: Int get() = text("OpenCount").toIntOrNull() ?: 0
    val openedTime: LocalDateTime? get() = text("Opened").takeIf { it.isNotEmpty() }?.let {
        runCatching { LocalDateTime.parse(it.substringBefore('+').removeSuffix("Z")) }.getOrNull()
    }
    val rating: Float get() = text("Rating").toFloatOrNull() ?: 0f
    val review: String get() = text("Review")

    /** Where a book that didn't come from the sync was downloaded from. */
    val source: String get() = text("Source")

    val pages: List<PageInfo>
        get() {
            val container = child("Pages") ?: return emptyList()
            return container.childNodes.let { nodes ->
                (0 until nodes.length).mapNotNull { nodes.item(it) as? Element }
                    .filter { it.tagName == "Page" }
                    .map { PageInfo(it.getAttribute("Image").toIntOrNull() ?: 0, it.getAttribute("Type").ifEmpty { null }, it.getAttribute("Bookmark").ifEmpty { null }) }
            }
        }

    /** How the desktop shows the book: "Series #1 - Title", or whatever parts are set. */
    val caption: String
        get() {
            val main = buildString {
                append(series)
                if (volume.isNotEmpty()) append(" V").append(volume)
                if (number.isNotEmpty()) append(" #").append(number)
            }.trim()
            return when {
                main.isEmpty() -> title
                title.isEmpty() -> main
                else -> "$main - $title"
            }
        }

    /** Records that the book was opened now (call once each time the reader opens it). */
    fun markOpened(now: LocalDateTime = LocalDateTime.now()) {
        set("Opened", format(now))
        set("OpenCount", (openedCount + 1).toString())
        flag("ReadingStateChanged")
    }

    /** Records the page being read (0-based). LastPageRead only goes up. */
    fun setReadingPosition(page: Int, now: LocalDateTime = LocalDateTime.now()) {
        set("CurrentPage", page.toString())
        if (page > lastPageRead) set("LastPageRead", page.toString())
        set("Opened", format(now))
        flag("ReadingStateChanged")
    }

    fun setRating(value: Float) {
        set("Rating", formatNumber(value.coerceIn(0f, 5f)))
        flag("InformationChanged")
    }

    fun setReview(value: String) {
        set("Review", value)
        flag("InformationChanged")
    }

    fun setBookmark(pageIndex: Int, bookmark: String?) {
        val container = child("Pages") ?: document.createElement("Pages").also { root.appendChild(it) }
        val existing = container.childNodes.let { nodes ->
            (0 until nodes.length).mapNotNull { nodes.item(it) as? Element }.firstOrNull { it.tagName == "Page" && it.getAttribute("Image") == pageIndex.toString() }
        }
        val page = existing ?: document.createElement("Page").also {
            it.setAttribute("Image", pageIndex.toString())
            container.appendChild(it)
        }
        if (bookmark.isNullOrEmpty()) page.removeAttribute("Bookmark") else page.setAttribute("Bookmark", bookmark)
        flag("BookmarksChanged")
    }

    val isDirty: Boolean get() = text("ComicInfoIsDirty") == "true"

    fun toBytes(): ByteArray {
        val out = ByteArrayOutputStream()
        val transformer = TransformerFactory.newInstance().newTransformer()
        transformer.setOutputProperty(OutputKeys.ENCODING, "utf-8")
        transformer.setOutputProperty(OutputKeys.INDENT, "yes")
        transformer.transform(DOMSource(document), StreamResult(out))
        return out.toByteArray()
    }

    private fun flag(name: String) {
        set("ComicInfoIsDirty", "true")
        val extra = child("ExtraSyncInformation") ?: document.createElement("ExtraSyncInformation").also { root.appendChild(it) }
        val element = directChild(extra, name) ?: document.createElement(name).also { extra.appendChild(it) }
        element.textContent = "true"
    }

    private fun text(name: String): String = child(name)?.textContent?.trim() ?: ""

    private fun child(name: String): Element? = directChild(root, name)

    private fun set(name: String, value: String) {
        val element = child(name) ?: document.createElement(name).also {
            // keep the information block together, ahead of the sync flags
            val before = child("ComicInfoIsDirty") ?: child("ExtraSyncInformation")
            if (before != null) root.insertBefore(it, before) else root.appendChild(it)
        }
        element.textContent = value
    }

    companion object {
        private val DATE = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss")

        fun parse(bytes: ByteArray): BookInfo = BookInfo(SafeXml.parse(bytes))

        /** Information for a book that didn't come from the sync (downloaded or copied to the phone). */
        fun create(
            id: String,
            title: String,
            series: String = "",
            number: String = "",
            writer: String = "",
            summary: String = "",
            pageCount: Int = 0,
            source: String = "",
            rightToLeft: Boolean = false,
        ): BookInfo {
            val document = javax.xml.parsers.DocumentBuilderFactory.newInstance().newDocumentBuilder().newDocument()
            val root = document.createElement("ComicBook")
            root.setAttribute("Id", id)
            document.appendChild(root)
            fun add(name: String, value: String) {
                if (value.isEmpty()) return
                root.appendChild(document.createElement(name).also { it.textContent = value })
            }
            add("Series", series)
            add("Number", number)
            add("Title", title)
            add("Writer", writer)
            add("Summary", summary)
            if (rightToLeft) add("Manga", "YesAndRightToLeft")
            if (pageCount > 0) add("PageCount", pageCount.toString())
            add("Source", source)
            return BookInfo(document)
        }

        fun parse(input: InputStream): BookInfo = parse(input.readBytes())

        private fun format(time: LocalDateTime) = time.truncatedTo(ChronoUnit.SECONDS).format(DATE)

        private fun formatNumber(value: Float) =
            if (value == value.toInt().toFloat()) value.toInt().toString() else value.toString()

        private fun directChild(parent: Element, name: String): Element? {
            val nodes = parent.childNodes
            for (i in 0 until nodes.length) {
                val node = nodes.item(i)
                if (node is Element && node.tagName == name) return node
            }
            return null
        }
    }
}
