// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android.ui

import android.text.format.DateUtils
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import org.comicrack.android.ComicRackApp
import org.comicrack.android.SyncService
import java.net.Inet4Address
import java.net.NetworkInterface

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(onClose: () -> Unit) {
    val app = ComicRackApp.instance
    val context = LocalContext.current
    val sync by app.syncStatus.collectAsStateWithLifecycle()
    var name by remember { mutableStateOf(app.deviceName) }
    var desktop by remember { mutableStateOf(app.desktopAddress) }
    var autostart by remember { mutableStateOf(app.startServerOnLaunch) }
    val phoneAddress = remember { localAddress() }

    Scaffold(topBar = {
        TopAppBar(
            title = { Text("Sync settings") },
            navigationIcon = { IconButton(onClick = onClose) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") } },
        )
    }) { padding ->
        Column(
            Modifier.fillMaxSize().padding(padding).padding(16.dp).verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text("Status", style = MaterialTheme.typography.titleMedium)
            Text(
                buildString {
                    append(if (sync.serverRunning) "Ready to sync" else "Sync is off")
                    if (sync.message.isNotEmpty()) append(" · ").append(sync.message)
                    if (sync.paired) append("\nPaired with ComicRack").append(sync.desktop?.let { " at $it" } ?: "")
                    if (sync.lastSync > 0) append("\nLast sync ").append(DateUtils.getRelativeTimeSpanString(sync.lastSync))
                    append("\nThis phone's address: ").append(phoneAddress ?: "not on Wi-Fi")
                }
            )
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = { SyncService.start(context, SyncService.ACTION_SYNC_NOW) }) { Text("Sync now") }
                if (sync.syncing) OutlinedButton(onClick = { SyncService.start(context, SyncService.ACTION_ABORT) }) { Text("Stop sync") }
                else if (sync.serverRunning) OutlinedButton(onClick = { SyncService.stop(context) }) { Text("Turn sync off") }
                else OutlinedButton(onClick = { SyncService.start(context) }) { Text("Turn sync on") }
            }
            HorizontalDivider()
            OutlinedTextField(
                value = name, onValueChange = { name = it },
                label = { Text("Phone name shown in ComicRack") }, singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
            OutlinedTextField(
                value = desktop, onValueChange = { desktop = it },
                label = { Text("PC address (optional)") }, singleLine = true,
                supportingText = { Text("Only needed if the PC doesn't find the phone, for example 192.168.1.20. In ComicRack you can also enter the phone's address in Preferences › Advanced › Wireless Setup.") },
                modifier = Modifier.fillMaxWidth(),
            )
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("Turn sync on when the app opens", modifier = Modifier.weight(1f))
                Switch(checked = autostart, onCheckedChange = { autostart = it })
            }
            Button(onClick = {
                app.deviceName = name
                app.desktopAddress = desktop
                app.startServerOnLaunch = autostart
                onClose()
            }) { Text("Save") }
            HorizontalDivider()
            Text("How to sync", style = MaterialTheme.typography.titleMedium)
            Text(
                "1. Connect the phone and the PC to the same Wi-Fi network.\n" +
                    "2. In ComicRack on the PC, open Edit › Devices and add \"${app.deviceName}\".\n" +
                    "3. Choose which lists to put on the phone.\n" +
                    "4. Tap Sync now, or sync from ComicRack. Your reading progress, ratings and bookmarks go back to the PC at each sync."
            )
        }
    }
}

private fun localAddress(): String? = runCatching {
    NetworkInterface.getNetworkInterfaces().toList()
        .filter { it.isUp && !it.isLoopback }
        .flatMap { it.inetAddresses.toList() }
        .firstOrNull { it is Inet4Address && it.isSiteLocalAddress }?.hostAddress
}.getOrNull()
