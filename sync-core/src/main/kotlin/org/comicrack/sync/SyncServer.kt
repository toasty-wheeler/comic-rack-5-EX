// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/** What the server reports while the desktop syncs. Called on the server's threads. */
interface SyncListener {
    fun onSyncStarted(desktop: InetAddress, message: String) {}
    fun onProgress(percent: Int) {}
    fun onSyncCompleted(message: String) {}
    /** A file changed: the library should be read again. */
    fun onFilesChanged() {}
    /** The desktop answered an announcement: it has this phone paired. */
    fun onPaired(desktop: InetAddress) {}
    /** The desktop told us the port it takes sync requests on. */
    fun onDesktopAvailable(desktop: InetAddress, controlPort: Int) {}
    fun onError(error: Throwable) {}
}

/**
 * Answers the desktop's sync commands for one [SyncStore]. Only connections from the local network
 * (private, link-local or loopback addresses) are accepted: the protocol has no password, so it
 * must never be reachable from the internet.
 */
class SyncServer(
    private val store: SyncStore,
    private val identity: () -> DeviceIdentity,
    private val listener: SyncListener,
    private val port: Int = Protocol.DEVICE_PORT,
    private val bindAddress: InetAddress? = null,
) {
    private val running = AtomicBoolean(false)
    private var serverSocket: ServerSocket? = null
    private var executor: ExecutorService? = null

    /** Set to make the desktop stop the sync at its next progress check. */
    val abortRequested = AtomicBoolean(false)

    val isRunning: Boolean get() = running.get()

    val localPort: Int get() = serverSocket?.localPort ?: -1

    @Synchronized
    fun start() {
        if (running.get()) return
        writeMarker()
        val socket = ServerSocket()
        socket.reuseAddress = true
        socket.bind(InetSocketAddress(bindAddress, port))
        serverSocket = socket
        val pool = Executors.newCachedThreadPool { r -> Thread(r, "sync-connection").apply { isDaemon = true } }
        executor = pool
        running.set(true)
        Thread({ acceptLoop(socket, pool) }, "sync-server").apply { isDaemon = true }.start()
    }

    @Synchronized
    fun stop() {
        running.set(false)
        try {
            serverSocket?.close()
        } catch (_: IOException) {
        }
        serverSocket = null
        executor?.shutdownNow()
        executor = null
    }

    /** The marker is what the desktop reads first; it must always describe this phone. */
    fun writeMarker() {
        store.writeText(SyncStore.MARKER_FILE, identity().toIni())
    }

    private fun acceptLoop(socket: ServerSocket, pool: ExecutorService) {
        while (running.get()) {
            val client = try {
                socket.accept()
            } catch (e: SocketException) {
                break
            } catch (e: IOException) {
                listener.onError(e)
                continue
            }
            if (!isLocalNetwork(client.inetAddress)) {
                client.close()
                continue
            }
            try {
                pool.execute { handle(client) }
            } catch (e: Exception) {
                client.close()
            }
        }
    }

    private fun handle(client: Socket) {
        client.use { socket ->
            socket.soTimeout = 60_000
            socket.tcpNoDelay = true
            val input = DataInputStream(BufferedInputStream(socket.getInputStream()))
            val output = DataOutputStream(BufferedOutputStream(socket.getOutputStream()))
            try {
                // The desktop sends one command per connection, but nothing stops it sending more
                while (true) {
                    val command = input.read()
                    if (command < 0) break
                    handleCommand(command, socket.inetAddress, input, output)
                    output.flush()
                }
            } catch (_: EOFException) {
            } catch (_: SocketException) {
            } catch (e: IOException) {
                listener.onError(e)
            }
        }
    }

    private fun handleCommand(command: Int, desktop: InetAddress, input: DataInputStream, output: DataOutputStream) {
        when (command) {
            Protocol.LIST_FILES -> Protocol.writeString(output, store.list().joinToString("\n"))
            Protocol.READ_FILE -> sendFile(output, Protocol.readString(input))
            Protocol.FREE_SPACE -> output.writeLong(store.freeSpace())
            Protocol.FILE_EXISTS -> Protocol.writeBool(output, store.exists(Protocol.readString(input)))
            Protocol.DELETE_FILE -> {
                val deleted = store.delete(Protocol.readString(input))
                Protocol.writeBool(output, deleted)
                if (deleted) listener.onFilesChanged()
            }
            Protocol.WRITE_FILE -> {
                val name = Protocol.readString(input)
                val length = input.readLong()
                val ok = try {
                    store.write(name, length, input)
                    true
                } catch (e: IOException) {
                    // the data is still on the wire: read past it so the answer is where the desktop expects it
                    skipFully(input, length)
                    listener.onError(e)
                    false
                }
                Protocol.writeBool(output, ok)
                if (ok) listener.onFilesChanged()
            }
            Protocol.START -> {
                abortRequested.set(false)
                listener.onSyncStarted(desktop, Protocol.readString(input))
            }
            Protocol.COMPLETED -> {
                listener.onSyncCompleted(Protocol.readString(input))
                listener.onFilesChanged()
            }
            Protocol.PROGRESS_UPDATE -> listener.onProgress(input.readUnsignedByte().coerceIn(0, 100))
            Protocol.INFO -> {
                input.readInt() // the desktop's sync version (1)
                Protocol.writeBool(output, true) // licensed
                output.writeInt(identity().version)
                Protocol.writeString(output, Protocol.COMPATIBLE_KEY)
                Protocol.writeBool(output, false)
            }
            Protocol.READ_MULTI_FILE -> {
                val count = input.readInt()
                if (count < 0 || count > Protocol.MAX_MULTI_FILES) throw IOException("Too many files: $count")
                val names = List(count) { Protocol.readString(input) }
                names.forEach { sendFile(output, it) }
            }
            Protocol.CHECK_ABORT -> Protocol.writeBool(output, abortRequested.get())
            Protocol.CLIENT_PONG -> listener.onPaired(desktop)
            Protocol.SERVER_AVAILABLE -> listener.onDesktopAvailable(desktop, input.readInt())
            else -> throw IOException("Unknown command $command")
        }
    }

    private fun sendFile(output: DataOutputStream, name: String) {
        val length = store.length(name)
        if (length < 0) {
            output.writeLong(0)
            return
        }
        output.writeLong(length)
        store.open(name)?.use { it.copyTo(output, 64 * 1024) }
    }

    private fun skipFully(input: DataInputStream, length: Long) {
        var left = length
        val buffer = ByteArray(64 * 1024)
        while (left > 0) {
            val n = input.read(buffer, 0, minOf(buffer.size.toLong(), left).toInt())
            if (n < 0) return
            left -= n
        }
    }

    companion object {
        fun isLocalNetwork(address: InetAddress): Boolean =
            address.isLoopbackAddress || address.isSiteLocalAddress || address.isLinkLocalAddress ||
                // IPv6 unique local addresses (fc00::/7) and IPv4 carrier-grade NAT (100.64.0.0/10, used by some hotspots)
                (address.address.size == 16 && (address.address[0].toInt() and 0xfe) == 0xfc) ||
                (address.address.size == 4 && address.address[0].toInt() == 100 && (address.address[1].toInt() and 0xc0) == 64)
    }
}
