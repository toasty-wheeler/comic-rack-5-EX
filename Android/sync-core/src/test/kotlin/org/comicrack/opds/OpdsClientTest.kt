// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.opds

import org.comicrack.cloud.WebDavClient
import org.comicrack.sync.BookInfo
import org.comicrack.sync.LocalLibrary
import java.net.URI
import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertNull
import kotlin.test.assertTrue

class OpdsClientTest {
    private val feed = """<?xml version="1.0" encoding="utf-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom" xmlns:p="http://vaemendis.net/opds-pse/ns">
          <id>urn:x</id><title>Series</title>
          <link rel="next" href="?page=2" type="application/atom+xml;profile=opds-catalog;kind=acquisition"/>
          <link rel="search" href="/opds/opensearch.xml" type="application/opensearchdescription+xml"/>
          <entry>
            <id>urn:nav</id><title>Saga</title>
            <link rel="subsection" href="series/Saga" type="application/atom+xml;profile=opds-catalog;kind=acquisition"/>
          </entry>
          <entry>
            <id>urn:uuid:1</id><title>Saga #1</title>
            <author><name>Brian K. Vaughan</name></author>
            <summary>The first issue.</summary>
            <link rel="http://opds-spec.org/image" href="book/1/cover" type="image/jpeg"/>
            <link rel="http://opds-spec.org/image/thumbnail" href="book/1/thumbnail" type="image/jpeg"/>
            <link rel="http://opds-spec.org/acquisition" href="book/1/file/Saga%2001.cbz" type="application/vnd.comicbook+zip" length="1234"/>
            <link rel="http://vaemendis.net/opds-pse/stream" href="book/1/page/{pageNumber}?width={maxWidth}" type="image/jpeg" p:count="22" p:lastRead="4"/>
          </entry>
        </feed>""".trimIndent().toByteArray()

    @Test
    fun parsesFeed() {
        val f = OpdsClient.parseFeed("http://pc:7630/opds/series", feed)
        assertEquals("Series", f.title)
        assertEquals("http://pc:7630/opds/series?page=2", f.next)
        assertEquals(2, f.entries.size)
        val nav = f.entries[0]
        assertEquals("http://pc:7630/opds/series/Saga", nav.navigation?.href)
        val book = f.entries[1]
        assertTrue(book.isBook)
        assertNull(book.navigation)
        assertEquals(listOf("Brian K. Vaughan"), book.authors)
        assertEquals("http://pc:7630/opds/book/1/cover", book.cover)
        assertEquals(1234, book.acquisition?.length)
        val stream = book.stream!!
        assertEquals(22, stream.pageCount)
        assertEquals(4, stream.lastRead)
        val client = OpdsClient(OpdsCatalog("c", "PC", "http://pc:7630/opds"))
        assertEquals("http://pc:7630/opds/book/1/page/3?width=1080", client.pageUrl(stream, 3, 1080))
    }

    @Test
    fun refusesNonFeedsAndDtds() {
        assertFailsWith<java.io.IOException> { OpdsClient.parseFeed("http://x/", "<html/>".toByteArray()) }
        assertFailsWith<java.io.IOException> {
            OpdsClient.parseFeed("http://x/", """<!DOCTYPE feed [<!ENTITY a "b">]><feed>&a;</feed>""".toByteArray())
        }
    }

    @Test
    fun parsesWebDavListing() {
        val xml = """<?xml version="1.0"?>
            <D:multistatus xmlns:D="DAV:">
              <D:response><D:href>/dav/Comics/</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
              <D:response><D:href>/dav/Comics/Saga%2010.cbz</D:href><D:propstat><D:prop><D:resourcetype/><D:getcontentlength>500</D:getcontentlength></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
              <D:response><D:href>/dav/Comics/Saga%202.cbz</D:href><D:propstat><D:prop><D:resourcetype/><D:getcontentlength>400</D:getcontentlength></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
              <D:response><D:href>/dav/Comics/Marvel/</D:href><D:propstat><D:prop><D:displayname>Marvel</D:displayname><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
            </D:multistatus>""".toByteArray()
        val items = WebDavClient.parse(URI("https://cloud.example/dav/Comics/"), xml)
        assertEquals(listOf("Marvel", "Saga 2.cbz", "Saga 10.cbz"), items.map { it.name })
        assertTrue(items[0].isFolder)
        assertEquals("https://cloud.example/dav/Comics/Saga%202.cbz", items[1].url)
        assertEquals(400, items[1].size)
    }

    @Test
    fun localLibraryKeepsBooksApart() {
        val dir = Files.createTempDirectory("local").toFile()
        val library = LocalLibrary(dir)
        val info = BookInfo.create("id-1", "Saga", series = "Saga", number = "1", source = "opds:urn:uuid:1")
        val book = library.add("Saga: #1?", info) { it.writeBytes(byteArrayOf(1, 2, 3)) }
        assertEquals("Saga #1.cbz", book.file.name)
        val again = library.add("Saga: #1?", BookInfo.create("id-2", "Saga")) { it.writeBytes(byteArrayOf(4)) }
        assertEquals("Saga #1 (2).cbz", again.file.name)
        assertEquals("id-1", library.find("opds:urn:uuid:1")?.info?.id)
        book.info.setReadingPosition(5)
        library.save(book)
        assertEquals(5, library.books().first { it.info.id == "id-1" }.info.currentPage)
        library.delete(book)
        assertNull(library.find("opds:urn:uuid:1"))
        assertEquals(listOf("Saga #1 (2).cbz"), library.books().map { it.file.name })
    }
}
