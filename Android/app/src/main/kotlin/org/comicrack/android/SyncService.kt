// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.comicrack.sync.Discovery
import org.comicrack.sync.SyncListener
import org.comicrack.sync.SyncServer
import java.net.InetAddress

/**
 * Keeps the sync server running while the app is open or a sync is going on, and announces the
 * phone to desktops on the network every few seconds.
 */
class SyncService : Service() {
    private val app get() = ComicRackApp.instance
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var server: SyncServer? = null
    private var multicastLock: WifiManager.MulticastLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private val discovery = Discovery { app.identity().id }
    @Volatile private var desktopControl: Pair<InetAddress, Int>? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                stopSelf()
                return START_NOT_STICKY
            }
            ACTION_SYNC_NOW -> {
                startServer()
                scope.launch { requestSync() }
            }
            ACTION_ABORT -> server?.abortRequested?.set(true)
            else -> startServer()
        }
        return START_STICKY
    }

    private fun startServer() {
        createChannel()
        ServiceCompat.startForeground(
            this, NOTIFICATION_ID, notification(),
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC else 0
        )
        if (server?.isRunning == true) return
        val wifi = applicationContext.getSystemService(WifiManager::class.java)
        multicastLock = wifi.createMulticastLock("comicrack-sync").apply { setReferenceCounted(false); acquire() }
        @Suppress("DEPRECATION")
        wifiLock = wifi.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "comicrack-sync").apply { setReferenceCounted(false); acquire() }
        val s = SyncServer(app.store, { app.identity() }, listener)
        try {
            s.start()
            server = s
            app.syncStatus.update { it.copy(serverRunning = true, message = "Waiting for ComicRack") }
        } catch (e: Exception) {
            app.syncStatus.update { it.copy(serverRunning = false, message = "Can't start: ${e.message}") }
            return
        }
        scope.launch {
            while (isActive) {
                runCatching { discovery.announce() }
                delay(ANNOUNCE_INTERVAL)
            }
        }
        updateNotification()
    }

    private fun requestSync() {
        app.syncStatus.update { it.copy(message = "Asking ComicRack to sync") }
        runCatching { discovery.requestSyncByMulticast() }
        val known = desktopControl
        var sent = known != null && discovery.requestSync(known.first, known.second)
        val manual = app.desktopAddress
        if (!sent && manual.isNotEmpty()) {
            sent = runCatching { discovery.requestSync(InetAddress.getByName(manual)) }.getOrDefault(false)
        }
        if (!sent && known == null && manual.isEmpty()) {
            app.syncStatus.update { it.copy(message = "Sync requested. If nothing happens, enter the PC's address in Settings.") }
        } else if (!sent) {
            app.syncStatus.update { it.copy(message = "ComicRack didn't answer. Is it running, with this phone added in Devices?") }
        }
    }

    private val listener = object : SyncListener {
        override fun onSyncStarted(desktop: InetAddress, message: String) {
            desktop.hostAddress?.let { app.lastDesktop = it }
            app.syncStatus.update { it.copy(syncing = true, progress = 0, message = "Syncing with ${desktop.hostAddress}", desktop = desktop.hostAddress, paired = true) }
            updateNotification()
        }

        override fun onProgress(percent: Int) {
            app.syncStatus.update { it.copy(syncing = true, progress = percent) }
            updateNotification()
        }

        override fun onSyncCompleted(message: String) {
            app.syncStatus.update { it.copy(syncing = false, progress = 100, message = "Sync completed", lastSync = System.currentTimeMillis()) }
            app.reloadLibrary()
            updateNotification()
        }

        override fun onFilesChanged() {
            // also during a sync, so books show up as they arrive (and even if the sync never finishes)
            app.reloadLibrarySoon()
        }

        override fun onPaired(desktop: InetAddress) {
            desktop.hostAddress?.let { app.lastDesktop = it }
            app.syncStatus.update { it.copy(paired = true, desktop = desktop.hostAddress) }
        }

        override fun onDesktopAvailable(desktop: InetAddress, controlPort: Int) {
            desktopControl = desktop to controlPort
            app.syncStatus.update { it.copy(desktop = desktop.hostAddress) }
        }
    }

    override fun onDestroy() {
        scope.cancel()
        server?.stop()
        server = null
        multicastLock?.release()
        wifiLock?.release()
        app.syncStatus.update { it.copy(serverRunning = false, syncing = false, message = "Sync is off") }
        super.onDestroy()
    }

    private fun createChannel() {
        val manager = getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(NotificationChannel(CHANNEL, "Sync", NotificationManager.IMPORTANCE_LOW))
    }

    private fun notification(): Notification {
        val status = app.syncStatus.value
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val stop = PendingIntent.getService(this, 1, Intent(this, SyncService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE)
        return NotificationCompat.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(if (status.syncing) "Syncing with ComicRack" else "Ready to sync with ComicRack")
            .setContentText(status.message)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(open)
            .apply { if (status.syncing) setProgress(100, status.progress, false) }
            .addAction(0, "Stop", stop)
            .build()
    }

    private fun updateNotification() {
        getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, notification())
    }

    companion object {
        private const val CHANNEL = "sync"
        private const val NOTIFICATION_ID = 1
        private const val ANNOUNCE_INTERVAL = 10_000L
        const val ACTION_STOP = "stop"
        const val ACTION_SYNC_NOW = "sync"
        const val ACTION_ABORT = "abort"

        fun start(context: Context, action: String? = null) {
            ContextCompat.startForegroundService(context, Intent(context, SyncService::class.java).setAction(action))
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, SyncService::class.java))
        }
    }
}
