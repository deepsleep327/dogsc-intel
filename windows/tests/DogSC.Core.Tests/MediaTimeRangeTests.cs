using DogSC.Core.Media;
using Xunit;

namespace DogSC.Core.Tests;

public class MediaTimeRangeTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, -1)]
    [InlineData(double.NaN, 1)]
    [InlineData(0, double.PositiveInfinity)]
    [InlineData(double.MaxValue, double.MaxValue)]
    public void TryCreate_拒绝非法区间(double start, double duration)
    {
        Assert.False(MediaTimeRange.TryCreate(start, duration, out _));
    }

    [Fact]
    public void TryCreate_保留起止与时长()
    {
        Assert.True(MediaTimeRange.TryCreate(1.5, 2.5, out MediaTimeRange range));
        Assert.Equal(1.5, range.Start);
        Assert.Equal(2.5, range.Duration);
        Assert.Equal(4.0, range.End);
    }

    [Theory]
    [InlineData(1.0, 10, 0)]
    [InlineData(2.5, 10, 5)]
    [InlineData(3.9, 10, 9)]
    [InlineData(3.0, 20, 13)]
    public void BucketIndex_映射到合法桶(double timestamp, int bucketCount, int expected)
    {
        Assert.True(MediaTimeRange.TryCreate(1.0, 3.0, out MediaTimeRange range));
        Assert.Equal(expected, range.BucketIndex(timestamp, bucketCount));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(4.0)]
    [InlineData(double.NaN)]
    public void BucketIndex_落在区间外返回空(double timestamp)
    {
        Assert.True(MediaTimeRange.TryCreate(1.0, 3.0, out MediaTimeRange range));
        Assert.Null(range.BucketIndex(timestamp, 20));
        Assert.Null(range.BucketIndex(2.0, 0));
    }
}
