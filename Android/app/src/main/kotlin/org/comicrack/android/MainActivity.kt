// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import org.comicrack.android.ui.BrowseScreen
import org.comicrack.android.ui.BrowseState
import org.comicrack.android.ui.LibraryScreen
import org.comicrack.android.ui.ReaderScreen
import org.comicrack.android.ui.SettingsScreen
import org.comicrack.android.ui.StreamReaderScreen
import org.comicrack.opds.OpdsCatalog
import org.comicrack.opds.OpdsEntry

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
        }
        if (ComicRackApp.instance.startServerOnLaunch) SyncService.start(this)
        setContent { App() }
    }

    override fun onResume() {
        super.onResume()
        ComicRackApp.instance.reloadLibrary()
    }
}

private val Orange = Color(0xFFE8681F)

@Composable
private fun App() {
    MaterialTheme(colorScheme = darkColorScheme(primary = Orange, secondary = Orange, tertiary = Orange)) {
        // simple screen state: the library, a book being read, the settings, or browsing
        var reading by rememberSaveable { mutableStateOf<String?>(null) }
        var settings by rememberSaveable { mutableStateOf(false) }
        var browsing by rememberSaveable { mutableStateOf(false) }
        var streaming by remember { mutableStateOf<Pair<OpdsCatalog, OpdsEntry>?>(null) }
        val browseState = remember { BrowseState() }
        when {
            streaming != null -> {
                BackHandler { streaming = null }
                StreamReaderScreen(streaming!!.first, streaming!!.second, onClose = { streaming = null })
            }
            reading != null -> {
                BackHandler { reading = null }
                ReaderScreen(bookFile = reading!!, onClose = { reading = null })
            }
            settings -> {
                BackHandler { settings = false }
                SettingsScreen(onClose = { settings = false })
            }
            // the folder being browsed is kept, so closing a book goes back to it
            browsing -> BrowseScreen(
                state = browseState,
                onClose = { browsing = false },
                onOpenBook = { reading = it },
                onStream = { catalog, entry -> streaming = catalog to entry },
            )
            else -> LibraryScreen(onOpen = { reading = it.file.path }, onSettings = { settings = true }, onBrowse = { browsing = true })
        }
    }
}
