// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.IOException
import java.net.DatagramPacket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.MulticastSocket
import java.net.Socket

/**
 * Tells desktops on the network that this phone is there, and asks them to sync.
 *
 * Announcements go to ComicRack's multicast group. A desktop that has the phone paired answers with
 * CLIENT_PONG; one that doesn't lists the phone in its Devices dialog so it can be added. A sync
 * request goes to the multicast group and, when the desktop's address is known, straight to its
 * control port too, for networks that drop multicast.
 */
class Discovery(private val deviceId: () -> String) {

    fun announce() = sendMulticast("ComicRack:${deviceId()}")

    fun requestSyncByMulticast() = sendMulticast("ComicRack:${deviceId()}:Sync")

    /** Asks the desktop at [address] to sync. Without a known [port], tries the first ports ComicRack uses. */
    fun requestSync(address: InetAddress, port: Int? = null): Boolean {
        val ports = if (port != null) listOf(port) else (0 until 10).map { Protocol.FIRST_DESKTOP_CONTROL_PORT + it }
        val message = "ComicRack:${deviceId()}:Sync".toByteArray(Charsets.UTF_8)
        for (p in ports) {
            try {
                Socket().use { socket ->
                    socket.connect(InetSocketAddress(address, p), 1500)
                    socket.getOutputStream().apply {
                        write(message)
                        flush()
                    }
                }
                return true
            } catch (_: IOException) {
            }
        }
        return false
    }

    private fun sendMulticast(text: String) {
        val bytes = text.toByteArray(Charsets.UTF_8)
        MulticastSocket().use { socket ->
            socket.timeToLive = 4
            socket.send(DatagramPacket(bytes, bytes.size, InetAddress.getByName(Protocol.MULTICAST_GROUP), Protocol.DESKTOP_BROADCAST_PORT))
        }
    }
}
