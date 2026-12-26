using System.Buffers.Binary;
using System.Text;
using Faderunner.Core.Loading;

namespace Faderunner.Core.Tests;

/// <summary>
/// What `--flash` makes of a file before anything is sent to a board. The layout is
/// firmware/stm32/src/fr_image.h's, and tools/fr_image.py writes it.
/// </summary>
public class FirmwareImageTests
{
    private static byte[] Good(int length = 0x2400) => LoaderClientTests.MakeImage(length, 41);

    [Fact]
    public void Crc32_matches_the_standard_check_value()
    {
        // The same check the firmware's own CRC-32 is held to, in test_loader.c.
        Assert.Equal(0xCBF43926u, Crc32.Compute(Encoding.ASCII.GetBytes("123456789")));
        Assert.Equal(0u, Crc32.Compute([]));
    }

    [Fact]
    public void A_whole_image_is_read()
    {
        byte[] file = Good();
        FirmwareImage image = FirmwareImage.Parse(file);

        Assert.Equal("0.2.0", image.Version);
        Assert.Equal(0x08004000u, image.BaseAddress);
        Assert.Same(file, image.Bytes);
        Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(file.Length - 4)), image.Checksum);
    }

    [Fact]
    public void The_header_is_where_the_firmware_puts_it()
    {
        // fr_image.h: "FRFW" at 0xC0, then the board, the address, the length, 16 bytes of version.
        byte[] file = Good(0x400);
        Assert.Equal("FRFW", Encoding.ASCII.GetString(file, 0xC0, 4));
        Assert.Equal(0x00720001u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0xC4)));
        Assert.Equal(0x08004000u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0xC8)));
        Assert.Equal(0x400u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0xCC)));
        Assert.Equal("0.2.0", Encoding.ASCII.GetString(file, 0xD0, 5));
    }

    [Fact]
    public void Every_bit_of_an_image_is_covered()
    {
        byte[] file = Good(0x200);
        for (int bit = 0; bit < file.Length * 8; bit++)
        {
            file[bit / 8] ^= (byte)(1 << (bit % 8));
            Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(file));
            file[bit / 8] ^= (byte)(1 << (bit % 8));
        }
        FirmwareImage.Parse(file);
    }

    [Fact]
    public void A_file_cut_short_is_refused()
    {
        byte[] file = Good();
        for (int length = 0; length < file.Length; length += 97)
        {
            Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(file[..length]));
        }
        Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse([.. file, 0, 0, 0, 0]));
    }

    public static TheoryData<string, string> WrongFiles => new()
    {
        { "nothing", "too short" },
        { "text", "no faderunner header" },
        { "before-the-loader", "no faderunner header" },
        { "loader-and-firmware", "make recover" },
        { "other-board", "built for board" },
        { "not-sealed", "faderunner-raw.bin" },
        { "wrong-length", "header says" },
        { "odd-length", "not whole words" },
        { "starts-outside", "not inside it" },
        { "damaged", "damaged" },
    };

    /// <summary>Each kind of wrong file, and that the reason given names what is wrong with it.</summary>
    [Theory]
    [MemberData(nameof(WrongFiles))]
    public void A_wrong_file_is_refused_with_its_reason(string kind, string reason)
    {
        byte[] file = Good();
        switch (kind)
        {
            case "nothing":
                file = [];
                break;
            case "text":
                file = Encoding.ASCII.GetBytes(new string('x', 4000));
                break;
            case "before-the-loader":
                // Firmware 0.1.0: it starts at the beginning of flash and has code where the header is looked for.
                new Random(1).NextBytes(file);
                BinaryPrimitives.WriteUInt32LittleEndian(file, 0x20003FF0);
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 0x08001235);
                break;
            case "loader-and-firmware":
                // build/faderunner-full.bin: 16 KB of loader, then the image.
                file = [.. Enumerable.Repeat((byte)0xA5, 0x4000), .. file];
                break;
            case "other-board":
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0xC4), 0x00010001);
                LoaderClientTests.Seal(file);
                break;
            case "not-sealed":
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0xCC), 0);
                break;
            case "wrong-length":
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0xCC), (uint)file.Length - 4);
                break;
            case "odd-length":
                file = [.. file, 0, 0];
                LoaderClientTests.Seal(file);
                break;
            case "starts-outside":
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 0x08000101);
                LoaderClientTests.Seal(file);
                break;
            case "damaged":
                file[^100] ^= 0x40;
                break;
        }

        var failure = Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(file));
        Assert.Contains(reason, failure.Message);
    }

    [Fact]
    public void A_version_that_fills_its_field_is_read_whole()
    {
        byte[] file = LoaderClientTests.MakeImage(0x400, 1, "0123456789abcdef");
        Assert.Equal("0123456789abcdef", FirmwareImage.Parse(file).Version);
    }
}
