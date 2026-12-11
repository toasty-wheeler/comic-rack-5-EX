// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android

import org.comicrack.android.ui.PageSource
import org.comicrack.opds.OpdsClient
import org.comicrack.opds.OpdsEntry
import java.io.File
import java.security.MessageDigest

/**
 * The pages of a book streamed from a catalog (OPDS-PSE). Each page is fetched once, no wider than
 * the screen, and kept in the cache: turning back doesn't download it again, and the last few
 * books stay there for when they're opened again.
 */
class StreamSource(private val client: OpdsClient, entry: OpdsEntry, private val width: Int, cacheDir: File) : PageSource {
    private val stream = entry.stream!!
    private val folder: File = File(cacheDir, "stream/" + hash(client.catalog.url + "\n" + entry.id)).apply { mkdirs() }
    private val locks = Array(stream.pageCount.coerceAtLeast(0)) { Any() }

    init {
        folder.setLastModified(System.currentTimeMillis())
        // keep the 8 most recently opened books
        folder.parentFile?.listFiles()?.sortedByDescending { it.lastModified() }?.drop(8)?.forEach { it.deleteRecursively() }
    }

    override val pageCount: Int get() = stream.pageCount

    override fun read(index: Int): ByteArray = synchronized(locks[index]) {
        val file = File(folder, "$index.img")
        if (file.isFile && file.length() > 0) return file.readBytes()
        val bytes = client.bytes(client.pageUrl(stream, index, width), 32 * 1024 * 1024)
        val temp = File(folder, "$index.tmp")
        temp.writeBytes(bytes)
        temp.renameTo(file)
        bytes
    }

    private companion object {
        fun hash(text: String) = MessageDigest.getInstance("SHA-1").digest(text.toByteArray()).joinToString("") { "%02x".format(it) }.take(20)
    }
}
