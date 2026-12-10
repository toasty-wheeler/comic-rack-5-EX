// SPDX-License-Identifier: GPL-2.0-only
package org.comicrack.sync

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException

/**
 * The ComicRack desktop Wi-Fi sync protocol, as implemented by WirelessSyncProvider.cs in ComicRack.
 *
 * The phone is the server: the desktop connects to [DEVICE_PORT] once per command, sends a command
 * byte and its arguments and reads the answer. Integers are big-endian; strings are a 4-byte length
 * and UTF-8 bytes; file data is an 8-byte length and the bytes.
 */
object Protocol {
    const val DEVICE_PORT = 7614
    const val DESKTOP_BROADCAST_PORT = 7615
    const val FIRST_DESKTOP_CONTROL_PORT = 7620
    const val MULTICAST_GROUP = "224.34.123.90"

    const val LIST_FILES = 0
    const val READ_FILE = 1
    const val FREE_SPACE = 2
    const val FILE_EXISTS = 3
    const val DELETE_FILE = 4
    const val WRITE_FILE = 5
    const val START = 6
    const val COMPLETED = 7
    const val PROGRESS_UPDATE = 8
    const val INFO = 9
    const val READ_MULTI_FILE = 10
    const val CHECK_ABORT = 11
    const val CLIENT_PONG = 12
    const val SERVER_AVAILABLE = 13

    /** The edition the desktop expects for a full (unlimited) Android device. */
    const val EDITION = "Android Full"

    /** ComicRack accepts Android Full devices from this version on. */
    const val APP_VERSION = 200

    /**
     * The signing certificate the desktop accepts for community builds of the Android app (the
     * standard Android debug certificate, AndroidDebugKey in WirelessSyncProvider.cs). It's public:
     * it identifies the protocol, it doesn't authenticate anyone.
     */
    const val COMPATIBLE_KEY =
        "3082030d308201f5a0030201020204494d03a7300d06092a864886f70d01010b05003037310b30090603550406130255533110300e060355040a1307416e64726f6964311630140603550403130d416e64726f6964204465627567301e170d3135303732323134353830375a170d3435303731343134353830375a3037310b30090603550406130255533110300e060355040a1307416e64726f6964311630140603550403130d416e64726f696420446562756730820122300d06092a864886f70d01010105000382010f003082010a02820101009ebd1f327aa7fd9d5c556df9e09ce4d7f091b04ffe649bf0c286fcd7d2efb24c485f02b4518d08227285d1758f0e6ba44ec3d2dd16a53d34f790452c2b25166db2488ac8de275cbe575325a4f19a476e23cd0831e7b05bb728525500e516bb24b20444ce79ec5625cf5963e4b792f8c5017fc36b880b8b78750bdcace2d4e25aee155aab3a4bb1c1c9a539a73edfc1057d77080e85c9506b033ffc72efe2c418f91171b78899be0d9fb04e5befd57cae955d7a81aff4573362d74571bd84d8ca5502cf99ad3124a6dfe45428b38c50300af28c13006803feadfc3aed84027b5fc4d0350ff41612652368f49b49c0461ff845b9c1e1bea440df4f65805f582b150203010001a321301f301d0603551d0e0416041490edd92d5d54c07225eb32807acdd2bd57a169a4300d06092a864886f70d01010b050003820101000932afee5e88d0b1252c84d1d9b8533c5d57fbd0e4766c53ce0f6565e04fe06c4c23687e109d9e23569736f3ee2105c57630b3b66229d25d910293c3d615e81290e932ecf321cc59a2dbecb4acf89a811cd63f10611b01d546f2aea1a23f259bb7f4e833117396e2e62c28a331d5d9a3fb625e199438635dd65e2da46fd4687aea161e9a490a597e264573be8821e2f3e7826df68dfee333301d968d154636497e76851f838df16d9d428b390b5b19f7b6ddbdbb1e19395f349f169764f38c114a91eaa831195a8e2c6217d1ac385ca4f6301f385fe44bdb82bbf6cd64033cd54e334500cec523e6d5abcc3f6bed5538ad7830ec45a897b1752f3695063e4853"

    /** Longest string accepted from the desktop (file names, messages, file name lists). */
    const val MAX_STRING = 1 shl 20

    /** Most files the desktop may ask for in one READ_MULTI_FILE. */
    const val MAX_MULTI_FILES = 100_000

    fun readString(input: DataInputStream): String {
        val length = input.readInt()
        if (length < 0 || length > MAX_STRING) throw IOException("String too long: $length")
        val bytes = ByteArray(length)
        input.readFully(bytes)
        return String(bytes, Charsets.UTF_8)
    }

    fun writeString(output: DataOutputStream, text: String) {
        val bytes = text.toByteArray(Charsets.UTF_8)
        output.writeInt(bytes.size)
        output.write(bytes)
    }

    fun writeBool(output: DataOutputStream, value: Boolean) = output.writeByte(if (value) 1 else 0)
}
