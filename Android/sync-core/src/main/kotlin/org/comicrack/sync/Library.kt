// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.File
import java.io.IOException

/** A synced book: its archive and its information. */
data class Book(val file: File, val info: BookInfo) {
    val id: String get() = info.id.lowercase()
    val infoFile: File get() = File(file.path + SyncStore.INFO_SUFFIX)
}

/**
 * The books in a [SyncStore]. Changes to a book's information are written straight back to its
 * .cbp.xml, which the desktop reads at the next sync.
 */
class Library(private val store: SyncStore) {

    fun books(): List<Book> = store.list()
        .filter { it.lowercase().endsWith(SyncStore.BOOK_EXTENSION) }
        .mapNotNull { name ->
            val file = store.resolve(name) ?: return@mapNotNull null
            val info = store.read(SyncStore.infoFile(name)) ?: return@mapNotNull null
            runCatching { Book(file, BookInfo.parse(info)) }.getOrNull()
        }

    fun lists(): List<ReadingList> {
        val bytes = store.read(SyncStore.LISTS_FILE) ?: return emptyList()
        return runCatching { ReadingLists.parse(bytes.inputStream()) }.getOrDefault(emptyList())
    }

    /** Saves [book]'s information. Synchronized so the server never sends a half-written file. */
    @Synchronized
    fun save(book: Book) {
        val bytes = book.info.toBytes()
        try {
            store.write(book.infoFile.name, bytes.size.toLong(), bytes.inputStream())
        } catch (e: IOException) {
            throw IOException("Can't save ${book.file.name}: ${e.message}", e)
        }
    }
}
