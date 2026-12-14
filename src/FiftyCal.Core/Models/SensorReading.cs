namespace FiftyCal.Core.Models;

/// <summary>Одно показание одного сенсора в момент опроса.</summary>
/// <param name="HardwareType">Тип железа: Cpu, GpuNvidia, GpuAmd, Memory, Storage и т.д.</param>
/// <param name="HardwareName">Человекочитаемое имя устройства, например "AMD Ryzen 7 5800X".</param>
/// <param name="SensorType">Тип величины: Load, Temperature, Clock, Power, Fan...</param>
/// <param name="SensorName">Имя сенсора, например "CPU Total" или "GPU Core".</param>
/// <param name="Identifier">Стабильный идентификатор сенсора, например "/amdcpu/0/load/0".</param>
/// <param name="Value">Значение; null, если сенсор не отдал данные.</param>
/// <param name="Unit">Единица измерения: %, °C, MHz, W, RPM...</param>
public sealed record SensorReading(
    string HardwareType,
    string HardwareName,
    string SensorType,
    string SensorName,
    string Identifier,
    float? Value,
    string Unit);
