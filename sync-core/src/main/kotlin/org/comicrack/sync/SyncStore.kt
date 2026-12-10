// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.File
import java.io.IOException
import java.io.InputStream

/**
 * The folder the desktop syncs into. Holds the books (.cbp, a CBZ archive), their information
 * (.cbp.xml), the reading lists (sync_information.xml) and the marker (comicrack.ini).
 *
 * The desktop only names files, never folders: any name with a path separator, "..", or a type the
 * sync doesn't use is refused, so nothing outside this folder can be read or written.
 */
class SyncStore(val folder: File) {
    init {
        folder.mkdirs()
    }

    /** Space kept free on the phone whatever the desktop asks for. */
    var reservedBytes: Long = 50L * 1024 * 1024

    fun resolve(name: String): File? {
        if (!isAllowedName(name)) return null
        return File(folder, name)
    }

    fun list(): List<String> =
        folder.listFiles()?.filter { it.isFile && isAllowedName(it.name) }?.map { it.name }?.sorted() ?: emptyList()

    fun exists(name: String): Boolean = resolve(name)?.isFile == true

    fun delete(name: String): Boolean = resolve(name)?.let { it.isFile && it.delete() } ?: false

    fun freeSpace(): Long = (folder.usableSpace - reservedBytes).coerceAtLeast(0)

    fun read(name: String): ByteArray? = resolve(name)?.takeIf { it.isFile }?.readBytes()

    fun length(name: String): Long = resolve(name)?.takeIf { it.isFile }?.length() ?: -1

    fun open(name: String): InputStream? = resolve(name)?.takeIf { it.isFile }?.inputStream()

    /** Writes [length] bytes from [input] to [name], replacing it only once all of them arrived. */
    fun write(name: String, length: Long, input: InputStream) {
        val target = resolve(name) ?: throw IOException("Name not allowed: $name")
        if (length < 0) throw IOException("Bad length")
        val replacing = target.takeIf { it.isFile }?.length() ?: 0
        if (length > freeSpace() + replacing) throw IOException("Not enough space")
        val temp = File(folder, ".$name.part")
        try {
            temp.outputStream().use { out ->
                val buffer = ByteArray(64 * 1024)
                var left = length
                while (left > 0) {
                    val n = input.read(buffer, 0, minOf(buffer.size.toLong(), left).toInt())
                    if (n < 0) throw IOException("Connection closed")
                    out.write(buffer, 0, n)
                    left -= n
                }
            }
            if (!temp.renameTo(target)) {
                target.delete()
                if (!temp.renameTo(target)) throw IOException("Can't replace $name")
            }
        } finally {
            temp.delete()
        }
    }

    fun writeText(name: String, text: String) {
        val bytes = text.toByteArray(Charsets.UTF_8)
        write(name, bytes.size.toLong(), bytes.inputStream())
    }

    companion object {
        const val MARKER_FILE = "comicrack.ini"
        const val LISTS_FILE = "sync_information.xml"
        const val BOOK_EXTENSION = ".cbp"
        const val INFO_SUFFIX = ".xml"

        fun isAllowedName(name: String): Boolean {
            if (name.isEmpty() || name.length > 255 || name.startsWith(".")) return false
            if (name.any { it == '/' || it == '\\' || it == ':' || it.code < 32 }) return false
            if (name.contains("..")) return false
            val lower = name.lowercase()
            return lower == MARKER_FILE || lower == LISTS_FILE ||
                lower.endsWith(BOOK_EXTENSION) || lower.endsWith(BOOK_EXTENSION + INFO_SUFFIX)
        }

        fun infoFile(book: String) = book + INFO_SUFFIX
    }
}
