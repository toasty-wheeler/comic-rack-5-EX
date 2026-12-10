// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import org.w3c.dom.Element
import java.io.InputStream

/** A reading list from the desktop, with its books in reading order. */
data class ReadingList(val name: String, val description: String, val bookIds: List<String>)

/** Reads sync_information.xml, the lists the desktop synced and the books in each. */
object ReadingLists {
    fun parse(input: InputStream): List<ReadingList> {
        val root = SafeXml.parse(input.readBytes()).documentElement
        val lists = root.getElementsByTagName("List")
        return (0 until lists.length).mapNotNull { lists.item(it) as? Element }.map { list ->
            val ids = list.getElementsByTagName("Id")
            ReadingList(
                name = list.getAttribute("Name"),
                description = list.getElementsByTagName("Description").item(0)?.textContent?.trim() ?: "",
                bookIds = (0 until ids.length).map { ids.item(it).textContent.trim().lowercase() },
            )
        }
    }
}
