// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android

import android.content.Context
import android.net.Uri
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import org.comicrack.cloud.RemoteItem
import org.comicrack.cloud.WebDavClient
import org.comicrack.opds.OpdsClient
import org.comicrack.opds.OpdsEntry
import org.comicrack.sync.Book
import org.comicrack.sync.BookInfo
import org.comicrack.sync.ComicArchive
import java.io.File
import java.io.IOException
import java.util.UUID
import java.util.zip.CRC32
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

/** One book being copied to the phone. */
data class DownloadJob(val key: String, val title: String, val progress: Float = 0f, val error: String? = null)

/**
 * Copies books to the phone in the background, so leaving the screen doesn't stop them. A book
 * that's already on the phone isn't downloaded again: it's opened.
 */
class Downloads {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val state = MutableStateFlow<Map<String, DownloadJob>>(emptyMap())
    val jobs: StateFlow<Map<String, DownloadJob>> = state

    fun dismiss(key: String) = state.update { it - key }

    /** Starts [work] unless a download for [key] is already running; [done] gets the book on the main thread. */
    fun start(key: String, title: String, done: (Book) -> Unit, work: (progress: (Float) -> Unit) -> Book) {
        if (state.value[key]?.error == null && state.value.containsKey(key)) return
        state.update { it + (key to DownloadJob(key, title)) }
        scope.launch {
            try {
                val book = work { p -> state.update { jobs -> jobs[key]?.let { jobs + (key to it.copy(progress = p)) } ?: jobs } }
                state.update { it - key }
                ComicRackApp.instance.reloadLibrary()
                kotlinx.coroutines.withContext(Dispatchers.Main) { done(book) }
            } catch (e: Exception) {
                state.update { it + (key to DownloadJob(key, title, error = e.message ?: e.javaClass.simpleName)) }
            }
        }
    }

    companion object {
        private val ZIP_TYPES = listOf("zip", "cbz", "comicbook+zip", "x-cbz")

        fun isReadableFile(name: String) = name.lowercase().let { it.endsWith(".cbz") || it.endsWith(".zip") || it.endsWith(".cbp") }

        fun isComicFile(name: String) = Regex("""\.(cbz|zip|cbp|cbr|rar|cb7|7z|cbt|pdf|epub|djvu)$""", RegexOption.IGNORE_CASE).containsMatchIn(name)

        fun opdsKey(entry: OpdsEntry) = "opds:" + entry.id.ifEmpty { entry.acquisition?.href ?: entry.title }

        /**
         * Downloads a catalog book. A CBZ is saved as it is; any other format (CBR, PDF...) is
         * saved page by page from the catalog's stream, as a CBZ the phone can read.
         */
        fun opds(client: OpdsClient, entry: OpdsEntry, pageWidth: Int, progress: (Float) -> Unit): Book {
            val app = ComicRackApp.instance
            val source = opdsKey(entry)
            app.local.find(source)?.let { return it }
            val acquisition = entry.acquisition
            val isZip = acquisition != null && (ZIP_TYPES.any { acquisition.type.contains(it, true) } || isReadableFile(acquisition.href.substringBefore('?')))
            val stream = entry.stream
            val pages = stream?.pageCount ?: 0
            val info = BookInfo.create(
                id = entry.id.removePrefix("urn:uuid:").takeIf { it.length == 36 } ?: UUID.randomUUID().toString(),
                title = entry.title,
                writer = entry.authors.joinToString(", "),
                summary = entry.summary,
                pageCount = pages,
                source = source,
            )
            return app.local.add(entry.title, info) { temp ->
                if (isZip) {
                    client.download(acquisition!!.href, temp, progress)
                    if (!opens(temp)) {
                        if (stream == null) throw IOException("This book isn't a CBZ, and the catalog can't send its pages")
                        savePages(client, entry, pageWidth, temp, progress)
                    }
                } else if (stream != null && pages > 0) {
                    savePages(client, entry, pageWidth, temp, progress)
                } else {
                    throw IOException("Only CBZ books can be downloaded from this catalog")
                }
            }
        }

        private fun savePages(client: OpdsClient, entry: OpdsEntry, width: Int, target: File, progress: (Float) -> Unit) {
            val stream = entry.stream!!
            ZipOutputStream(target.outputStream().buffered()).use { zip ->
                for (i in 0 until stream.pageCount) {
                    val bytes = client.bytes(client.pageUrl(stream, i, width))
                    // JPEGs don't shrink: store them as they are
                    val e = ZipEntry("%04d.jpg".format(i + 1)).apply {
                        method = ZipEntry.STORED
                        size = bytes.size.toLong()
                        crc = CRC32().apply { update(bytes) }.value
                    }
                    zip.putNextEntry(e)
                    zip.write(bytes)
                    zip.closeEntry()
                    progress((i + 1f) / stream.pageCount)
                    if (Thread.interrupted()) throw InterruptedException()
                }
            }
        }

        fun webDav(client: WebDavClient, item: RemoteItem, progress: (Float) -> Unit): Book {
            val app = ComicRackApp.instance
            val source = "webdav:" + item.url
            app.local.find(source)?.let { return it }
            val title = item.name.substringBeforeLast('.')
            return app.local.add(title, BookInfo.create(UUID.randomUUID().toString(), title, source = source)) { temp ->
                client.download(item.url, temp, progress)
                if (!opens(temp)) throw IOException(UNREADABLE)
            }
        }

        fun device(context: Context, uri: Uri, name: String, size: Long, progress: (Float) -> Unit): Book {
            val app = ComicRackApp.instance
            val source = "file:$uri"
            app.local.find(source)?.let { return it }
            val title = name.substringBeforeLast('.')
            return app.local.add(title, BookInfo.create(UUID.randomUUID().toString(), title, source = source)) { temp ->
                val input = context.contentResolver.openInputStream(uri) ?: throw IOException("Can't open $name")
                input.use { WebDavClient.copy(it, temp, size, progress) }
                if (!opens(temp)) throw IOException(UNREADABLE)
            }
        }

        const val UNREADABLE = "Only CBZ (ZIP) comics can be read on the phone. CBR and PDF books can be read from ComicRack's catalog, which sends their pages."

        private fun opens(file: File): Boolean = runCatching { ComicArchive(file).use { it.pageCount > 0 } }.getOrDefault(false)
    }
}
