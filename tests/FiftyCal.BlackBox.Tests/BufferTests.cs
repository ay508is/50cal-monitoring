namespace FiftyCal.BlackBox.Tests;

public sealed class BufferTests : IDisposable
{
    private readonly string _dir = TestData.TempDir();

    [Fact]
    public void RingKeepsNewestInOrder()
    {
        var ring = new RingBuffer<int>(3);
        for (var i = 1; i <= 5; i++) ring.Add(i);
        Assert.Equal(new[] { 3, 4, 5 }, ring.Snapshot());
        Assert.Equal(3, ring.Count);
    }

    [Fact]
    public void JournalRoundTripsSamples()
    {
        using (var j = new FlightJournal(_dir, 100, TimeSpan.Zero))
        {
            j.Append(TestData.Sample(0, gpuTemp: 61.5f));
            j.Append(TestData.Sample(1, gpuTemp: 62.5f));
        }

        var read = FlightJournal.ReadAll(_dir);
        Assert.Equal(2, read.Count);
        Assert.Equal(TestData.T0.AddSeconds(1), read[1].Timestamp);
        var gpu = read[1].Readings.Single(r => r.Identifier == "/gpu-nvidia/0/temperature/0");
        Assert.Equal(62.5f, gpu.Value);
        Assert.Equal("GpuNvidia", gpu.HardwareType);
        Assert.Equal("°C", gpu.Unit);
        // Null readings are not written.
        Assert.DoesNotContain(read[0].Readings, r => r.Identifier == "/amdcpu/0/clock/0");
    }

    [Fact]
    public void JournalKeepsAtMostTwoSegments()
    {
        using (var j = new FlightJournal(_dir, 10, TimeSpan.FromHours(1)))
            for (var i = 0; i < 55; i++) j.Append(TestData.Sample(i));

        Assert.Equal(2, Directory.GetFiles(_dir, "seg-*.jsonl").Length);
        var read = FlightJournal.ReadAll(_dir);
        Assert.Equal(15, read.Count); // segment 5 full (10) + segment 6 (5)
        Assert.Equal(TestData.T0.AddSeconds(54), read[^1].Timestamp);
    }

    [Fact]
    public void JournalIgnoresTornLastLine()
    {
        using (var j = new FlightJournal(_dir, 100, TimeSpan.Zero))
            for (var i = 0; i < 3; i++) j.Append(TestData.Sample(i));

        var file = Directory.GetFiles(_dir, "seg-*.jsonl").Single();
        File.AppendAllText(file, "{\"k\":\"m\",\"t\":\"2026-12-13T20:00:03+00:00\",\"v\":[[0,7");
        Assert.Equal(3, FlightJournal.ReadAll(_dir).Count);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}

public sealed class JournalFormatTests : IDisposable
{
    private readonly string _dir = TestData.TempDir();

    [Fact]
    public void JournalStoresUtcAndKeepsDuplicateIdsApart()
    {
        var local = new DateTimeOffset(2026, 12, 13, 22, 0, 0, TimeSpan.FromHours(1));
        var sample = new MetricSample(local, new[]
        {
            new SensorReading("GpuNvidia", "RTX 5070 Laptop", "Load", "GPU Bus", "/gpu-nvidia/0/load/3", 3, "%"),
            new SensorReading("GpuNvidia", "RTX 5070 Laptop", "Load", "GPU Memory", "/gpu-nvidia/0/load/3", 41, "%"),
        });
        using (var j = new FlightJournal(_dir, 10, TimeSpan.Zero)) j.Append(sample);

        var text = File.ReadAllText(Directory.GetFiles(_dir, "seg-*.jsonl").Single());
        Assert.Contains("2026-12-13T21:00:00.000Z", text);
        var read = FlightJournal.ReadAll(_dir).Single();
        Assert.Equal(local, read.Timestamp);
        Assert.Equal(3f, read.Readings.Single(r => r.SensorName == "GPU Bus").Value);
        Assert.Equal(41f, read.Readings.Single(r => r.SensorName == "GPU Memory").Value);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
