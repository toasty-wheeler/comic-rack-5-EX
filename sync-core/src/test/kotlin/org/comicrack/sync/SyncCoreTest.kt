// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.net.InetAddress
import java.net.Socket
import java.nio.file.Files
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream
import kotlin.test.AfterTest
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

class SyncCoreTest {
    private val folder: File = Files.createTempDirectory("sync").toFile()
    private val store = SyncStore(folder).apply { reservedBytes = 0 }
    private val identity = DeviceIdentity("abc123", "Test Phone", "Pixel", "Google", "serial-1", 1080, 2400, 420f, 420f)

    @AfterTest
    fun cleanup() {
        folder.deleteRecursively()
    }

    @Test
    fun hashMatchesComicRackFormatting() {
        // ComicRack: SHA1(Model + Manufacturer + Serial + Edition + Version), each byte as {0:x}
        val digest = java.security.MessageDigest.getInstance("SHA-1").digest("PixelGoogleserial-1Android Full200".toByteArray())
        assertEquals(digest.joinToString("") { "%x".format(it.toInt() and 0xff) }, identity.hash)
        val ini = identity.toIni()
        assertTrue(ini.contains("Edition=Android Full\r\n"))
        assertTrue(ini.contains("Screen=1080,2400,420.00,420.00\r\n"))
    }

    @Test
    fun storeRefusesPathsAndOtherFiles() {
        for (bad in listOf("../x.cbp", "a/b.cbp", "a\\b.cbp", ".hidden.cbp", "x.exe", "C:x.cbp", "", "..cbp")) {
            assertNull(store.resolve(bad), bad)
        }
        for (good in listOf("Batman #1.cbp", "Batman #1.cbp.xml", "comicrack.ini", "sync_information.xml")) {
            assertTrue(store.resolve(good) != null, good)
        }
    }

    @Test
    fun bookInfoKeepsUnknownFieldsAndFlagsChanges() {
        val xml = """<?xml version="1.0"?>
<ComicBook xmlns:xsd="http://www.w3.org/2001/XMLSchema" Id="667EEE32-ce76-4643-9e32-7d92c748923b" File="Test 1.cbp">
  <Title>Hello</Title>
  <Series>Test</Series>
  <Number>1</Number>
  <PageCount>3</PageCount>
  <Pages><Page Image="0" Type="FrontCover" /><Page Image="1" Bookmark="here" /></Pages>
  <CustomThing>keep me</CustomThing>
  <Manga>YesAndRightToLeft</Manga>
</ComicBook>"""
        val info = BookInfo.parse(xml.toByteArray())
        assertEquals("Test #1 - Hello", info.caption)
        assertTrue(info.rightToLeft)
        assertEquals(listOf(PageInfo(0, "FrontCover", null), PageInfo(1, null, "here")), info.pages)
        assertFalse(info.isDirty)
        val now = java.time.LocalDateTime.of(2026, 3, 4, 5, 6, 7)
        info.markOpened(now)
        info.setReadingPosition(2, now)
        info.setRating(4.5f)
        info.setBookmark(2, "end")
        val back = BookInfo.parse(info.toBytes())
        assertTrue(back.isDirty)
        assertEquals(2, back.currentPage)
        assertEquals(2, back.lastPageRead)
        assertEquals(1, back.openedCount)
        assertEquals(now, back.openedTime)
        assertEquals(4.5f, back.rating)
        assertEquals("end", back.pages.last().bookmark)
        val text = String(info.toBytes())
        assertTrue(text.contains("<CustomThing>keep me</CustomThing>"))
        assertTrue(text.contains("<ReadingStateChanged>true</ReadingStateChanged>"))
        assertTrue(text.contains("<InformationChanged>true</InformationChanged>"))
        assertTrue(text.contains("<BookmarksChanged>true</BookmarksChanged>"))
        back.setReadingPosition(1, now)
        assertEquals(2, back.lastPageRead) // never goes back
    }

