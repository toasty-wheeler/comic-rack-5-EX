// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.opds

import org.comicrack.cloud.WebDavClient
import org.comicrack.cloud.WebDavServer
import org.comicrack.sync.ComicArchive
import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertTrue

/**
 * Runs against real servers when they're given: OPDS_URL (ComicRack's OPDS server, user "reader",
 * password "secret") and WEBDAV_URL (any WebDAV server with the same login). Skipped otherwise.
 */
class LiveServersTest {
    @Test
    fun comicRackOpdsServer() {
        val url = System.getenv("OPDS_URL") ?: return
        assertFailsWith<OpdsAuthException> { OpdsClient(OpdsCatalog("x", "PC", url, "reader", "wrong")).root() }
        val client = OpdsClient(OpdsCatalog("x", "PC", url, "reader", "secret"))
        val root = client.root()
        println("root: ${root.title}: ${root.entries.map { it.title }}")
        val all = client.feed(root.entries.first { it.title.contains("All", true) }.navigation!!.href)
        val book = all.entries.first { it.stream != null }
        println("book: ${book.title}, ${book.stream!!.pageCount} pages, file ${book.acquisition?.type}")
        val page = client.bytes(client.pageUrl(book.stream!!, 0, 300))
        assertTrue(page.size > 100 && page[0] == 0xFF.toByte(), "page 0 is a JPEG")
        val dir = Files.createTempDirectory("opds").toFile()
        val file = java.io.File(dir, "book.cbz")
        var last = 0f
        client.download(book.acquisition!!.href, file) { last = it }
        assertEquals(book.acquisition!!.length, file.length())
        assertEquals(1f, last)
        ComicArchive(file).use { assertEquals(book.stream!!.pageCount, it.pageCount) }
        val search = client.searchUrl(root, "saga")!!
        val found = client.feed(search)
        println("search: $search -> ${found.entries.map { it.title }}")
        assertTrue(found.entries.isNotEmpty() && found.entries.all { it.title.contains("Saga", true) })
    }

    @Test
    fun webDavServer() {
        val url = System.getenv("WEBDAV_URL") ?: return
        assertFailsWith<java.io.IOException> { WebDavClient(WebDavServer("x", "D", url, "reader", "wrong")).list() }
        val client = WebDavClient(WebDavServer("x", "D", url, "reader", "secret"))
        val items = client.list()
        println("webdav: ${items.map { (if (it.isFolder) "[${it.name}]" else it.name) + " " + it.url }}")
        assertEquals(listOf("Marvel", "Saga 2.cbz"), items.map { it.name })
        val inner = client.list(items[0].url)
        assertEquals(listOf("X-Men #1.cbz"), inner.map { it.name })
        val file = java.io.File(Files.createTempDirectory("dav").toFile(), "x.cbz")
        client.download(inner[0].url, file)
        assertEquals(inner[0].size, file.length())
        ComicArchive(file).use { assertEquals(3, it.pageCount) }
        assertFailsWith<java.io.IOException> { client.list("http://example.com/dav/") }
    }
}
