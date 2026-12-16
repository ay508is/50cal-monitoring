using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Diagnostics;
using FiftyCal.Core.Models;
using FiftyCal.Core.Options;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FiftyCal.Sensors;

/// <summary>Источник показаний на базе LibreHardwareMonitorLib: CPU, GPU, RAM, материнка, диски и т.д.</summary>
public sealed class LibreHardwareSensorSource : ISensorSource
{
    private readonly MonitoringOptions _options;
    private readonly ILogger<LibreHardwareSensorSource> _logger;
    private readonly HashSet<string> _sensorTypes;
    private readonly UpdateVisitor _updateVisitor = new();
    private readonly WindowsCpuClock _windowsClock = new();
    private Computer? _computer;

    public LibreHardwareSensorSource(IOptions<MonitoringOptions> options, ILogger<LibreHardwareSensorSource> logger)
    {
        _options = options.Value;
        _logger = logger;
        _sensorTypes = new HashSet<string>(_options.SensorTypes, StringComparer.OrdinalIgnoreCase);
    }

    public void Open()
    {
        var hw = _options.Hardware;
        _computer = new Computer
        {
            IsCpuEnabled = hw.Cpu,
            IsGpuEnabled = hw.Gpu,
            IsMemoryEnabled = hw.Memory,
            IsMotherboardEnabled = hw.Motherboard,
            IsStorageEnabled = hw.Storage,
            IsNetworkEnabled = hw.Network,
            IsControllerEnabled = hw.Controller,
            IsPsuEnabled = hw.Psu,
            IsBatteryEnabled = hw.Battery,
        };
        _computer.Open();

        foreach (var hardware in _computer.Hardware)
            _logger.LogInformation("Найдено устройство: {Type} {Name}", hardware.HardwareType, hardware.Name);

        var caps = SystemCapabilities.Detect();
        _logger.LogInformation("Права администратора: {Elevated}, драйвер PawnIO: {PawnIo}",
            caps.IsElevated?.ToString() ?? "неизвестно", caps.PawnIoInstalled?.ToString() ?? "неизвестно");
        foreach (var gap in caps.Gaps())
            _logger.LogWarning("Пробел в данных: {Gap}", gap);
    }

    public MetricSample Read()
    {
        var computer = _computer ?? throw new InvalidOperationException("Сначала вызовите Open().");
        computer.Accept(_updateVisitor);

        var readings = new List<SensorReading>(128);
        foreach (var hardware in computer.Hardware)
            Collect(hardware, readings);

        AddWindowsClock(readings);

        // LHM иногда выдаёт двум сенсорам один id (RTX 5070: GPU Bus и GPU Memory = /gpu-nvidia/0/load/3).
        return new MetricSample(DateTimeOffset.UtcNow, SensorIds.MakeUnique(readings));
    }

    private void Collect(IHardware hardware, List<SensorReading> readings)
    {
        foreach (var sensor in hardware.Sensors)
        {
            var type = sensor.SensorType.ToString();
            if (_sensorTypes.Count > 0 && !_sensorTypes.Contains(type))
                continue;

            var value = sensor.Value;
            // Без драйвера PawnIO LHM отдаёт температуру CPU как 0. Реального 0 °C у CPU не бывает:
            // считаем это отсутствием данных, а не показанием.
            if (sensor.SensorType == SensorType.Temperature && hardware.HardwareType == HardwareType.Cpu && value is 0)
                value = null;

            readings.Add(new SensorReading(
                hardware.HardwareType.ToString(),
                hardware.Name,
                type,
                sensor.Name,
                sensor.Identifier.ToString(),
                value,
                SensorUnits.For(sensor.SensorType)));
        }

        foreach (var sub in hardware.SubHardware)
            Collect(sub, readings);
    }

    /// <summary>
    /// Частота по данным Windows (как в диспетчере задач). LHM читает частоты ядер через MSR: без драйвера PawnIO
    /// или на новых CPU, которых LHM не знает, их нет. Этот сенсор есть всегда, LiveSnapshotBuilder берёт его как запасной.
    /// </summary>
    private void AddWindowsClock(List<SensorReading> readings)
    {
        if (_windowsClock.Read() is not { } mhz) return;
        var cpu = readings.FirstOrDefault(x => x.HardwareType == "Cpu");
        readings.Add(new SensorReading("Cpu", cpu?.HardwareName ?? "CPU", "Clock", Core.Live.LiveSnapshotBuilder.WindowsEffectiveClockName,
            "/windows/cpu/clock/effective", mhz, "MHz"));
    }

    public void Dispose()
    {
        _windowsClock.Dispose();
        _computer?.Close();
        _computer = null;
    }

    /// <summary>Обновляет все устройства и их вложенные устройства перед чтением.</summary>
    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware)
                sub.Accept(this);
        }

        public void VisitSensor(ISensor sensor) { }

        public void VisitParameter(IParameter parameter) { }
    }
}
