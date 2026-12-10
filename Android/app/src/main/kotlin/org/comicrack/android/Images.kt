// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import org.comicrack.sync.Book
import org.comicrack.sync.ComicArchive
import java.io.File

/** Decodes page images no bigger than needed, and keeps small covers on disk. */
object Images {
    /** The image's width and height, without decoding it. */
    fun size(bytes: ByteArray): Pair<Int, Int>? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        return if (bounds.outWidth > 0 && bounds.outHeight > 0) bounds.outWidth to bounds.outHeight else null
    }

    fun decode(bytes: ByteArray, maxWidth: Int, maxHeight: Int): Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        var sample = 1
        while (bounds.outWidth / (sample * 2) >= maxWidth && bounds.outHeight / (sample * 2) >= maxHeight) sample *= 2
        return BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })
    }

    fun cover(book: Book, cacheDir: File): Bitmap? {
        val folder = File(cacheDir, "covers").apply { mkdirs() }
        val file = File(folder, "${book.id}-${book.file.lastModified()}.jpg")
        if (file.isFile) BitmapFactory.decodeFile(file.path)?.let { return it }
        val bitmap = runCatching {
            ComicArchive(book.file).use { archive ->
                if (archive.pageCount == 0) null else decode(archive.readPage(0), 300, 450)
            }
        }.getOrNull() ?: return null
        runCatching {
            folder.listFiles { f -> f.name.startsWith(book.id + "-") }?.forEach { it.delete() }
            file.outputStream().use { bitmap.compress(Bitmap.CompressFormat.JPEG, 85, it) }
        }
        return bitmap
    }
}
