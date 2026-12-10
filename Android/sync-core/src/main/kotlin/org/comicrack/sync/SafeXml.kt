// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import org.w3c.dom.Document
import java.io.IOException
import javax.xml.XMLConstants
import javax.xml.parsers.DocumentBuilderFactory

/**
 * Parses XML that came over the network. DTDs are refused outright, so no entity (external or
 * "billion laughs") can be expanded. The parser's own hardening features are used where they exist:
 * Android's parser doesn't support them, which is why the DOCTYPE check is done here too.
 */
internal object SafeXml {
    fun parse(bytes: ByteArray): Document {
        val head = String(bytes, 0, minOf(bytes.size, 64 * 1024), Charsets.UTF_8)
        if (head.contains("<!DOCTYPE", ignoreCase = true) || head.contains("<!ENTITY", ignoreCase = true)) {
            throw IOException("XML with a DTD is not accepted")
        }
        val factory = DocumentBuilderFactory.newInstance()
        runCatching { factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true) }
        runCatching { factory.setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, true) }
        runCatching { factory.setFeature("http://xml.org/sax/features/external-general-entities", false) }
        runCatching { factory.setFeature("http://xml.org/sax/features/external-parameter-entities", false) }
        factory.isExpandEntityReferences = false
        factory.isNamespaceAware = false
        return factory.newDocumentBuilder().parse(bytes.inputStream())
    }
}
