using FiftyCal.Core.Localization;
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
        Device = L.F("{0} МБ, {1} потоков", _targetBytes / (1024 * 1024), _threads);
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

    /// <summary>
    /// Память берётся мимо сборщика мусора (NativeMemory): гигабайты массивов в куче .NET вызывали бы полные сборки,
    /// которые замораживают окно. Каждый поток (с минимальным приоритетом) гоняет свою долю блоков: запись, проверка.
    /// </summary>
    private unsafe void Run(CancellationToken ct)
    {
        var chunks = new List<IntPtr>();
        try
        {
            for (long got = 0; got < _targetBytes && !ct.IsCancellationRequested; got += _chunkBytes)
            {
                void* p;
                try { p = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)_chunkBytes); }
                catch (OutOfMemoryException) { break; } // берём сколько дали; если мало — это само по себе находка
                chunks.Add((IntPtr)p);
            }
            AllocatedBytes = (long)chunks.Count * _chunkBytes;
            var threads = Math.Max(1, Math.Min(_threads, chunks.Count));
            Device = L.F("{0} МБ, {1} потоков", AllocatedBytes / (1024 * 1024), threads);
            if (chunks.Count == 0)
            {
                Failure = "could not allocate memory for the test";
                return;
            }

            var passes = new long[threads];
            var workers = new Thread[threads];
            for (var t = 0; t < threads; t++)
            {
                var id = t;
                workers[t] = new Thread(() =>
                {
                    SetIdlePriority();
                    for (ulong pass = 0; !ct.IsCancellationRequested; pass++)
                    {
                        for (var i = id; i < chunks.Count && !ct.IsCancellationRequested; i += threads)
                            Fill(Words(chunks[i]), i, pass);
                        if (ct.IsCancellationRequested) break;
                        if (AfterFill is { } hook)
                            for (var i = id; i < chunks.Count; i += threads) hook(Words(chunks[i]), i);
                        for (var i = id; i < chunks.Count && !ct.IsCancellationRequested; i += threads)
                            Verify(Words(chunks[i]), i, pass);
                        if (!ct.IsCancellationRequested) Interlocked.Increment(ref passes[id]);
                        Volatile.Write(ref _passes, passes.Min());
                    }
                }) { IsBackground = true, Name = $"stress-ram-{t}" };
                workers[t].Start();
            }
            foreach (var w in workers) w.Join();
            Volatile.Write(ref _passes, passes.Min());
        }
        finally
        {
            foreach (var p in chunks) System.Runtime.InteropServices.NativeMemory.Free((void*)p);
            chunks.Clear();
        }
    }

    private unsafe Span<ulong> Words(IntPtr chunk) => new((void*)chunk, _chunkBytes / sizeof(ulong));

    /// <summary>Для тестов: вызывается после записи шаблона, до проверки.</summary>
    internal delegate void ChunkHook(Span<ulong> words, int chunk);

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

    private static void Fill(Span<ulong> words, int chunkIndex, ulong pass)
    {
        for (var i = 0; i < words.Length; i++) words[i] = Pattern(pass, chunkIndex, i);
    }

    private void Verify(Span<ulong> words, int chunkIndex, ulong pass)
    {
        long bad = 0;
        string? first = null;
        for (var i = 0; i < words.Length; i++)
        {
            var expected = Pattern(pass, chunkIndex, i);
            var actual = words[i];
            if (actual == expected) continue;
            bad++;
            first ??= FormattableString.Invariant($"block {chunkIndex}, offset 0x{(long)i * 8:X}: read 0x{actual:X16}, wrote 0x{expected:X16} ") +
                      FormattableString.Invariant($"(differing bits 0x{actual ^ expected:X16}), pass {pass + 1}");
        }
        AddChecks(words.Length);
        if (bad > 0) ReportErrors(bad, first!);
    }

    internal ChunkHook? AfterFill { get; set; }

    /// <summary>Для тестов: испортить слово, будто ячейка памяти сбойнула.</summary>
    internal static void Corrupt(Span<ulong> words, int wordIndex) => words[wordIndex] ^= 1UL << 17;
}
