using System.Runtime.InteropServices;

namespace FiftyCal.Stress.Workloads;

/// <summary>
/// Нагрузка RAM в духе memtest: занять большую часть свободной памяти блоками по 64 МБ, записать шаблон во все блоки,
/// затем прочитать и сверить каждое 64-битное слово. Между записью и проверкой данные лежат в памяти,
/// так ловятся и ошибки передачи (нестабильный XMP/EXPO, таймингов), и «забывчивые» ячейки.
/// Шаблоны чередуются: адрес, инверсия адреса, псевдослучайный, бегущая единица.
/// </summary>
public sealed class MemoryWorkload : StressWorkload
{
    public const int ChunkBytes = 64 * 1024 * 1024;
    private readonly long _targetBytes;
    private readonly int _threads;
    private readonly int _chunkBytes;
    private long _passes;

    /// <param name="targetBytes">Сколько занять. См. <see cref="ChooseTarget"/>.</param>
    public MemoryWorkload(long targetBytes, int threads = 0, int chunkBytes = ChunkBytes)
    {
        _chunkBytes = chunkBytes;
        _targetBytes = Math.Max(chunkBytes, targetBytes);
        _threads = threads > 0 ? threads : Math.Max(1, Environment.ProcessorCount / 2);
        Device = $"{_targetBytes / (1024 * 1024)} МБ, {_threads} потоков";
    }

    public override string Name => "RAM";

    /// <summary>Сколько полных проходов (запись + проверка всех блоков) выполнено.</summary>
    public long Passes => Interlocked.Read(ref _passes);

    /// <summary>Сколько реально удалось занять (если система не дала всё, тест идёт на меньшем объёме).</summary>
    public long AllocatedBytes { get; private set; }

    /// <summary>
    /// 70% свободной памяти, но не больше 60% всей и не меньше 256 МБ. Остальное остаётся Windows и игре в фоне,
    /// чтобы система не ушла в файл подкачки (тогда тест проверял бы диск, а не память).
    /// </summary>
    public static long ChooseTarget(double? totalGb, double? usedGb)
    {
        const double Gb = 1024d * 1024 * 1024;
        var total = totalGb is > 0 ? totalGb.Value * Gb : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var free = usedGb is { } u && totalGb is > 0 ? total - u * Gb : total * 0.5;
        var target = Math.Min(free * 0.7, total * 0.6);
        return (long)Math.Max(256 * 1024 * 1024d, target);
    }

    public override Task RunAsync(CancellationToken ct) => StartWorker(() => Run(ct), "stress-ram");

    private void Run(CancellationToken ct)
    {
        var chunks = new List<byte[]>();
        try
        {
            try
            {
                for (long got = 0; got < _targetBytes && !ct.IsCancellationRequested; got += _chunkBytes)
                    chunks.Add(GC.AllocateUninitializedArray<byte>(_chunkBytes));
            }
            catch (OutOfMemoryException)
            {
                // Берём сколько дали; если совсем мало — это уже само по себе находка.
            }
            AllocatedBytes = (long)chunks.Count * _chunkBytes;
            Device = $"{AllocatedBytes / (1024 * 1024)} МБ, {_threads} потоков";
            if (chunks.Count == 0)
            {
                Failure = "не удалось выделить память для теста";
                return;
            }

            var options = new ParallelOptions { MaxDegreeOfParallelism = _threads, CancellationToken = ct };
            for (ulong pass = 0; !ct.IsCancellationRequested; pass++)
            {
                var p = pass;
                Parallel.For(0, chunks.Count, options, i => Fill(chunks[i], i, p));
                if (AfterFill is { } hook) for (var i = 0; i < chunks.Count; i++) hook(chunks[i], i);
                Parallel.For(0, chunks.Count, options, i => Verify(chunks[i], i, p));
                Interlocked.Increment(ref _passes);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            chunks.Clear();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true); // вернуть память системе до следующего этапа
        }
    }

    internal static ulong Pattern(ulong pass, long chunk, long index)
    {
        var addr = ((ulong)chunk << 32) | (ulong)index;
        return (pass % 4) switch
        {
            0 => addr * 0x9E3779B97F4A7C15UL,
            1 => ~(addr * 0x9E3779B97F4A7C15UL),
            2 => CpuWorkload.XorShift(addr ^ (pass * 0xD1B54A32D192ED03UL) | 1),
            _ => 1UL << (int)((addr + pass) & 63),
        };
    }

    private static void Fill(byte[] chunk, int chunkIndex, ulong pass)
    {
        var words = MemoryMarshal.Cast<byte, ulong>(chunk.AsSpan());
        for (var i = 0; i < words.Length; i++) words[i] = Pattern(pass, chunkIndex, i);
    }

    private void Verify(byte[] chunk, int chunkIndex, ulong pass)
    {
        var words = MemoryMarshal.Cast<byte, ulong>(chunk.AsSpan());
        long bad = 0;
        string? first = null;
        for (var i = 0; i < words.Length; i++)
        {
            var expected = Pattern(pass, chunkIndex, i);
            var actual = words[i];
            if (actual == expected) continue;
            bad++;
            first ??= $"блок {chunkIndex}, смещение 0x{(long)i * 8:X}: прочитано 0x{actual:X16}, записано 0x{expected:X16} " +
                      $"(отличаются биты 0x{actual ^ expected:X16}), проход {pass + 1}";
        }
        AddChecks(words.Length);
        if (bad > 0) ReportErrors(bad, first!);
    }

    /// <summary>Для тестов: вызывается после записи шаблона, до проверки.</summary>
    internal Action<byte[], int>? AfterFill { get; set; }

    /// <summary>Для тестов: испортить слово, будто ячейка памяти сбойнула.</summary>
    internal static void Corrupt(byte[] chunk, int wordIndex) =>
        MemoryMarshal.Cast<byte, ulong>(chunk.AsSpan())[wordIndex] ^= 1UL << 17;
}
