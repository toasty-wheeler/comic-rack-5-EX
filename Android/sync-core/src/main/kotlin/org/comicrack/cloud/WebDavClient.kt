// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.cloud

import org.comicrack.sync.SafeXml
import org.w3c.dom.Element
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.InetSocketAddress
import java.net.Socket
import java.net.URI
import java.net.URL
import java.net.URLDecoder
import java.util.Base64
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

/** A WebDAV server the user added: Nextcloud, ownCloud, pCloud, Koofr, a NAS... */
data class WebDavServer(
    val id: String,
    val name: String,
    val url: String,
    val userName: String = "",
    val password: String = "",
)

data class RemoteItem(
    val name: String,
    /** The item's full address. */
    val url: String,
    val isFolder: Boolean,
    val size: Long,
)

/**
 * Lists folders and downloads files over WebDAV. The password is only sent to the server's own
 * address. Java's HttpURLConnection refuses PROPFIND, so listing uses a small HTTP/1.1 request of
 * its own; downloads use HttpURLConnection.
 */
class WebDavClient(val server: WebDavServer) {
    private val home: URI = URI(server.url.trim().let { if (it.endsWith("/")) it else "$it/" })

    val rootUrl: String get() = home.toString()

    fun list(folderUrl: String = rootUrl): List<RemoteItem> {
        val folder = URI(if (folderUrl.endsWith("/")) folderUrl else "$folderUrl/")
        checkSameServer(folder)
        val body = """<?xml version="1.0" encoding="utf-8"?>""" +
            """<d:propfind xmlns:d="DAV:"><d:prop><d:displayname/><d:resourcetype/><d:getcontentlength/></d:prop></d:propfind>"""
        val (code, bytes) = propfind(folder, body.toByteArray())
        when {
            code == 401 || code == 403 -> throw IOException(if (server.userName.isEmpty()) "This server needs a user name and password" else "Wrong user name or password")
            code != 207 && code !in 200..299 -> throw IOException("The server answered $code")
        }
        return parse(folder, bytes)
    }

    fun download(fileUrl: String, target: File, progress: (Float) -> Unit = {}) {
        val uri = URI(fileUrl)
        checkSameServer(uri)
        val conn = URL(uri.toASCIIString()).openConnection() as HttpURLConnection
        try {
            conn.connectTimeout = 15_000
            conn.readTimeout = 60_000
            conn.instanceFollowRedirects = false
            auth()?.let { conn.setRequestProperty("Authorization", it) }
            val code = conn.responseCode
            if (code !in 200..299) throw IOException("The server answered $code")
            val total = conn.contentLengthLong
            conn.inputStream.use { input -> copy(input, target, total, progress) }
        } finally {
            conn.disconnect()
        }
    }

    private fun auth(): String? = if (server.userName.isEmpty()) null
    else "Basic " + Base64.getEncoder().encodeToString("${server.userName}:${server.password}".toByteArray())

    private fun checkSameServer(uri: URI) {
        if (!uri.scheme.equals(home.scheme, true) || !uri.host.equals(home.host, true) || port(uri) != port(home)) {
            throw IOException("That address isn't on this server")
        }
    }

    private fun port(uri: URI) = if (uri.port >= 0) uri.port else if (uri.scheme.equals("https", true)) 443 else 80

    private fun propfind(uri: URI, body: ByteArray): Pair<Int, ByteArray> {
        val https = uri.scheme.equals("https", true)
        if (!https && !uri.scheme.equals("http", true)) throw IOException("Use an http:// or https:// address")
        val socket: Socket = if (https) {
            (SSLSocketFactory.getDefault().createSocket() as SSLSocket)
        } else Socket()
        socket.use { s ->
            s.connect(InetSocketAddress(uri.host, port(uri)), 15_000)
            s.soTimeout = 60_000
            val sock = if (https) {
                // connect first, then wrap so the timeout applies; check the certificate's host name
                val ssl = s as SSLSocket
                ssl.sslParameters = ssl.sslParameters.apply { endpointIdentificationAlgorithm = "HTTPS" }
                ssl.startHandshake()
                ssl
            } else s
            val path = uri.rawPath.ifEmpty { "/" } + (uri.rawQuery?.let { "?$it" } ?: "")
            val host = if (uri.port >= 0) "${uri.host}:${uri.port}" else uri.host
            val head = buildString {
                append("PROPFIND ").append(path).append(" HTTP/1.1\r\n")
                append("Host: ").append(host).append("\r\n")
                append("Depth: 1\r\n")
                append("User-Agent: ComicRack Reader\r\n")
                append("Content-Type: application/xml; charset=utf-8\r\n")
                append("Content-Length: ").append(body.size).append("\r\n")
                auth()?.let { append("Authorization: ").append(it).append("\r\n") }
                append("Connection: close\r\n\r\n")
            }
            val out = sock.getOutputStream()
            out.write(head.toByteArray(Charsets.ISO_8859_1))
            out.write(body)
            out.flush()
            val input = BufferedInputStream(sock.getInputStream())
            val status = readLine(input) ?: throw IOException("No answer from the server")
            val code = status.split(' ').getOrNull(1)?.toIntOrNull() ?: throw IOException("Not an HTTP answer")
            var length = -1L
            var chunked = false
            while (true) {
                val line = readLine(input) ?: break
                if (line.isEmpty()) break
                val name = line.substringBefore(':').trim().lowercase()
                val value = line.substringAfter(':').trim()
                if (name == "content-length") length = value.toLongOrNull() ?: -1
                if (name == "transfer-encoding" && value.contains("chunked", true)) chunked = true
            }
            val bytes = when {
                chunked -> readChunked(input)
                length >= 0 -> readExactly(input, length)
                else -> readAll(input)
            }
            return code to bytes
        }
    }

