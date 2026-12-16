using FiftyCal.Core.Localization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SharpGen.Runtime;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FiftyCal.Stress.Workloads;

/// <summary>
/// Нагрузка видеокарты через Direct3D 11 compute (работает на любой видеокарте с DX11, без игр и драйверов CUDA).
/// <list type="bullet">
/// <item>ALU: миллион потоков гоняют цепочки FMA + целочисленный хеш. Повтор того же вызова обязан дать побитово
/// тот же результат, а целую часть процессор пересчитывает сам. Расхождение = ошибка вычислений GPU
/// (разгон ядра, андервольт, перегрев).</item>
/// <item>Видеопамять: до 40% VRAM заполняется шаблоном и проверяется на GPU. Расхождения = ошибки VRAM (разгон памяти).</item>
/// </list>
/// Выбирается самая производительная видеокарта (на ноутбуке — дискретная, а не встроенная).
/// Каждый вызов шейдера ограничен ~60 мс, чтобы Windows не приняла тест за зависание и не сбросила драйвер (TDR).
/// </summary>
public sealed class GpuWorkload : StressWorkload
{
    private const int GroupSize = 256;
    private readonly int _aluThreads;
    private readonly long _vramBudgetBytes;
    private readonly bool _useWarp;
    private long _aluChecks, _aluErrors, _vramErrors, _vramPasses;

    /// <param name="aluThreads">Потоков в одном вызове ALU (кратно 256).</param>
    /// <param name="vramBytes">Сколько видеопамяти проверять; null = 40% выделенной, не больше 4 ГБ.</param>
    /// <param name="useWarp">Программный рендер Windows (WARP): для тестов в CI без видеокарты.</param>
    public GpuWorkload(int aluThreads = 1 << 20, long? vramBytes = null, bool useWarp = false)
    {
        _aluThreads = Math.Max(GroupSize, aluThreads / GroupSize * GroupSize);
        _vramBudgetBytes = vramBytes ?? -1;
        _useWarp = useWarp;
        Device = L.T("видеокарта");
    }

    public override string Name => "GPU";

    public string? AdapterName { get; private set; }
    public long VramTestedBytes { get; private set; }
    public long AluErrors => Interlocked.Read(ref _aluErrors);
    public long VramErrors => Interlocked.Read(ref _vramErrors);
    public long VramPasses => Interlocked.Read(ref _vramPasses);
    public long AluChecks => Interlocked.Read(ref _aluChecks);
    public uint Iterations { get; private set; }

    public static bool IsSupported => OperatingSystem.IsWindows();

