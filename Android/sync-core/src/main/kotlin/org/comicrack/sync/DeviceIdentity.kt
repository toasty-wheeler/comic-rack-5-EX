// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.security.MessageDigest
import java.util.Locale

/**
 * What the phone tells the desktop about itself, in the comicrack.ini marker file. The desktop
 * refuses the device unless Hash matches Model, Manufacturer, Serial, Edition and Version, and the
 * screen size and DPI are set.
 */
data class DeviceIdentity(
    /** A random id chosen on first start and kept: the desktop pairs devices by it. */
    val id: String,
    val name: String,
    val model: String,
    val manufacturer: String,
    /** Any stable value; Android no longer lets apps read the real serial number. */
    val serial: String,
    val screenWidth: Int,
    val screenHeight: Int,
    val xdpi: Float,
    val ydpi: Float,
    val webp: Boolean = true,
    val version: Int = Protocol.APP_VERSION,
    val edition: String = Protocol.EDITION,
) {
    val hash: String
        get() {
            val digest = MessageDigest.getInstance("SHA-1")
                .digest((model + manufacturer + serial + edition + version).toByteArray(Charsets.UTF_8))
            // ComicRack formats each byte with {0:x}: no leading zero
            return digest.joinToString("") { Integer.toHexString(it.toInt() and 0xff) }
        }

    fun toIni(): String = buildString {
        fun line(key: String, value: Any) = append(key).append('=').append(clean(value.toString())).append("\r\n")
        line("Name", name)
        line("Model", model)
        line("Manufacturer", manufacturer)
        line("Serial", serial)
        line("ID", id)
        line("Version", version)
        line("Edition", edition)
        line("Hash", hash)
        line(
            "Screen",
            String.format(Locale.ROOT, "%d,%d,%.2f,%.2f", screenWidth, screenHeight, xdpi.coerceAtLeast(1f), ydpi.coerceAtLeast(1f))
        )
        line("Capabilities", if (webp) "WEBP" else "")
    }

    private fun clean(value: String) = value.replace('\r', ' ').replace('\n', ' ').trim()
}
