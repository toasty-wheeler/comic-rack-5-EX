// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.Closeable
import java.io.File
import java.util.zip.ZipEntry
import java.util.zip.ZipFile

/** The pages of a synced book (.cbp, a ZIP of images) or any CBZ, in reading order. */
class ComicArchive(file: File) : Closeable {
    private val zip = ZipFile(file)
    private val entries: List<ZipEntry> = zip.entries().asSequence()
        .filter { !it.isDirectory && isImage(it.name) && !it.name.startsWith("__MACOSX") }
        .sortedWith { a, b -> naturalCompare(a.name, b.name) }
        .toList()

    val pageCount: Int get() = entries.size

    fun pageName(index: Int): String = entries[index].name

    fun readPage(index: Int): ByteArray = zip.getInputStream(entries[index]).use { it.readBytes() }

    override fun close() = zip.close()

    companion object {
        private val IMAGE = Regex("""\.(jpe?g|png|gif|webp|bmp|avif|heic)$""", RegexOption.IGNORE_CASE)

        fun isImage(name: String) = IMAGE.containsMatchIn(name) && !name.substringAfterLast('/').startsWith(".")

        /** Compares names so "page2" comes before "page10". */
        fun naturalCompare(a: String, b: String): Int {
            var i = 0
            var j = 0
            while (i < a.length && j < b.length) {
                val ca = a[i]
                val cb = b[j]
                if (ca.isDigit() && cb.isDigit()) {
                    val si = i
                    val sj = j
                    while (i < a.length && a[i].isDigit()) i++
                    while (j < b.length && b[j].isDigit()) j++
                    val na = a.substring(si, i).trimStart('0')
                    val nb = b.substring(sj, j).trimStart('0')
                    if (na.length != nb.length) return na.length - nb.length
                    val c = na.compareTo(nb)
                    if (c != 0) return c
                } else {
                    val c = ca.lowercaseChar().compareTo(cb.lowercaseChar())
                    if (c != 0) return c
                    i++
                    j++
                }
            }
            return (a.length - i) - (b.length - j)
        }
    }
}
