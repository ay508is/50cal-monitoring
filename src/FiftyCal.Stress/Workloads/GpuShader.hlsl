// Стресс видеокарты: ALU-нагрузка с проверяемым результатом + запись/проверка видеопамяти.
// Компилируется при запуске (d3dcompiler_47.dll есть в Windows 10/11).

cbuffer Params : register(b0)
{
    uint Iterations; // длина цепочки на поток (подбирается так, чтобы один вызов шёл 20–60 мс: без риска TDR)
    uint Count;      // элементов в буфере видеопамяти
    uint PassNo;     // номер прохода: меняет шаблон (имя Pass зарезервировано в fxc)
    uint Stride;     // сколько потоков в вызове (шаг цикла по буферу)
};

RWStructuredBuffer<uint2> Out : register(u0);
RWStructuredBuffer<uint>  Mem : register(u1);
RWStructuredBuffer<uint>  Err : register(u2);

// Тот же хеш повторён в GpuWorkload.Hash (C#): целую часть результата процессор пересчитывает и сверяет.
uint Hash(uint x)
{
    x ^= x >> 16; x *= 0x7feb352du;
    x ^= x >> 15; x *= 0x846ca68bu;
    x ^= x >> 16;
    return x;
}

uint Pattern(uint i, uint p)
{
    return Hash(i ^ (p * 0x9E3779B9u)) ^ ((p & 1u) != 0u ? 0xFFFFFFFFu : 0u);
}

[numthreads(256, 1, 1)]
void alu(uint3 id : SV_DispatchThreadID)
{
    uint h = id.x * 2654435761u + 12345u;
    float4 a = float4(id.x & 1023u, (id.x >> 10) & 1023u, 1, 2) * (1.0 / 1024.0);
    const float4 m = float4(0.9999, 0.99991, 0.99992, 0.99993);
    const float4 c = float4(0.0101, 0.0203, 0.0307, 0.0409);
    [loop]
    for (uint i = 0; i < Iterations; i++)
    {
        h = Hash(h + i);
        [unroll]
        for (int k = 0; k < 16; k++)
        {
            a = mad(a, m, c);
            a = frac(a * 1.0001 + a.yzwx * 0.0001);
        }
    }
    Out[id.x] = uint2(h, asuint(a.x + a.y + a.z + a.w));
}

[numthreads(256, 1, 1)]
void fill(uint3 id : SV_DispatchThreadID)
{
    for (uint i = id.x; i < Count; i += Stride)
        Mem[i] = Pattern(i, PassNo);
}

[numthreads(256, 1, 1)]
void verify(uint3 id : SV_DispatchThreadID)
{
    uint bad = 0;
    for (uint i = id.x; i < Count; i += Stride)
        if (Mem[i] != Pattern(i, PassNo)) bad++;
    if (bad != 0) InterlockedAdd(Err[0], bad);
}
