namespace PLCSimulator.Core.Data;

/// <summary>Modbus 四个数据区。</summary>
public enum DataArea
{
    Coil,              // 0x  线圈
    DiscreteInput,     // 1x  离散输入
    InputRegister,     // 3x  输入寄存器
    HoldingRegister,   // 4x  保持寄存器
}

/// <summary>
/// PLC 数据区：系统唯一状态源，独立于 UI 与通信层。
/// 单锁保护批量读写——单次操作微秒级，无竞争瓶颈。
/// </summary>
public sealed class PlcDataStore
{
    private readonly bool[] _coils;              // 0x  线圈（可读可写）
    private readonly bool[] _discreteInputs;     // 1x  离散输入（对主站只读，供"模拟传感器"用）
    private readonly ushort[] _inputRegisters;   // 3x  输入寄存器（对主站只读）
    private readonly ushort[] _holdingRegisters; // 4x  保持寄存器（可读可写）
    private readonly object _lock = new();

    /// <summary>创建数据区，各区大小默认 65536（Modbus 完整地址空间）。</summary>
    public PlcDataStore(
        int coilCount = 65536,
        int discreteInputCount = 65536,
        int inputRegisterCount = 65536,
        int holdingRegisterCount = 65536)
    {
        _coils = new bool[coilCount];
        _discreteInputs = new bool[discreteInputCount];
        _inputRegisters = new ushort[inputRegisterCount];
        _holdingRegisters = new ushort[holdingRegisterCount];
    }

    /// <summary>线圈（0x）区容量。</summary>
    public int CoilCount => _coils.Length;
    /// <summary>离散输入（1x）区容量。</summary>
    public int DiscreteInputCount => _discreteInputs.Length;
    /// <summary>输入寄存器（3x）区容量。</summary>
    public int InputRegisterCount => _inputRegisters.Length;
    /// <summary>保持寄存器（4x）区容量。</summary>
    public int HoldingRegisterCount => _holdingRegisters.Length;

    /// <summary>读取线圈（0x）区 [start, start+count) 的副本；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public bool[] ReadCoils(int start, int count)
    {
        CheckRange(_coils.Length, start, count, "线圈");
        var result = new bool[count];
        lock (_lock)
        {
            Array.Copy(_coils, start, result, 0, count);
        }
        return result;
    }

    /// <summary>读取离散输入（1x）区 [start, start+count) 的副本；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public bool[] ReadDiscreteInputs(int start, int count)
    {
        CheckRange(_discreteInputs.Length, start, count, "离散输入");
        var result = new bool[count];
        lock (_lock)
        {
            Array.Copy(_discreteInputs, start, result, 0, count);
        }
        return result;
    }

    /// <summary>读取输入寄存器（3x）区 [start, start+count) 的副本；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public ushort[] ReadInputRegisters(int start, int count)
    {
        CheckRange(_inputRegisters.Length, start, count, "输入寄存器");
        var result = new ushort[count];
        lock (_lock)
        {
            Array.Copy(_inputRegisters, start, result, 0, count);
        }
        return result;
    }

    /// <summary>读取保持寄存器（4x）区 [start, start+count) 的副本；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public ushort[] ReadHoldingRegisters(int start, int count)
    {
        CheckRange(_holdingRegisters.Length, start, count, "保持寄存器");
        var result = new ushort[count];
        lock (_lock)
        {
            Array.Copy(_holdingRegisters, start, result, 0, count);
        }
        return result;
    }

    /// <summary>写入单个线圈（0x）；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public void WriteCoil(int address, bool value)
    {
        CheckRange(_coils.Length, address, 1, "线圈");
        lock (_lock)
        {
            _coils[address] = value;
        }
    }

    /// <summary>写入单个离散输入（1x）：模拟传感器侧入口，主站协议不可写该区。</summary>
    public void WriteDiscreteInput(int address, bool value)
    {
        CheckRange(_discreteInputs.Length, address, 1, "离散输入");
        lock (_lock)
        {
            _discreteInputs[address] = value;
        }
    }

    /// <summary>写入单个输入寄存器（3x）：模拟传感器侧入口，主站协议不可写该区。</summary>
    public void WriteInputRegister(int address, ushort value)
    {
        CheckRange(_inputRegisters.Length, address, 1, "输入寄存器");
        lock (_lock)
        {
            _inputRegisters[address] = value;
        }
    }

    /// <summary>批量写入线圈（0x）区 [start, start+values.Length)；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public void WriteCoils(int start, bool[] values)
    {
        CheckRange(_coils.Length, start, values.Length, "线圈");
        lock (_lock)
        {
            Array.Copy(values, 0, _coils, start, values.Length);
        }
    }

    /// <summary>写入单个保持寄存器（4x）；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public void WriteRegister(int address, ushort value)
    {
        CheckRange(_holdingRegisters.Length, address, 1, "保持寄存器");
        lock (_lock)
        {
            _holdingRegisters[address] = value;
        }
    }

    /// <summary>批量写入保持寄存器（4x）区 [start, start+values.Length)；越界抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public void WriteRegisters(int start, ushort[] values)
    {
        CheckRange(_holdingRegisters.Length, start, values.Length, "保持寄存器");
        lock (_lock)
        {
            Array.Copy(values, 0, _holdingRegisters, start, values.Length);
        }
    }

    /// <summary>批量写入离散输入（1x）区 [start, start+values.Length)：模拟传感器侧入口。</summary>
    public void WriteDiscreteInputs(int start, bool[] values)
    {
        CheckRange(_discreteInputs.Length, start, values.Length, "离散输入");
        lock (_lock)
        {
            Array.Copy(values, 0, _discreteInputs, start, values.Length);
        }
    }

    /// <summary>批量写入输入寄存器（3x）区 [start, start+values.Length)：模拟传感器侧入口。</summary>
    public void WriteInputRegisters(int start, ushort[] values)
    {
        CheckRange(_inputRegisters.Length, start, values.Length, "输入寄存器");
        lock (_lock)
        {
            Array.Copy(values, 0, _inputRegisters, start, values.Length);
        }
    }

    /// <summary>复位：四区全部值清零。UI 走 200ms 轮询刷新，无逐地址变化通知。</summary>
    public void ResetAll()
    {
        lock (_lock)
        {
            Array.Clear(_coils);
            Array.Clear(_discreteInputs);
            Array.Clear(_inputRegisters);
            Array.Clear(_holdingRegisters);
        }
    }

    private static void CheckRange(int areaSize, int start, int count, string areaName)
    {
        if (start < 0 || count < 1 || start + count > areaSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(start), $"{areaName}访问越界：start={start}, count={count}, 区大小={areaSize}");
        }
    }
}
