using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

public class StartupApprovedCodecTests
{
    [Theory]
    [InlineData(0x02, true)]
    [InlineData(0x03, false)]
    [InlineData(0x06, true)]
    [InlineData(0x07, false)]
    [InlineData(0xFF, false)]
    public void The_low_bit_of_the_first_byte_controls_the_state(int status, bool enabled)
    {
        var value = new byte[12];
        value[0] = (byte)status;

        Assert.Equal(enabled, StartupApprovedCodec.IsEnabled(value));
    }

    [Fact]
    public void A_missing_value_is_enabled()
    {
        byte[]? value = null;

        Assert.True(StartupApprovedCodec.IsEnabled(value));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(11)]
    [InlineData(13)]
    public void A_value_with_the_wrong_length_is_enabled_and_left_intact(int length)
    {
        var value = new byte[length];
        value[0] = 0x03;
        var original = value.ToArray();

        Assert.True(StartupApprovedCodec.IsEnabled(value));
        Assert.Equal(original, value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Encoding_round_trips_and_writes_file_time_only_for_disabled_entries(bool enabled)
    {
        byte[] expected = enabled
            ? [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
            : [0x03, 0, 0, 0, 0x00, 0x80, 0x3E, 0xD5, 0xDE, 0xB1, 0x9D, 0x01];

        var value = StartupApprovedCodec.Encode(enabled, DateTime.UnixEpoch);

        Assert.Equal(expected, value);
        Assert.Equal(enabled, StartupApprovedCodec.IsEnabled(value));
    }
}
