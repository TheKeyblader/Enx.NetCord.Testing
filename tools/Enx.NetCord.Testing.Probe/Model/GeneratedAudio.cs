using System.Buffers.Binary;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>Audio files the tool generates: no file is read from the disk or committed.</summary>
internal static class GeneratedAudio
{
    private const uint Serial = 0x50524F42;

    /// <summary>
    /// A mono Ogg Opus stream of one silent packet of 20 ms: the identification header, the comment header and one audio page
    /// (RFC 7845), the container the clients upload for a voice message.
    /// </summary>
    public static byte[] SilentOggOpus()
    {
        // OpusHead: version 1, 1 channel, no pre-skip, 48000 Hz, no gain, mapping family 0.
        byte[] head = [.. "OpusHead"u8, 1, 1, 0, 0, 0x80, 0xBB, 0, 0, 0, 0, 0];

        // OpusTags: the vendor "probe" and no user comment.
        byte[] tags = [.. "OpusTags"u8, 5, 0, 0, 0, .. "probe"u8, 0, 0, 0, 0];

        // One 20 ms CELT frame of silence.
        byte[] silence = [0xF8, 0xFF, 0xFE];

        return [.. Page(head, 0x02, 0, 0), .. Page(tags, 0x00, 0, 1), .. Page(silence, 0x04, 960, 2)];
    }

    // One Ogg page holding one packet shorter than 255 bytes (RFC 3533).
    private static byte[] Page(byte[] packet, byte type, long granule, uint sequence)
    {
        var page = new byte[28 + packet.Length];
        "OggS"u8.CopyTo(page);
        page[5] = type;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), Serial);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), sequence);
        page[26] = 1;
        page[27] = (byte)packet.Length;
        packet.CopyTo(page, 28);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), Checksum(page));
        return page;
    }

    // The CRC of Ogg: polynomial 0x04C11DB7, not reflected, initial value and final XOR zero.
    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        var crc = 0u;
        foreach (var value in data)
        {
            crc ^= (uint)value << 24;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
            }
        }

        return crc;
    }
}
