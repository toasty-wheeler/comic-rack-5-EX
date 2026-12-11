// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.File
import java.io.IOException
import java.util.UUID

/**
 * Books kept on the phone that didn't come from the sync: downloaded from a catalog or copied from
 * a cloud folder. Each is a CBZ with its information beside it (<book>.cbz.xml), like synced books,
 * but in a folder of its own, so the sync never sends them to the desktop or deletes them.
 */
class LocalLibrary(val folder: File) {
    init {
        folder.mkdirs()
    }

    fun books(): List<Book> = (folder.listFiles() ?: emptyArray())
        .filter { it.isFile && it.name.endsWith(EXTENSION, ignoreCase = true) }
        .mapNotNull { file ->
            val infoFile = File(file.path + SyncStore.INFO_SUFFIX)
            val info = runCatching { BookInfo.parse(infoFile.readBytes()) }.getOrNull()
                ?: BookInfo.create(UUID.randomUUID().toString(), file.nameWithoutExtension).also { infoFile.writeBytes(it.toBytes()) }
            Book(file, info)
        }

    /** The book downloaded from [source] before, if it's still here. */
    fun find(source: String): Book? = if (source.isEmpty()) null else books().firstOrNull { it.info.source == source }

    /**
     * Adds a book: [write] fills in a temporary file, which becomes the book once it's complete.
     * The file name comes from [title], made safe, and is never one that exists.
     */
    @Synchronized
    fun add(title: String, info: BookInfo, write: (File) -> Unit): Book {
        val temp = File(folder, ".download-${UUID.randomUUID()}")
        try {
            write(temp)
            val file = freeName(title)
            if (!temp.renameTo(file)) throw IOException("Can't save $title")
            val book = Book(file, info)
            save(book)
            return book
        } finally {
            temp.delete()
        }
    }

    @Synchronized
    fun save(book: Book) {
        val target = book.infoFile
        val temp = File(target.path + ".tmp")
        temp.writeBytes(book.info.toBytes())
        if (!temp.renameTo(target)) {
            temp.delete()
            throw IOException("Can't save ${book.file.name}")
        }
    }

    fun delete(book: Book) {
        book.file.delete()
        book.infoFile.delete()
    }

    fun contains(book: Book) = book.file.parentFile?.canonicalPath == folder.canonicalPath

    private fun freeName(title: String): File {
        val base = safeName(title).ifEmpty { "Comic" }
        var file = File(folder, base + EXTENSION)
        var n = 2
        while (file.exists()) file = File(folder, "$base ($n)$EXTENSION").also { n++ }
        return file
    }

    companion object {
        const val EXTENSION = ".cbz"

        fun safeName(name: String): String =
            name.replace(Regex("""[\\/:*?"<>|\u0000-\u001f]"""), " ").replace(Regex("""\s+"""), " ").trim().trim('.').take(120)
    }
}
