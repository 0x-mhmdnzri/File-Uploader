using Compressor.Abstractions;
using Xunit;

namespace Compressor.Tests;

public class OptionsTests
{
    [Fact]
    public void Defaults_are_valid()
    {
        CompressionOptions.Default.Validate();
        DecompressionLimits.Default.Validate();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void Level_out_of_range_is_rejected(int level)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => (CompressionOptions.Default with { Level = level }).Validate());
    }

    [Fact]
    public void Tiny_memory_budget_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            (CompressionOptions.Default with { MemoryBudgetBytes = 1024 }).Validate());
    }

    [Theory]
    [InlineData(1024)]
    [InlineData(128 * 1024 * 1024)]
    public void Block_size_out_of_range_is_rejected(int blockSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            (CompressionOptions.Default with { BlockSize = blockSize }).Validate());
    }

    [Fact]
    public void Negative_limits_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecompressionLimits { MaxOutputBytes = -1 }.Validate());
    }

    [Fact]
    public void Decode_errors_carry_their_failure_kind()
    {
        Assert.Equal(DecodeFailure.Corrupt, DecodeErrors.GetFailure(DecodeErrors.Corrupt("x")));
        Assert.Equal(DecodeFailure.LimitExceeded, DecodeErrors.GetFailure(DecodeErrors.LimitExceeded("x")));
        Assert.Equal(DecodeFailure.Corrupt, DecodeErrors.GetFailure(new InvalidDataException("foreign")));
    }
}
