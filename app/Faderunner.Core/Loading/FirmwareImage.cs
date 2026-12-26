using System.Buffers.Binary;
using System.Text;

namespace Faderunner.Core.Loading;

/// <summary>What is wrong with a file that was meant to be firmware, in words for a person.</summary>
public sealed class FirmwareImageException(string message) : Exception(message);

/// <summary>
/// A firmware image as `make` leaves it in firmware/stm32/build/faderunner.bin. The layout is
/// firmware/stm32/src/fr_image.h's: the interrupt table, a header at offset 0xC0, the
/// program, and a CRC-32 of everything before it in the last four bytes. The loader makes
/// the same checks before it erases anything and again before it starts what it wrote;
/// they are made here first so that a wrong file never reaches the board.
/// </summary>
public sealed class FirmwareImage
{
    /// <summary>The bytes "FRFW".</summary>
    public const uint Magic = 0x57465246;

    /// <summary>The assembled controller board, STM32F072.</summary>
    public const uint BoardId = 0x00720001;

    public const int HeaderAt = 0xC0;
    public const int HeaderBytes = 32;
    private const int VersionBytes = 16;

    /// <summary>The table, the header, one instruction, the checksum.</summary>
    public const int MinBytes = HeaderAt + HeaderBytes + 4 + 4;

    private FirmwareImage(byte[] bytes, uint baseAddress, string version, uint checksum)
    {
        Bytes = bytes;
        BaseAddress = baseAddress;
        Version = version;
        Checksum = checksum;
    }

    /// <summary>The whole file, checksum included: what is sent.</summary>
    public byte[] Bytes { get; }

    /// <summary>The address in flash the image is built to run at.</summary>
    public uint BaseAddress { get; }

    /// <summary>What the firmware calls itself.</summary>
    public string Version { get; }

    public uint Checksum { get; }

    /// <summary>Takes a file's bytes for an image, or says why they are not one.</summary>
    public static FirmwareImage Parse(byte[] file)
    {
        if (file.Length < MinBytes)
        {
            throw new FirmwareImageException($"it is {file.Length} bytes, too short to be firmware");
        }
        ReadOnlySpan<byte> header = file.AsSpan(HeaderAt, HeaderBytes);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
        {
            // The loader and the firmware in one file have the firmware's header 16 KB in.
            const int LoaderBytes = 0x4000;
            if (file.Length >= LoaderBytes + HeaderAt + 4
                && BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(LoaderBytes + HeaderAt)) == Magic)
            {
                throw new FirmwareImageException(
                    "it is the loader and the firmware together, which is the file for make recover; faderunner.bin is the one to load");
            }
            throw new FirmwareImageException(
                "it has no faderunner header. Firmware built before the loader has none: build it again");
        }
        uint board = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (board != BoardId)
        {
            throw new FirmwareImageException($"it is built for board {board:X8}, and this is board {BoardId:X8}");
        }
        uint baseAddress = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        if (length == 0)
        {
            throw new FirmwareImageException(
                "it has no length or checksum yet: it is faderunner-raw.bin, and faderunner.bin is the one to load");
        }
        if (length != file.Length)
        {
            throw new FirmwareImageException($"its header says {length} bytes and the file is {file.Length}");
        }
        if (length % 4 != 0)
        {
            throw new FirmwareImageException($"its length, {length} bytes, is not whole words");
        }
        uint entry = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        if ((entry & 1) == 0 || entry < baseAddress + HeaderAt + HeaderBytes || entry >= baseAddress + length - 4)
        {
            throw new FirmwareImageException($"it would start at 0x{entry:X8}, which is not inside it");
        }
        uint checksum = Crc32.Compute(file.AsSpan(0, file.Length - 4));
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(file.Length - 4));
        if (checksum != stored)
        {
            throw new FirmwareImageException(
                $"its checksum is {stored:X8} and its bytes add up to {checksum:X8}: the file is damaged");
        }

        ReadOnlySpan<byte> text = header.Slice(16, VersionBytes);
        int end = 0;
        while (end < text.Length && text[end] is > 0x20 and < 0x7F && text[end] != (byte)',' && text[end] != (byte)'*')
        {
            end++;
        }
        return new FirmwareImage(file, baseAddress, Encoding.ASCII.GetString(text[..end]), checksum);
    }
}
