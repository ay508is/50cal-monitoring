using FiftyCal.Core.Localization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace FiftyCal.Stress.Workloads;

/// <summary>
/// Нагрузка CPU в духе Prime95/OCCT: на каждом логическом ядре крутится детерминированный блок
/// (векторные FMA по рабочему массиву в L2 + целочисленный хеш). Результат блока для каждого «зерна»
/// заранее посчитан на холодном процессоре; любое расхождение = ошибка вычислений (нестабильный разгон/андервольт,
/// нехватка напряжения на буст-частоте, перегрев).
/// </summary>
public sealed class CpuWorkload : StressWorkload
{
    private const int Seeds = 16;
    private readonly int _threads;
    private readonly int _scratchDoubles;
    private readonly int _rounds;
    private ulong[]? _reference;

    /// <param name="threads">0 = все логические ядра.</param>
    /// <param name="scratchKb">Рабочий массив одного потока: 256 КБ помещается в L2 и гоняет кэш.</param>
    public CpuWorkload(int threads = 0, int scratchKb = 256, int rounds = 24)
    {
        _threads = threads > 0 ? threads : Environment.ProcessorCount;
        _scratchDoubles = scratchKb * 1024 / sizeof(double);
        _rounds = rounds;
        var isa = Fma.IsSupported && Avx2.IsSupported ? "AVX2 + FMA" : Vector.IsHardwareAccelerated ? "SIMD" : L.T("скаляр");
        Device = L.F("{0} потоков, {1}", _threads, isa);
    }

    public override string Name => "CPU";

    public int Threads => _threads;

    /// <summary>Эталон считается один раз на одном потоке до начала нагрузки.</summary>
    public void PrepareReference()
    {
        if (_reference is not null) return;
        var scratch = new double[_scratchDoubles];
        var r = new ulong[Seeds];
        for (var s = 0; s < Seeds; s++) r[s] = RunBlock((ulong)s + 1, scratch, _rounds);
        _reference = r;
    }

    public override Task RunAsync(CancellationToken ct)
    {
        PrepareReference();
        var reference = _reference!;
        var workers = new Task[_threads];
        for (var i = 0; i < _threads; i++)
        {
            var id = i;
            workers[i] = StartWorker(() =>
            {
                var scratch = new double[_scratchDoubles];
                var seed = id % Seeds;
                while (!ct.IsCancellationRequested)
                {
                    var got = RunBlock((ulong)seed + 1, scratch, _rounds);
                    if (got != reference[seed])
                        ReportErrors(1, FormattableString.Invariant($"thread {id}, block {seed + 1}: result 0x{got:X16}, expected 0x{reference[seed]:X16}"));
                    AddChecks(1);
                    seed = (seed + 1) % Seeds;
                }
            }, $"stress-cpu-{id}");
        }
        return Task.WhenAll(workers);
    }

    /// <summary>
    /// Один блок: заполнить массив из зерна, несколько проходов FMA с перемешиванием соседей, свернуть в 64-битный хеш.
    /// Значения остаются в пределах [0, 2): без NaN/денормалов, результат строго детерминирован.
    /// </summary>
    internal static ulong RunBlock(ulong seed, double[] a, int rounds)
    {
        var x = seed * 0x9E3779B97F4A7C15UL;
        for (var i = 0; i < a.Length; i++)
        {
            x = XorShift(x);
            a[i] = (x >> 11) * (1.0 / (1UL << 53));
        }

        ulong h = seed;
        for (var r = 0; r < rounds; r++)
        {
            var mul = 0.999_999 - r * 1e-7;
            var add = 0.25 + r * 1e-6;
            if (Fma.IsSupported && Avx.IsSupported)
                RoundAvx(a, mul, add);
            else
                RoundScalar(a, mul, add);

            // Целочисленная часть: хеш по 1/16 массива (без векторов — отдельные исполнительные блоки).
            for (var i = r & 15; i < a.Length; i += 16)
            {
                h ^= (ulong)BitConverter.DoubleToInt64Bits(a[i]);
                h = XorShift(h * 0xBF58476D1CE4E5B9UL);
            }
        }
        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void RoundAvx(double[] a, double mul, double add)
    {
        var vm = Vector256.Create(mul);
        var va = Vector256.Create(add);
        var half = Vector256.Create(0.5);
        ref var start = ref a[0];
        var n = a.Length - a.Length % 16;
        for (var i = 0; i < n; i += 16)
        {
            // Четыре независимые цепочки FMA на итерацию: конвейер FMA занят полностью.
            var v0 = Vector256.LoadUnsafe(ref start, (nuint)i);
            var v1 = Vector256.LoadUnsafe(ref start, (nuint)i + 4);
            var v2 = Vector256.LoadUnsafe(ref start, (nuint)i + 8);
            var v3 = Vector256.LoadUnsafe(ref start, (nuint)i + 12);
            for (var k = 0; k < 8; k++)
            {
                v0 = Fma.MultiplyAdd(v0, vm, va); v1 = Fma.MultiplyAdd(v1, vm, va);
                v2 = Fma.MultiplyAdd(v2, vm, va); v3 = Fma.MultiplyAdd(v3, vm, va);
                v0 = Fma.MultiplyAddNegated(v0, half, v1); v1 = Fma.MultiplyAddNegated(v1, half, v2);
                v2 = Fma.MultiplyAddNegated(v2, half, v3); v3 = Fma.MultiplyAddNegated(v3, half, v0);
                v0 = Avx.And(v0, AbsMask); v1 = Avx.And(v1, AbsMask); v2 = Avx.And(v2, AbsMask); v3 = Avx.And(v3, AbsMask);
            }
            v0.StoreUnsafe(ref start, (nuint)i);
            v1.StoreUnsafe(ref start, (nuint)i + 4);
            v2.StoreUnsafe(ref start, (nuint)i + 8);
            v3.StoreUnsafe(ref start, (nuint)i + 12);
        }
        for (var i = n; i < a.Length; i++) a[i] = Math.Abs(Math.FusedMultiplyAdd(a[i], mul, add) - 0.5);
    }

    private static readonly Vector256<double> AbsMask = Vector256.Create(0x7FFFFFFFFFFFFFFFUL).AsDouble();

    /// <summary>Тот же расчёт без AVX: результат другой (другая схема), но так же детерминирован на этой машине.</summary>
    private static void RoundScalar(double[] a, double mul, double add)
    {
        for (var i = 0; i + 1 < a.Length; i += 2)
        {
            double x = a[i], y = a[i + 1];
            for (var k = 0; k < 8; k++)
            {
                x = Math.FusedMultiplyAdd(x, mul, add);
                y = Math.FusedMultiplyAdd(y, mul, add);
                x = Math.Abs(x - 0.5 * y);
                y = Math.Abs(y - 0.5 * x);
            }
            a[i] = x;
            a[i + 1] = y;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong XorShift(ulong x)
    {
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        return x;
    }
}
