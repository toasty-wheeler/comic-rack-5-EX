// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.File
import java.net.InetAddress

/** Runs the sync server on a folder, for testing against a real ComicRack: gradlew :sync-core:runTestServer -Pfolder=... */
fun main(args: Array<String>) {
    val store = SyncStore(File(args.getOrElse(0) { "sync-test" })).apply { reservedBytes = 0 }
    val identity = DeviceIdentity("test-device-1", "Test Phone", "TestModel", "TestMaker", "serial-1", 1080, 2400, 420f, 420f)
    val server = SyncServer(store, { identity }, object : SyncListener {
        override fun onSyncStarted(desktop: InetAddress, message: String) = println("START $desktop $message")
        override fun onProgress(percent: Int) = println("PROGRESS $percent")
        override fun onSyncCompleted(message: String) = println("COMPLETED $message")
        override fun onError(error: Throwable) = println("ERROR $error")
    })
    server.start()
    println("LISTENING ${server.localPort} ${store.folder.absolutePath}")
    Thread.currentThread().join()
}

/** Simulates reading on the phone: every book goes to page 1, is rated 4 and gets a bookmark. */
object EditBooks {
    @JvmStatic
    fun main(args: Array<String>) {
        val store = SyncStore(File(args[0])).apply { reservedBytes = 0 }
        val library = Library(store)
        for (book in library.books()) {
            book.info.markOpened()
            book.info.setReadingPosition(1)
            book.info.setRating(4f)
            book.info.setBookmark(1, "phone")
            library.save(book)
            println("EDITED ${book.file.name} ${book.info.caption}")
        }
    }
}
