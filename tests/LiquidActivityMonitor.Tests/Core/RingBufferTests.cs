using LiquidActivityMonitor.Core.Models;
using Xunit;

namespace LiquidActivityMonitor.Tests.Core;

public sealed class RingBufferTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-32)]
    public void Constructor_NonPositiveCapacity_ThrowsArgumentOutOfRangeException(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RingBuffer<double>(capacity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RingBuffer<double>(capacity, 0.0));
    }

    [Fact]
    public void Constructors_EmptyAndPrefill_InitializeExpectedCountAndValues()
    {
        var empty = new RingBuffer<double>(32);
        Assert.Equal(32, empty.Capacity);
        Assert.Equal(0, empty.Count);
        Assert.Empty(empty.Snapshot());

        var prefilled = new RingBuffer<double>(32, 0.0);
        Assert.Equal(32, prefilled.Capacity);
        Assert.Equal(32, prefilled.Count);
        IReadOnlyList<double> snapshot = prefilled.Snapshot();
        Assert.Equal(32, snapshot.Count);
        Assert.All(snapshot, v => Assert.Equal(0.0, v));
    }

    [Fact]
    public void Push_PartialFillAndWrapAround_EvictsOldestInFifoOrder()
    {
        var buffer = new RingBuffer<int>(32);

        buffer.Push(1);
        buffer.Push(2);
        buffer.Push(3);
        Assert.Equal(new[] { 1, 2, 3 }, buffer.Snapshot());

        for (int i = 4; i <= 40; i++)
        {
            buffer.Push(i);
        }

        Assert.Equal(32, buffer.Count);
        Assert.Equal(Enumerable.Range(9, 32).ToArray(), buffer.Snapshot());

        for (int i = 41; i <= 100; i++)
        {
            buffer.Push(i);
        }

        Assert.Equal(32, buffer.Count);
        Assert.Equal(Enumerable.Range(69, 32).ToArray(), buffer.Snapshot());
    }

    [Fact]
    public void ClearAndReset_UpdateCountAndContents()
    {
        var buffer = new RingBuffer<double>(32);
        for (int i = 1; i <= 10; i++)
        {
            buffer.Push(i);
        }

        buffer.Clear();
        Assert.Equal(0, buffer.Count);
        Assert.Empty(buffer.Snapshot());

        buffer.Reset(0.0);
        Assert.Equal(32, buffer.Count);
        Assert.All(buffer.Snapshot(), v => Assert.Equal(0.0, v));

        buffer.Push(42.0);
        IReadOnlyList<double> afterPush = buffer.Snapshot();
        Assert.Equal(32, afterPush.Count);
        Assert.Equal(0.0, afterPush[0]);
        Assert.Equal(42.0, afterPush[^1]);
    }

    [Fact]
    public void Snapshot_IsImmutableAcrossSubsequentMutations()
    {
        var buffer = new RingBuffer<int>(4);
        buffer.Push(10);
        buffer.Push(20);

        IReadOnlyList<int> snap1 = buffer.Snapshot();
        buffer.Push(30);
        buffer.Push(40);
        buffer.Push(50);

        Assert.Equal(new[] { 10, 20 }, snap1);
        Assert.Equal(new[] { 20, 30, 40, 50 }, buffer.Snapshot());
    }

    [Fact]
    public async Task ConcurrentWriterAndReaders_MaintainOrderedSnapshotsWithoutExceptions()
    {
        var buffer = new RingBuffer<int>(32, 0);
        using var cts = new CancellationTokenSource();
        const int totalItems = 10_000;

        Task writer = Task.Run(() =>
        {
            for (int i = 1; i <= totalItems; i++)
            {
                buffer.Push(i);
            }

            cts.Cancel();
        });

        Task[] readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                IReadOnlyList<int> snap = buffer.Snapshot();
                Assert.Equal(32, snap.Count);
                for (int i = 1; i < snap.Count; i++)
                {
                    Assert.True(snap[i] >= snap[i - 1], $"Out-of-order snapshot: {snap[i - 1]} then {snap[i]}");
                    if (snap[i - 1] > 0)
                    {
                        Assert.Equal(snap[i - 1] + 1, snap[i]);
                    }
                }
            }
        })).ToArray();

        await writer;
        await Task.WhenAll(readers);

        Assert.Equal(Enumerable.Range(totalItems - 31, 32).ToArray(), buffer.Snapshot());
    }
}