    companion object {
        private const val LIMIT = 32L * 1024 * 1024

        fun copy(input: InputStream, target: File, total: Long, progress: (Float) -> Unit) {
            val partial = File(target.path + ".part")
            partial.outputStream().use { out ->
                val buffer = ByteArray(64 * 1024)
                var done = 0L
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    out.write(buffer, 0, n)
                    done += n
                    if (total > 0) progress((done.toFloat() / total).coerceAtMost(1f))
                    if (Thread.interrupted()) throw InterruptedException()
                }
            }
            if (!partial.renameTo(target)) {
                partial.delete()
                throw IOException("Can't save ${target.name}")
            }
        }

        /** Reads a PROPFIND answer: every item in [folder] except the folder itself. */
        fun parse(folder: URI, bytes: ByteArray): List<RemoteItem> {
            val root = SafeXml.parse(bytes).documentElement
            val self = decodePath(folder.rawPath).trimEnd('/')
            return root.children("response").mapNotNull { response ->
                val href = response.children("href").firstOrNull()?.textContent?.trim() ?: return@mapNotNull null
                val url = folder.resolve(href.replace(" ", "%20"))
                if (decodePath(url.rawPath).trimEnd('/') == self) return@mapNotNull null
                // the first propstat with a 200 status holds the values
                val props = response.children("propstat")
                    .filter { ps -> ps.children("status").firstOrNull()?.textContent?.contains(" 200") != false }
                    .flatMap { it.children("prop") }
                val isFolder = props.flatMap { it.children("resourcetype") }.any { it.children("collection").isNotEmpty() }
                val size = props.flatMap { it.children("getcontentlength") }.firstOrNull()?.textContent?.trim()?.toLongOrNull() ?: 0
                val name = props.flatMap { it.children("displayname") }.firstOrNull()?.textContent?.trim()?.takeIf { it.isNotEmpty() }
                    ?: decodePath(url.rawPath).trimEnd('/').substringAfterLast('/')
                RemoteItem(name, url.toString(), isFolder, size)
            }.sortedWith(compareBy<RemoteItem> { !it.isFolder }.thenComparator { a, b -> naturalCompare(a.name, b.name) })
        }

        private fun naturalCompare(a: String, b: String) = org.comicrack.sync.ComicArchive.naturalCompare(a, b)

        private fun decodePath(path: String): String = URLDecoder.decode(path.replace("+", "%2B"), "UTF-8")

        private fun Element.children(local: String): List<Element> {
            val nodes = childNodes
            return (0 until nodes.length).mapNotNull { nodes.item(it) as? Element }.filter { it.tagName.substringAfter(':') == local }
        }

        private fun readLine(input: InputStream): String? {
            val out = ByteArrayOutputStream()
            while (true) {
                val b = input.read()
                if (b < 0) return if (out.size() == 0) null else out.toString("ISO-8859-1")
                if (b == '\n'.code) return out.toString("ISO-8859-1").trimEnd('\r')
                out.write(b)
                if (out.size() > 16 * 1024) throw IOException("Header line too long")
            }
        }

        private fun readExactly(input: InputStream, length: Long): ByteArray {
            if (length > LIMIT) throw IOException("The answer is too large")
            val bytes = ByteArray(length.toInt())
            var read = 0
            while (read < bytes.size) {
                val n = input.read(bytes, read, bytes.size - read)
                if (n < 0) throw IOException("The answer was cut off")
                read += n
            }
            return bytes
        }

        private fun readAll(input: InputStream): ByteArray {
            val out = ByteArrayOutputStream()
            val buffer = ByteArray(32 * 1024)
            while (true) {
                val n = input.read(buffer)
                if (n < 0) break
                out.write(buffer, 0, n)
                if (out.size() > LIMIT) throw IOException("The answer is too large")
            }
            return out.toByteArray()
        }

        private fun readChunked(input: InputStream): ByteArray {
            val out = ByteArrayOutputStream()
            while (true) {
                val line = readLine(input) ?: break
                val size = line.substringBefore(';').trim().toLongOrNull(16) ?: throw IOException("Bad chunk")
                if (size == 0L) break
                if (out.size() + size > LIMIT) throw IOException("The answer is too large")
                out.write(readExactly(input, size))
                readLine(input)
            }
            return out.toByteArray()
        }
    }
}
