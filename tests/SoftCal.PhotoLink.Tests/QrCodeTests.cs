using AwesomeAssertions;
using Xunit;

namespace SoftCal.PhotoLink.Tests;

public sealed class QrCodeTests
{
    /// <summary>Version 4, level M, mask 3, the same modules as an independent encoder gives (the qrcode-terminal library
    /// that npm carries; all six versions and eight masks were compared with it, 96 codes, when this was written).</summary>
    private const string Text = "http://192.168.1.72:48620/07e5c3a18f6d4b2907e5c3a18f6d4b2907e5";

    private static readonly string[] Expected =
    [
        "111111101011101000010111101111111",
        "100000101011000010101011001000001",
        "101110100101111000011001101011101",
        "101110101100110101001000101011101",
        "101110100110000110011110101011101",
        "100000100011111000010010101000001",
        "111111101010101010101010101111111",
        "000000001101000111010000100000000",
        "101101110101001011011110101001011",
        "100100010100100010010101111101111",
        "010010101100000011101011111111001",
        "001001011001111100000000010101000",
        "100001101111100111110010010011000",
        "110111010010001101110100000001010",
        "100100101000111011110100010011000",
        "001000011010001100100100110000100",
        "111110110110000010010101101010100",
        "011100010010110110100001001011011",
        "100111100000000100000000100010110",
        "011111011011110001011010100110010",
        "000000100001100001111111110001110",
        "101100010111100000110111111000001",
        "001011100101111010000001100011011",
        "010011011000011010010000000111011",
        "100111111010100011101001111110011",
        "000000001001001101111001100011010",
        "111111101011001001011111101010010",
        "100000101101100010111110100010111",
        "101110100000000110000111111110101",
        "101110101100000110100110110001001",
        "101110101100001100101010111100000",
        "100000100100110101001000101011001",
        "111111101010101011011110011001100",
    ];

    [Fact]
    public void A_code_matches_an_independent_encoder()
    {
        var code = QrCode.Encode(Text, mask: 3);

        code.Version.Should().Be(4);
        Enumerable.Range(0, code.Size).Select(y => string.Concat(Enumerable.Range(0, code.Size).Select(x => code[x, y] ? '1' : '0')))
            .Should().Equal(Expected);
    }

    [Theory]
    [InlineData(14, 1)]
    [InlineData(15, 2)]
    [InlineData(62, 4)]
    [InlineData(63, 5)]
    [InlineData(106, 6)]
    public void The_smallest_version_that_holds_the_text_is_used(int length, int version) =>
        QrCode.Encode(new string('a', length)).Version.Should().Be(version);

    [Fact]
    public void Too_long_a_text_is_refused() =>
        FluentActions.Invoking(() => QrCode.Encode(new string('a', 107))).Should().Throw<ArgumentException>();
}