    @Test
    fun bookInfoRefusesDoctype() {
        val evil = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><ComicBook Id="1"><Title>&e;</Title></ComicBook>"""
        assertTrue(runCatching { BookInfo.parse(evil.toByteArray()) }.isFailure)
    }

    @Test
    fun readingLists() {
        val xml = """<?xml version="1.0"?><SyncInformation><Name>ComicRack</Name><Version>1</Version><Lists>
            <List Name="Reading"><Description>d</Description><Books><Id>AAA</Id><Id>bbb</Id></Books></List></Lists></SyncInformation>"""
        assertEquals(listOf(ReadingList("Reading", "d", listOf("aaa", "bbb"))), ReadingLists.parse(xml.byteInputStream()))
    }

    @Test
    fun archiveOrdersPagesNaturally() {
        val file = File(folder, "t.cbp")
        ZipOutputStream(file.outputStream()).use { zip ->
            for (name in listOf("p10.jpg", "p2.jpg", "p1.jpg", "notes.txt", "__MACOSX/p1.jpg")) {
                zip.putNextEntry(ZipEntry(name)); zip.write(name.toByteArray()); zip.closeEntry()
            }
        }
        ComicArchive(file).use { a ->
            assertEquals(3, a.pageCount)
            assertEquals(listOf("p1.jpg", "p2.jpg", "p10.jpg"), (0 until 3).map { a.pageName(it) })
            assertContentEquals("p2.jpg".toByteArray(), a.readPage(1))
        }
    }

    @Test
    fun serverAnswersDesktopCommands() {
        var started = ""
        var progress = -1
        val server = SyncServer(store, { identity }, object : SyncListener {
            override fun onSyncStarted(desktop: InetAddress, message: String) { started = message }
            override fun onProgress(percent: Int) { progress = percent }
        }, port = 0, bindAddress = InetAddress.getLoopbackAddress())
        server.start()
        try {
            fun <T> talk(block: (DataInputStream, DataOutputStream) -> T): T =
                Socket(InetAddress.getLoopbackAddress(), server.localPort).use { s ->
                    val i = DataInputStream(s.getInputStream())
                    val o = DataOutputStream(s.getOutputStream())
                    block(i, o)
                }
            // marker
            val marker = talk { i, o -> o.write(Protocol.READ_FILE); Protocol.writeString(o, "comicrack.ini"); ByteArray(i.readLong().toInt()).also { i.readFully(it) } }
            assertTrue(String(marker).contains("ID=abc123"))
            // info
            talk { i, o ->
                o.write(Protocol.INFO); o.writeInt(1)
                assertTrue(i.readBoolean()); assertEquals(200, i.readInt()); assertEquals(Protocol.COMPATIBLE_KEY, Protocol.readString(i)); i.readBoolean()
            }
            talk { _, o -> o.write(Protocol.START); Protocol.writeString(o, "Start Synchronizing") }
            // write, exists, list, read multi, delete
            val data = ByteArray(300_000) { it.toByte() }
            assertTrue(talk { i, o -> o.write(Protocol.WRITE_FILE); Protocol.writeString(o, "Book.cbp"); o.writeLong(data.size.toLong()); o.write(data); i.readBoolean() })
            assertTrue(talk { i, o -> o.write(Protocol.WRITE_FILE); Protocol.writeString(o, "Book.cbp.xml"); o.writeLong(3); o.write("abc".toByteArray()); i.readBoolean() })
            // refused name: the data is skipped and the answer is false
            assertFalse(talk { i, o -> o.write(Protocol.WRITE_FILE); Protocol.writeString(o, "../evil.cbp"); o.writeLong(4); o.write("evil".toByteArray()); i.readBoolean() })
            assertFalse(File(folder.parentFile, "evil.cbp").exists())
            assertTrue(talk { i, o -> o.write(Protocol.FILE_EXISTS); Protocol.writeString(o, "Book.cbp"); i.readBoolean() })
            val list = talk { i, o -> o.write(Protocol.LIST_FILES); Protocol.readString(i) }.split("\n")
            assertEquals(listOf("Book.cbp", "Book.cbp.xml", "comicrack.ini"), list)
            val multi = talk { i, o ->
                o.write(Protocol.READ_MULTI_FILE); o.writeInt(2); Protocol.writeString(o, "Book.cbp.xml"); Protocol.writeString(o, "missing.cbp.xml")
                listOf(ByteArray(i.readLong().toInt()).also { i.readFully(it) }, ByteArray(i.readLong().toInt()).also { i.readFully(it) })
            }
            assertEquals("abc", String(multi[0])); assertEquals(0, multi[1].size)
            talk { _, o -> o.write(byteArrayOf(Protocol.PROGRESS_UPDATE.toByte(), 42)) }
            server.abortRequested.set(true)
            assertTrue(talk { i, o -> o.write(Protocol.CHECK_ABORT); i.readBoolean() })
            assertTrue(talk { i, o -> o.write(Protocol.DELETE_FILE); Protocol.writeString(o, "Book.cbp"); i.readBoolean() })
            assertTrue(talk { i, o -> o.write(Protocol.FREE_SPACE); i.readLong() } > 0)
            Thread.sleep(100)
            assertEquals("Start Synchronizing", started)
            assertEquals(42, progress)
        } finally {
            server.stop()
        }
    }
}
