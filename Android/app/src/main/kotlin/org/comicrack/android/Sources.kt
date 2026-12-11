// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.android

import android.content.SharedPreferences
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.comicrack.cloud.WebDavServer
import org.comicrack.opds.OpdsCatalog
import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

/** A folder picked with Android's folder picker: on the phone, an SD card, or a cloud app's. */
data class DeviceFolder(val id: String, val name: String, val uri: String)

data class SourceList(
    val catalogs: List<OpdsCatalog> = emptyList(),
    val servers: List<WebDavServer> = emptyList(),
    val folders: List<DeviceFolder> = emptyList(),
)

/**
 * The catalogs, WebDAV servers and folders the user added. Kept in the app's private settings,
 * passwords included: Android keeps those files out of other apps' reach, and backups are off.
 */
class Sources(private val prefs: SharedPreferences) {
    private val state = MutableStateFlow(load())
    val flow: StateFlow<SourceList> = state
    val current: SourceList get() = state.value

    fun newId(): String = UUID.randomUUID().toString()

    fun put(catalog: OpdsCatalog) = update { it.copy(catalogs = it.catalogs.filter { c -> c.id != catalog.id } + catalog) }
    fun put(server: WebDavServer) = update { it.copy(servers = it.servers.filter { s -> s.id != server.id } + server) }
    fun put(folder: DeviceFolder) = update { it.copy(folders = it.folders.filter { f -> f.id != folder.id && f.uri != folder.uri } + folder) }

    fun remove(id: String) = update { list ->
        SourceList(list.catalogs.filter { it.id != id }, list.servers.filter { it.id != id }, list.folders.filter { it.id != id })
    }

    private fun update(change: (SourceList) -> SourceList) {
        val next = change(state.value)
        state.value = next
        prefs.edit().putString(KEY, save(next).toString()).apply()
    }

    private fun load(): SourceList = runCatching {
        val json = JSONObject(prefs.getString(KEY, null) ?: return SourceList())
        SourceList(
            catalogs = json.optJSONArray("catalogs").objects().map {
                OpdsCatalog(it.getString("id"), it.getString("name"), it.getString("url"), it.optString("user"), it.optString("password"))
            },
            servers = json.optJSONArray("webdav").objects().map {
                WebDavServer(it.getString("id"), it.getString("name"), it.getString("url"), it.optString("user"), it.optString("password"))
            },
            folders = json.optJSONArray("folders").objects().map { DeviceFolder(it.getString("id"), it.getString("name"), it.getString("uri")) },
        )
    }.getOrDefault(SourceList())

    private fun save(list: SourceList) = JSONObject()
        .put("catalogs", JSONArray(list.catalogs.map {
            JSONObject().put("id", it.id).put("name", it.name).put("url", it.url).put("user", it.userName).put("password", it.password)
        }))
        .put("webdav", JSONArray(list.servers.map {
            JSONObject().put("id", it.id).put("name", it.name).put("url", it.url).put("user", it.userName).put("password", it.password)
        }))
        .put("folders", JSONArray(list.folders.map { JSONObject().put("id", it.id).put("name", it.name).put("uri", it.uri) }))

    private fun JSONArray?.objects(): List<JSONObject> = if (this == null) emptyList() else (0 until length()).map { getJSONObject(it) }

    companion object {
        private const val KEY = "sources"
        /** The port ComicRack's OPDS server uses unless it was changed. */
        const val COMICRACK_OPDS_PORT = 7630
    }
}
