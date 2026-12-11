// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.opds

import org.comicrack.sync.SafeXml
import org.w3c.dom.Element
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URI
import java.net.URL
import java.net.URLEncoder
import java.util.Base64

/** A catalog the user added: its address and, if it needs one, a user name and password. */
data class OpdsCatalog(
    val id: String,
    val name: String,
    val url: String,
    val userName: String = "",
    val password: String = "",
)

data class OpdsLink(
    val rel: String,
    val href: String,
    val type: String,
    val title: String,
    val length: Long = 0,
    /** OPDS-PSE: the number of pages, and the page last read (from 0) if the server knows it. */
    val pageCount: Int = 0,
    val lastRead: Int = -1,
)

data class OpdsEntry(
    val id: String,
    val title: String,
    val authors: List<String>,
    val summary: String,
    val links: List<OpdsLink>,
) {
    /** Where the entry leads, if it's a folder (another feed) rather than a book. */
    val navigation: OpdsLink?
        get() = if (acquisition != null || stream != null) null
        else links.firstOrNull { it.type.contains("atom+xml") || it.rel == "subsection" || it.rel.isEmpty() }

    val acquisition: OpdsLink?
        get() = links.firstOrNull { it.rel.startsWith("http://opds-spec.org/acquisition") && !it.rel.endsWith("/borrow") && !it.rel.endsWith("/buy") }

    val stream: OpdsLink? get() = links.firstOrNull { it.rel == PSE_STREAM }

    val cover: String? get() = links.firstOrNull { it.rel == IMAGE || it.rel == "http://opds-spec.org/cover" }?.href ?: thumbnail

    val thumbnail: String? get() = links.firstOrNull { it.rel == THUMBNAIL || it.rel == "http://opds-spec.org/thumbnail" }?.href

    val isBook: Boolean get() = acquisition != null || stream != null

    companion object {
        const val PSE_STREAM = "http://vaemendis.net/opds-pse/stream"
        const val IMAGE = "http://opds-spec.org/image"
        const val THUMBNAIL = "http://opds-spec.org/image/thumbnail"
    }
}

data class OpdsFeed(
    val url: String,
    val title: String,
    val entries: List<OpdsEntry>,
    val next: String?,
    /** An OpenSearch description, or a template with {searchTerms}. */
    val search: OpdsLink?,
)

class OpdsAuthException(message: String) : IOException(message)

/**
 * Reads an OPDS 1.2 catalog: ComicRack's own, or any other (Komga, Kavita, Calibre-Web, ...).
 * The user name and password are only sent to the catalog's own server, never to other hosts
 * that covers or files may be on.
 */
class OpdsClient(val catalog: OpdsCatalog) {
    private val home = URI(catalog.url.trim())

    fun root(): OpdsFeed = feed(home.toString())

    fun feed(url: String): OpdsFeed = parseFeed(url, get(url))

    /** The address of a search for [query], or null if the catalog can't search. */
    fun searchUrl(feed: OpdsFeed, query: String): String? {
        val link = feed.search ?: return null
        val template = if (link.type.contains("opensearchdescription")) {
            val doc = SafeXml.parse(get(link.href))
            val urls = doc.documentElement.childElements().filter { it.localName() == "Url" }
            val url = urls.firstOrNull { it.getAttribute("type").contains("atom") } ?: urls.firstOrNull() ?: return null
            resolve(link.href, url.getAttribute("template"))
        } else link.href
        val terms = URLEncoder.encode(query.trim(), "UTF-8").replace("+", "%20")
        return template.replace("{searchTerms}", terms).replace(Regex("""\{[^}]*\?\}"""), "")
    }

    /** One page of a streamed book (OPDS-PSE). [page] counts from 0. */
    fun pageUrl(stream: OpdsLink, page: Int, maxWidth: Int): String =
        stream.href.replace("{pageNumber}", page.toString()).replace("{maxWidth}", maxWidth.toString())

    fun bytes(url: String, limit: Int = 64 * 1024 * 1024): ByteArray = open(url).use { conn ->
        conn.inputStream.use { readLimited(it, limit) }
    }

    /** Saves [url] to [target], reporting progress from 0 to 1 if the size is known. */
    fun download(url: String, target: File, progress: (Float) -> Unit = {}) {
        val partial = File(target.path + ".part")
        open(url).use { conn ->
            val total = conn.contentLengthLong
            conn.inputStream.use { input ->
                partial.outputStream().use { out ->
                    val buffer = ByteArray(64 * 1024)
                    var done = 0L
                    while (true) {
                        val n = input.read(buffer)
                        if (n < 0) break
                        out.write(buffer, 0, n)
                        done += n
                        if (total > 0) progress((done.toFloat() / total).coerceAtMost(1f))
                        if (Thread.interrupted()) throw InterruptedException()
                    }
                }
            }
        }
        if (!partial.renameTo(target)) {
            partial.delete()
            throw IOException("Can't save ${target.name}")
        }
    }

    private fun get(url: String): ByteArray = bytes(url, 16 * 1024 * 1024)

    private class Connection(val conn: HttpURLConnection) : AutoCloseable {
        val inputStream: InputStream get() = conn.inputStream
        val contentLengthLong: Long get() = conn.contentLengthLong
        override fun close() = conn.disconnect()
    }

