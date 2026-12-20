using System.Text.Json;

namespace PLCSimulator.Core.Data;

/// <summary>快照稀疏条目：区地址与值（位区 0/1，字区实际值；仅记录非零项）。</summary>
public sealed class SparseEntry
{
    /// <summary>数据区内地址。</summary>
    public int Address { get; set; }
    /// <summary>点位值。</summary>
    public int Value { get; set; }
}

/// <summary>PLC 快照：四区非零值（稀疏）。</summary>
public sealed class PlcSnapshotDto
{
    /// <summary>线圈（0x）区非零条目。</summary>
    public List<SparseEntry> Coils { get; set; } = new();
    /// <summary>离散输入（1x）区非零条目。</summary>
    public List<SparseEntry> DiscreteInputs { get; set; } = new();
    /// <summary>输入寄存器（3x）区非零条目。</summary>
    public List<SparseEntry> InputRegisters { get; set; } = new();
    /// <summary>保持寄存器（4x）区非零条目。</summary>
    public List<SparseEntry> HoldingRegisters { get; set; } = new();
}

/// <summary>快照持久化：保存/恢复四区值。校验错误以文本返回调用方。</summary>
public static class SnapshotService
{
    private static readonly JsonSerializerOptions s_options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>捕获当前数据区为 JSON 文本。</summary>
    public static string Capture(PlcDataStore store)
    {
        var dto = new PlcSnapshotDto
        {
            Coils = CaptureBits(store.ReadCoils(0, store.CoilCount)),
            DiscreteInputs = CaptureBits(store.ReadDiscreteInputs(0, store.DiscreteInputCount)),
            InputRegisters = CaptureWords(store.ReadInputRegisters(0, store.InputRegisterCount)),
            HoldingRegisters = CaptureWords(store.ReadHoldingRegisters(0, store.HoldingRegisterCount)),
        };
        return JsonSerializer.Serialize(dto, s_options);
    }

    /// <summary>恢复快照到数据区：先将四区全部清零，再写入快照条目（全量还原语义）。旧快照附带的 rules 字段会被忽略。</summary>
    public static List<string> Apply(PlcDataStore store, string json)
    {
        var errors = new List<string>();
        PlcSnapshotDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<PlcSnapshotDto>(json, s_options);
            if (dto is null)
            {
                errors.Add("快照内容为空");
                return errors;
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"快照解析失败：{ex.Message}");
            return errors;
        }

        store.ResetAll();
        WriteBits(store, dto.Coils, store.CoilCount, (a, b) => store.WriteCoil(a, b));
        WriteBits(store, dto.DiscreteInputs, store.DiscreteInputCount, (a, b) => store.WriteDiscreteInput(a, b));
        WriteWords(store, dto.InputRegisters, store.InputRegisterCount, (a, w) => store.WriteInputRegister(a, w));
        WriteWords(store, dto.HoldingRegisters, store.HoldingRegisterCount, (a, w) => store.WriteRegister(a, w));
        return errors;
    }

    private static List<SparseEntry> CaptureBits(bool[] bits)
    {
        var entries = new List<SparseEntry>();
        for (int i = 0; i < bits.Length; i++)
        {
            if (bits[i])
            {
                entries.Add(new SparseEntry { Address = i, Value = 1 });
            }
        }
        return entries;
    }

    private static List<SparseEntry> CaptureWords(ushort[] words)
    {
        var entries = new List<SparseEntry>();
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i] != 0)
            {
                entries.Add(new SparseEntry { Address = i, Value = words[i] });
            }
        }
        return entries;
    }

    private static void WriteBits(PlcDataStore store, List<SparseEntry> entries, int areaSize,
        Action<int, bool> write)
    {
        foreach (var entry in entries)
        {
            if (entry.Address >= 0 && entry.Address < areaSize)
            {
                write(entry.Address, entry.Value != 0);
            }
        }
    }

    private static void WriteWords(PlcDataStore store, List<SparseEntry> entries, int areaSize,
        Action<int, ushort> write)
    {
        foreach (var entry in entries)
        {
            if (entry.Address >= 0 && entry.Address < areaSize)
            {
                write(entry.Address, (ushort)Math.Clamp(entry.Value, 0, 65535));
            }
        }
    }
}
