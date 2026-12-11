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

data class LibraryState(val books: List<Book> = emptyList(), val lists: List<ReadingList> = emptyList())

class ComicRackApp : Application() {
    lateinit var store: SyncStore
        private set
    lateinit var library: Library
        private set

    private val libraryState = MutableStateFlow(LibraryState())
    val libraryFlow: StateFlow<LibraryState> = libraryState

    val syncStatus = MutableStateFlow(SyncStatus())

    override fun onCreate() {
        super.onCreate()
        instance = this
        store = SyncStore(File(filesDir, "sync"))
        library = Library(store)
        reloadLibrary()
    }

    fun reloadLibrary() {
        libraryState.value = LibraryState(library.books().sortedBy { it.info.caption.lowercase() }, library.lists())
    }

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