    private fun open(url: String): Connection {
        var target = URI(url)
        repeat(5) {
            val scheme = target.scheme?.lowercase()
            if (scheme != "http" && scheme != "https") throw IOException("Not a web address: $target")
            val conn = URL(target.toString()).openConnection() as HttpURLConnection
            conn.instanceFollowRedirects = false
            conn.connectTimeout = 15_000
            conn.readTimeout = 60_000
            conn.setRequestProperty("User-Agent", "ComicRack Reader")
            conn.setRequestProperty("Accept", "application/atom+xml, application/xml, image/*, */*")
            if (sameServer(target) && catalog.userName.isNotEmpty()) {
                val token = Base64.getEncoder().encodeToString("${catalog.userName}:${catalog.password}".toByteArray())
                conn.setRequestProperty("Authorization", "Basic $token")
            }
            val code = conn.responseCode
            when {
                code in 300..399 && conn.getHeaderField("Location") != null -> {
                    target = target.resolve(conn.getHeaderField("Location"))
                    conn.disconnect()
                }
                code == 401 || code == 403 -> {
                    conn.disconnect()
                    throw OpdsAuthException(if (catalog.userName.isEmpty()) "This catalog needs a user name and password" else "Wrong user name or password")
                }
                code !in 200..299 -> {
                    conn.disconnect()
                    throw IOException("The server answered $code")
                }
                else -> return Connection(conn)
            }
        }
        throw IOException("Too many redirects")
    }

    private fun sameServer(uri: URI): Boolean =
        uri.host.equals(home.host, ignoreCase = true) && effectivePort(uri) == effectivePort(home) &&
            uri.scheme.equals(home.scheme, ignoreCase = true)

    private fun effectivePort(uri: URI) = if (uri.port >= 0) uri.port else if (uri.scheme.equals("https", true)) 443 else 80

    companion object {
        private fun readLimited(input: InputStream, limit: Int): ByteArray {
            val out = java.io.ByteArrayOutputStream()
            val buffer = ByteArray(32 * 1024)
            while (true) {
                val n = input.read(buffer)
                if (n < 0) break
                if (out.size() + n > limit) throw IOException("The answer is too large")
                out.write(buffer, 0, n)
            }
            return out.toByteArray()
        }

        fun resolve(base: String, href: String): String =
            // templates hold braces, which URI won't parse: resolve them as text
            if (href.startsWith("http://") || href.startsWith("https://")) href
            // Java resolves "?page=2" against the parent folder (RFC 2396); RFC 3986 keeps the path
            else if (href.startsWith("?")) base.substringBefore('#').substringBefore('?') + href
            else URI(base).resolve(href.replace("{", "%7B").replace("}", "%7D")).toString()
                .replace("%7B", "{").replace("%7D", "}")

        /** Reads an Atom feed. Namespace prefixes are ignored, since servers pick their own. */
        fun parseFeed(url: String, bytes: ByteArray): OpdsFeed {
            val root = SafeXml.parse(bytes).documentElement
            if (root.localName() != "feed") throw IOException("This isn't an OPDS catalog")
            val feedLinks = root.childElements().filter { it.localName() == "link" }.map { link(url, it) }
            val entries = root.childElements().filter { it.localName() == "entry" }.map { entry ->
                val children = entry.childElements()
                OpdsEntry(
                    id = children.firstOrNull { it.localName() == "id" }?.textContent?.trim().orEmpty(),
                    title = children.firstOrNull { it.localName() == "title" }?.textContent?.trim().orEmpty(),
                    authors = children.filter { it.localName() == "author" }
                        .mapNotNull { a -> a.childElements().firstOrNull { it.localName() == "name" }?.textContent?.trim() }
                        .filter { it.isNotEmpty() },
                    summary = (children.firstOrNull { it.localName() == "summary" } ?: children.firstOrNull { it.localName() == "content" })
                        ?.textContent?.trim().orEmpty(),
                    links = children.filter { it.localName() == "link" }.map { link(url, it) },
                )
            }
            return OpdsFeed(
                url = url,
                title = root.childElements().firstOrNull { it.localName() == "title" }?.textContent?.trim().orEmpty(),
                entries = entries,
                next = feedLinks.firstOrNull { it.rel == "next" }?.href,
                search = feedLinks.firstOrNull { it.rel == "search" },
            )
        }

        private fun link(base: String, e: Element): OpdsLink = OpdsLink(
            rel = e.getAttribute("rel"),
            href = resolve(base, e.getAttribute("href")),
            type = e.getAttribute("type"),
            title = e.getAttribute("title"),
            length = e.getAttribute("length").toLongOrNull() ?: 0,
            pageCount = prefixed(e, "count")?.toIntOrNull() ?: 0,
            lastRead = prefixed(e, "lastRead")?.toIntOrNull() ?: -1,
        )

        /** An attribute such as pse:count, whatever prefix the server gave it. */
        private fun prefixed(e: Element, name: String): String? {
            val attributes = e.attributes
            for (i in 0 until attributes.length) {
                val a = attributes.item(i)
                if (a.nodeName.substringAfter(':') == name && a.nodeName.contains(':')) return a.nodeValue
            }
            return null
        }

        private fun Element.localName(): String = tagName.substringAfter(':')

        private fun Element.childElements(): List<Element> {
            val nodes = childNodes
            return (0 until nodes.length).mapNotNull { nodes.item(it) as? Element }
        }
    }
}