    public override Task RunAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            Failure = "the GPU test works only on Windows";
            return Task.CompletedTask;
        }
        return StartWorker(() => { if (OperatingSystem.IsWindows()) RunWindows(ct); }, "stress-gpu");
    }

    [SupportedOSPlatform("windows")]
    private void RunWindows(CancellationToken ct)
    {
        try
        {
            using var gpu = Session.Create(_useWarp, _aluThreads, _vramBudgetBytes);
            AdapterName = gpu.AdapterName;
            VramTestedBytes = gpu.VramBytes;
            Device = L.F("{0}, VRAM под проверкой {1} МБ", gpu.AdapterName, gpu.VramBytes / (1024 * 1024));
            Loop(gpu, ct);
        }
        catch (Exception ex) when (ex is SharpGenException or COMException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            if (ex is SharpGenException sg && IsDeviceLost(sg.ResultCode.Code))
            {
                DeviceLost = true;
                Failure = FormattableString.Invariant($"the GPU driver was reset during the test (0x{sg.ResultCode.Code:X8}): the GPU is unstable under load or overheated");
            }
            else
            {
                Failure = "could not start the GPU workload: " + ex.Message;
            }
        }
    }

    /// <summary>DXGI_ERROR_DEVICE_REMOVED / HUNG / RESET / DRIVER_INTERNAL_ERROR.</summary>
    internal static bool IsDeviceLost(int hr) => unchecked((uint)hr) is 0x887A0005 or 0x887A0006 or 0x887A0007 or 0x887A0020;

    [SupportedOSPlatform("windows")]
    private void Loop(Session gpu, CancellationToken ct)
    {
        // Калибровка: длина цепочки, при которой один вызов ALU идёт 20–60 мс.
        uint iterations = 8;
        for (var attempt = 0; attempt < 16 && !ct.IsCancellationRequested; attempt++)
        {
            var ms = gpu.TimeAlu(iterations);
            if (ms >= 20 || iterations >= 1 << 16) break;
            iterations = ms < 5 ? iterations * 4 : iterations * 2;
        }
        while (iterations > 1 && gpu.TimeAlu(iterations) > 60) iterations /= 2;
        Iterations = iterations;

        var outCount = gpu.AluThreads;
        var reference = new uint[outCount * 2];
        var current = new uint[outCount * 2];
        gpu.RunAlu(iterations, 1);
        gpu.ReadAlu(reference);
        VerifyIntegerPart(reference, iterations, outCount, "reference run");

        uint pass = 0;
        var sw = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            // Видеопамять: записать шаблон во все буферы, между записью и проверкой — ALU-нагрузка.
            gpu.FillVram(pass);
            gpu.RunAlu(iterations, 4);
            var vramBad = gpu.VerifyVram(pass);
            if (vramBad > 0)
            {
                Interlocked.Add(ref _vramErrors, vramBad);
                ReportErrors(vramBad, FormattableString.Invariant($"VRAM: {vramBad} words did not match the written pattern on pass {pass + 1}"));
            }
            Interlocked.Increment(ref _vramPasses);
            AddChecks(1);

            gpu.ReadAlu(current);
            long bad = 0;
            var firstBad = -1;
            for (var i = 0; i < current.Length; i++)
                if (current[i] != reference[i])
                {
                    bad++;
                    if (firstBad < 0) firstBad = i;
                }
            Interlocked.Add(ref _aluChecks, outCount);
            AddChecks(1);
            if (bad > 0)
            {
                Interlocked.Add(ref _aluErrors, bad);
                ReportErrors(bad, FormattableString.Invariant($"GPU compute: {bad} of {current.Length} values differ from the reference ") +
                                  FormattableString.Invariant($"(thread {firstBad / 2}: 0x{current[firstBad]:X8} instead of 0x{reference[firstBad]:X8})"));
            }
            pass++;
            if (sw.Elapsed > TimeSpan.FromSeconds(1)) sw.Restart();
        }
    }

    /// <summary>Пересчитать целую часть для выборки потоков на CPU: эталон сам по себе не должен быть испорчен.</summary>
    private void VerifyIntegerPart(uint[] result, uint iterations, int count, string where)
    {
        var step = Math.Max(1, count / 64);
        for (var t = 0; t < count; t += step)
        {
            var expected = ExpectedHash((uint)t, iterations);
            if (result[t * 2] == expected) continue;
            Interlocked.Increment(ref _aluErrors);
            ReportErrors(1, FormattableString.Invariant($"GPU compute ({where}): thread {t} returned 0x{result[t * 2]:X8}, the CPU computed 0x{expected:X8}"));
        }
    }

    internal static uint Hash(uint x)
    {
        unchecked
        {
            x ^= x >> 16; x *= 0x7feb352du;
            x ^= x >> 15; x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }
    }

    internal static uint ExpectedHash(uint thread, uint iterations)
    {
        unchecked
        {
            var h = thread * 2654435761u + 12345u;
            for (uint i = 0; i < iterations; i++) h = Hash(h + i);
            return h;
        }
    }

    internal static string LoadShaderSource()
    {
        using var s = typeof(GpuWorkload).Assembly.GetManifestResourceStream("FiftyCal.Stress.GpuShader.hlsl")
                      ?? throw new InvalidOperationException("GpuShader.hlsl is missing from the build");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Params
    {
        public uint Iterations, Count, Pass, Stride;
    }

    /// <summary>Устройство, шейдеры и буферы. Всё освобождается в Dispose.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class Session : IDisposable
    {
        private const long ChunkBytes = 256L * 1024 * 1024;
        private readonly List<IDisposable> _owned = [];
        private ID3D11Device _device = null!;
        private ID3D11DeviceContext _ctx = null!;
        private ID3D11ComputeShader _alu = null!, _fill = null!, _verify = null!;
        private ID3D11Buffer _params = null!, _out = null!, _outStaging = null!, _err = null!, _errStaging = null!;
        private ID3D11UnorderedAccessView _outView = null!, _errView = null!;
        private readonly List<(ID3D11UnorderedAccessView View, uint Count)> _vram = [];
        private ID3D11Query _done = null!;

        public string AdapterName { get; private set; } = "";
        public long VramBytes { get; private set; }
        public int AluThreads { get; private set; }

        public static Session Create(bool warp, int aluThreads, long vramBudget)
        {
            var s = new Session();
            try
            {
                s.Init(warp, aluThreads, vramBudget);
                return s;
            }
            catch
            {
                s.Dispose();
                throw;
            }
        }

        private T Own<T>(T d) where T : IDisposable
        {
            _owned.Add(d);
            return d;
        }

        private void Init(bool warp, int aluThreads, long vramBudget)
        {
            FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
            long dedicated;
            if (warp)
            {
                D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.None, levels, out _device, out _ctx).CheckError();
                AdapterName = "Microsoft Basic Render Driver (WARP)";
                dedicated = 512L * 1024 * 1024;
            }
            else
            {
                using var adapter = PickAdapter() ?? throw new InvalidOperationException("no Direct3D 11 capable GPU found");
                var desc = adapter.Description1;
                AdapterName = desc.Description.Trim();
                dedicated = (long)desc.DedicatedVideoMemory;
                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.None, levels, out _device, out _ctx).CheckError();
            }
            Own(_ctx);
            Own(_device);

            var source = LoadShaderSource();
            _alu = Own(_device.CreateComputeShader(Compile(source, "alu").Span));
            _fill = Own(_device.CreateComputeShader(Compile(source, "fill").Span));
            _verify = Own(_device.CreateComputeShader(Compile(source, "verify").Span));

            _params = Own(_device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0)));

            AluThreads = aluThreads;
            var outBytes = (uint)(aluThreads * 8);
            _out = Own(_device.CreateBuffer(new BufferDescription(outBytes, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 8)));
            _outView = Own(_device.CreateUnorderedAccessView(_out, new UnorderedAccessViewDescription(_out, Format.Unknown, 0, (uint)aluThreads, BufferUnorderedAccessViewFlags.None)));
            _outStaging = Own(_device.CreateBuffer(new BufferDescription(outBytes, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)));

            _err = Own(_device.CreateBuffer(new BufferDescription(4, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4)));
            _errView = Own(_device.CreateUnorderedAccessView(_err, new UnorderedAccessViewDescription(_err, Format.Unknown, 0, 1, BufferUnorderedAccessViewFlags.None)));
            _errStaging = Own(_device.CreateBuffer(new BufferDescription(4, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)));

            // Видеопамять: блоки по 256 МБ (лимит одного ресурса D3D11 — от 128 МБ до 25% VRAM).
            var budget = vramBudget >= 0 ? vramBudget : Math.Min(dedicated * 4 / 10, 4L * 1024 * 1024 * 1024);
            budget = Math.Max(budget, 16L * 1024 * 1024);
            for (long got = 0; got < budget;)
            {
                var bytes = Math.Min(ChunkBytes, budget - got);
                bytes -= bytes % 4;
                try
                {
                    var buf = Own(_device.CreateBuffer(new BufferDescription((uint)bytes, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4)));
                    var view = Own(_device.CreateUnorderedAccessView(buf, new UnorderedAccessViewDescription(buf, Format.Unknown, 0, (uint)(bytes / 4), BufferUnorderedAccessViewFlags.None)));
                    _vram.Add((view, (uint)(bytes / 4)));
                    got += bytes;
                }
                catch (SharpGenException) when (_vram.Count > 0)
                {
                    break; // видеопамяти меньше, чем хотели: проверяем сколько дали
                }
            }
            VramBytes = _vram.Sum(v => (long)v.Count * 4);

            _done = Own(_device.CreateQuery(QueryType.Event));
        }

        private static IDXGIAdapter1? PickAdapter()
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            using (var f6 = factory.QueryInterfaceOrNull<IDXGIFactory6>())
            {
                if (f6 is not null)
                    for (uint i = 0; f6.EnumAdapterByGpuPreference(i, GpuPreference.HighPerformance, out IDXGIAdapter1? a).Success && a is not null; i++)
                    {
                        if ((a.Description1.Flags & AdapterFlags.Software) == 0) return a;
                        a.Dispose();
                    }
            }
            for (uint i = 0; factory.EnumAdapters1(i, out var a).Success; i++)
            {
                if ((a.Description1.Flags & AdapterFlags.Software) == 0) return a;
                a.Dispose();
            }
            return null;
        }

        private static ReadOnlyMemory<byte> Compile(string source, string entry)
        {
            var hr = Compiler.Compile(source, entry, "GpuShader.hlsl", "cs_5_0", out var blob, out var error);
            using (error)
            {
                if (hr.Failure || blob is null)
                    throw new InvalidOperationException($"shader {entry} failed to compile: {error?.AsString() ?? hr.ToString()}");
            }
            using (blob)
                return blob.AsBytes();
        }

        private void SetParams(uint iterations, uint count, uint pass, uint stride)
        {
            var p = new Params { Iterations = iterations, Count = count, Pass = pass, Stride = stride };
            _ctx.UpdateSubresource(in p, _params);
            _ctx.CSSetConstantBuffer(0, _params);
        }

        public void RunAlu(uint iterations, int times)
        {
            SetParams(iterations, 0, 0, 0);
            _ctx.CSSetShader(_alu);
            _ctx.CSSetUnorderedAccessView(0, _outView);
            for (var i = 0; i < times; i++) _ctx.Dispatch((uint)(AluThreads / GroupSize), 1, 1);
        }

        /// <summary>Время одного вызова ALU, мс (ждём завершения через event-запрос).</summary>
        public double TimeAlu(uint iterations)
        {
            WaitIdle();
            var sw = Stopwatch.StartNew();
            RunAlu(iterations, 1);
            WaitIdle();
            return sw.Elapsed.TotalMilliseconds;
        }

        private const uint VramGroups = 4096;

        public void FillVram(uint pass)
        {
            _ctx.CSSetShader(_fill);
            foreach (var (view, count) in _vram)
            {
                SetParams(0, count, pass, VramGroups * GroupSize);
                _ctx.CSSetUnorderedAccessView(1, view);
                _ctx.Dispatch(VramGroups, 1, 1);
            }
        }

        public long VerifyVram(uint pass)
        {
            uint zero = 0;
            _ctx.UpdateSubresource(in zero, _err);
            _ctx.CSSetShader(_verify);
            _ctx.CSSetUnorderedAccessView(2, _errView);
            foreach (var (view, count) in _vram)
            {
                SetParams(0, count, pass, VramGroups * GroupSize);
                _ctx.CSSetUnorderedAccessView(1, view);
                _ctx.Dispatch(VramGroups, 1, 1);
            }
            _ctx.CopyResource(_errStaging, _err);
            var map = _ctx.Map(_errStaging, MapMode.Read);
            try
            {
                return (uint)Marshal.ReadInt32(map.DataPointer);
            }
            finally
            {
                _ctx.Unmap(_errStaging);
            }
        }

        public void ReadAlu(uint[] into)
        {
            _ctx.CopyResource(_outStaging, _out);
            var map = _ctx.Map(_outStaging, MapMode.Read);
            try
            {
                unsafe
                {
                    new ReadOnlySpan<uint>((void*)map.DataPointer, into.Length).CopyTo(into);
                }
            }
            finally
            {
                _ctx.Unmap(_outStaging);
            }
        }

        private void WaitIdle()
        {
            _ctx.End(_done);
            _ctx.Flush();
            while (!_ctx.IsDataAvailable(_done)) Thread.Sleep(1);
            var reason = _device.DeviceRemovedReason;
            if (reason.Failure) throw new SharpGenException(reason);
        }

        public void Dispose()
        {
            if (_ctx is not null)
            {
                _ctx.ClearState();
                _ctx.Flush();
            }
            for (var i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
            _owned.Clear();
        }
    }
}
