// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android

import android.app.Application
import android.content.Context
import android.os.Build
import android.provider.Settings
import android.util.DisplayMetrics
import android.view.WindowManager
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.comicrack.android.ui.ReadingMode
import org.comicrack.sync.Book
import org.comicrack.sync.DeviceIdentity
import org.comicrack.sync.Library
import org.comicrack.sync.LocalLibrary
import org.comicrack.sync.ReadingList
import org.comicrack.sync.SyncStore
import java.io.File
import java.util.UUID

/** What the sync is doing, for the sync screen and the notification. */
data class SyncStatus(
    val serverRunning: Boolean = false,
    val syncing: Boolean = false,
    val progress: Int = 0,
    val message: String = "",
    val paired: Boolean = false,
    val desktop: String? = null,
    val lastSync: Long = 0,
)

/**
 * The books on the phone: [books] is everything, [downloaded] the ones that didn't come from the
 * sync (downloaded from a catalog or copied from a cloud folder).
 */
data class LibraryState(
    val books: List<Book> = emptyList(),
    val lists: List<ReadingList> = emptyList(),
    val downloaded: List<Book> = emptyList(),
)

class ComicRackApp : Application() {
    lateinit var store: SyncStore
        private set
    lateinit var library: Library
        private set
    /** Books downloaded or copied to the phone, kept apart from the synced ones. */
    lateinit var local: LocalLibrary
        private set
    lateinit var sources: Sources
        private set
    val downloads = Downloads()

    private val libraryState = MutableStateFlow(LibraryState())
    val libraryFlow: StateFlow<LibraryState> = libraryState

    val syncStatus = MutableStateFlow(SyncStatus())

    override fun onCreate() {
        super.onCreate()
        instance = this
        store = SyncStore(File(filesDir, "sync"))
        library = Library(store)
        local = LocalLibrary(File(filesDir, "books"))
        sources = Sources(prefs)
        reloadLibrary()
    }

    fun reloadLibrary() {
        val downloaded = local.books().sortedBy { it.info.caption.lowercase() }
        val all = (library.books() + downloaded).sortedBy { it.info.caption.lowercase() }
        libraryState.value = LibraryState(all, library.lists(), downloaded)
    }

    /** A synced or downloaded book, by its file's path. */
    fun findBook(path: String): Book? {
        val file = File(path)
        return if (local.folder.canonicalPath == file.parentFile?.canonicalPath) local.books().firstOrNull { it.file.path == path }
        else library.books().firstOrNull { it.file.path == path }
    }

    /** Saves a book's information where it belongs: synced books go back to the PC at the next sync. */
    fun saveBook(book: Book) = if (local.contains(book)) local.save(book) else library.save(book)

    /** The page a streamed book was left on, from 0, or -1. */
    fun streamPosition(id: String): Int = prefs.getInt("stream:$id", -1)

    fun setStreamPosition(id: String, page: Int) = prefs.edit().putInt("stream:$id", page).apply()

    /** The last PC the phone synced with, for offering its OPDS catalog. */
    var lastDesktop: String
        get() = prefs.getString("lastDesktop", "") ?: ""
        set(value) = prefs.edit().putString("lastDesktop", value).apply()

    private val reloader = java.util.concurrent.Executors.newSingleThreadScheduledExecutor()
    private val reloadPending = java.util.concurrent.atomic.AtomicBoolean(false)

    /**
     * Reloads the library shortly, on a background thread: while ComicRack sends books, each one
     * shows up as it arrives, without reloading for every file.
     */
    fun reloadLibrarySoon() {
        if (!reloadPending.compareAndSet(false, true)) return
        reloader.schedule({
            reloadPending.set(false)
            runCatching { reloadLibrary() }
        }, 700, java.util.concurrent.TimeUnit.MILLISECONDS)
    }

    private val prefs get() = getSharedPreferences("comicrack", Context.MODE_PRIVATE)

    /** A random id made on first start: the desktop pairs the phone by it. */
    private fun stableValue(key: String, make: () -> String): String =
        prefs.getString(key, null) ?: make().also { prefs.edit().putString(key, it).apply() }

    var deviceName: String
        get() = prefs.getString("name", null) ?: defaultName()
        set(value) = prefs.edit().putString("name", value.trim().ifEmpty { defaultName() }).apply()

    /** The desktop's address when multicast doesn't reach it (some routers drop it). */
    var desktopAddress: String
        get() = prefs.getString("desktop", "") ?: ""
        set(value) = prefs.edit().putString("desktop", value.trim()).apply()

    var startServerOnLaunch: Boolean
        get() = prefs.getBoolean("autostart", true)
        set(value) = prefs.edit().putBoolean("autostart", value).apply()

    /** The reader's page layout, fit and page turn, the same for every book. */
    var readingMode: ReadingMode
        get() = ReadingMode.load(prefs)
        set(value) = value.save(prefs)

    private fun defaultName(): String =
        Settings.Global.getString(contentResolver, Settings.Global.DEVICE_NAME) ?: Build.MODEL

    fun identity(): DeviceIdentity {
        val metrics = DisplayMetrics()
        val width: Int
        val height: Int
        val windowManager = getSystemService(WindowManager::class.java)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bounds = windowManager.maximumWindowMetrics.bounds
            width = bounds.width()
            height = bounds.height()
            metrics.setTo(resources.displayMetrics)
        } else {
            @Suppress("DEPRECATION")
            windowManager.defaultDisplay.getRealMetrics(metrics)
            width = metrics.widthPixels
            height = metrics.heightPixels
        }
        return DeviceIdentity(
            id = stableValue("id") { UUID.randomUUID().toString().replace("-", "") },
            name = deviceName,
            model = Build.MODEL.ifEmpty { "Android" },
            manufacturer = Build.MANUFACTURER.ifEmpty { "Android" },
            serial = stableValue("serial") { UUID.randomUUID().toString() },
            screenWidth = minOf(width, height).coerceAtLeast(1),
            screenHeight = maxOf(width, height).coerceAtLeast(1),
            xdpi = metrics.xdpi.takeIf { it > 1f } ?: metrics.densityDpi.toFloat(),
            ydpi = metrics.ydpi.takeIf { it > 1f } ?: metrics.densityDpi.toFloat(),
            webp = true,
        )
    }

    companion object {
        lateinit var instance: ComicRackApp
            private set
    }
}
