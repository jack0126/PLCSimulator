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

    /// <summary>端口值变化通知：任一写入口写入值与原值不同时触发（写同值不触发），参数为 区、地址、新值
    /// （位区传 0/1，寄存器区为写入值）。在数据锁之外、写入者线程上同步执行；处理器应轻量快速返回
    /// （回调内阻塞会拖住写入方）。复位（ResetAll）不触发。注意：value 为触发时刻的写入值，多个写入者
    /// 并发交错时最后一次回调的 value 不保证等于数据区当前值，需要强一致请在回调内回读。</summary>
    public event Action<DataArea, int, ushort>? PortChanged;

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

    /// <summary>写入单个线圈（0x）；越界抛 <see cref="ArgumentOutOfRangeException"/>。值变化时触发 <see cref="PortChanged"/>。</summary>
    public void WriteCoil(int address, bool value)
    {
        CheckRange(_coils.Length, address, 1, "线圈");
        if (WriteSingle(_coils, address, value))
        {
            PortChanged?.Invoke(DataArea.Coil, address, value ? (ushort)1 : (ushort)0);
        }
    }

    /// <summary>写入单个离散输入（1x）：模拟传感器侧入口，主站协议不可写该区。值变化时触发 <see cref="PortChanged"/>。</summary>
    public void WriteDiscreteInput(int address, bool value)
    {
        CheckRange(_discreteInputs.Length, address, 1, "离散输入");
        if (WriteSingle(_discreteInputs, address, value))
        {
            PortChanged?.Invoke(DataArea.DiscreteInput, address, value ? (ushort)1 : (ushort)0);
        }
    }

    /// <summary>写入单个输入寄存器（3x）：模拟传感器侧入口，主站协议不可写该区。值变化时触发 <see cref="PortChanged"/>。</summary>
    public void WriteInputRegister(int address, ushort value)
    {
        CheckRange(_inputRegisters.Length, address, 1, "输入寄存器");
        if (WriteSingle(_inputRegisters, address, value))
        {
            PortChanged?.Invoke(DataArea.InputRegister, address, value);
        }
    }

    /// <summary>批量写入线圈（0x）区 [start, start+values.Length)；越界抛 <see cref="ArgumentOutOfRangeException"/>。
    /// 逐地址比对，值变化的地址逐个触发 <see cref="PortChanged"/>。</summary>
    public void WriteCoils(int start, bool[] values)
    {
        CheckRange(_coils.Length, start, values.Length, "线圈");
        InvokeChanged(DataArea.Coil, WriteBatch(_coils, start, values, static v => v ? (ushort)1 : (ushort)0));
    }

    /// <summary>写入单个保持寄存器（4x）；越界抛 <see cref="ArgumentOutOfRangeException"/>。值变化时触发 <see cref="PortChanged"/>。</summary>
    public void WriteRegister(int address, ushort value)
    {
        CheckRange(_holdingRegisters.Length, address, 1, "保持寄存器");
        if (WriteSingle(_holdingRegisters, address, value))
        {
            PortChanged?.Invoke(DataArea.HoldingRegister, address, value);
        }
    }

    /// <summary>批量写入保持寄存器（4x）区 [start, start+values.Length)；越界抛 <see cref="ArgumentOutOfRangeException"/>。
    /// 逐地址比对，值变化的地址逐个触发 <see cref="PortChanged"/>。</summary>
    public void WriteRegisters(int start, ushort[] values)
    {
        CheckRange(_holdingRegisters.Length, start, values.Length, "保持寄存器");
        InvokeChanged(DataArea.HoldingRegister, WriteBatch(_holdingRegisters, start, values, static v => v));
    }

    /// <summary>批量写入离散输入（1x）区 [start, start+values.Length)：模拟传感器侧入口。
    /// 逐地址比对，值变化的地址逐个触发 <see cref="PortChanged"/>。</summary>
    public void WriteDiscreteInputs(int start, bool[] values)
    {
        CheckRange(_discreteInputs.Length, start, values.Length, "离散输入");
        InvokeChanged(DataArea.DiscreteInput, WriteBatch(_discreteInputs, start, values, static v => v ? (ushort)1 : (ushort)0));
    }

    /// <summary>批量写入输入寄存器（3x）区 [start, start+values.Length)：模拟传感器侧入口。
    /// 逐地址比对，值变化的地址逐个触发 <see cref="PortChanged"/>。</summary>
    public void WriteInputRegisters(int start, ushort[] values)
    {
        CheckRange(_inputRegisters.Length, start, values.Length, "输入寄存器");
        InvokeChanged(DataArea.InputRegister, WriteBatch(_inputRegisters, start, values, static v => v));
    }

    /// <summary>复位：四区全部值清零。UI 走 200ms 轮询刷新；不触发 <see cref="PortChanged"/>（脚本订阅不感知复位）。</summary>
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

    /// <summary>单点写入核心：数据锁内比对并写入，返回是否发生变化；事件由调用方在锁外触发。</summary>
    private bool WriteSingle<T>(T[] array, int address, T value)
    {
        lock (_lock)
        {
            if (EqualityComparer<T>.Default.Equals(array[address], value))
            {
                return false;
            }
            array[address] = value;
            return true;
        }
    }

    /// <summary>批量写入核心：数据锁内逐地址比对并写入，返回变化地址与新值（事件参数口径）列表，无变化返回 null；
    /// 位区新值由 <paramref name="toUshort"/> 换算（true→1/false→0），寄存器区原样。</summary>
    private List<(int Address, ushort Value)>? WriteBatch<T>(T[] array, int start, T[] values, Func<T, ushort> toUshort)
    {
        List<(int Address, ushort Value)>? changed = null;
        lock (_lock)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (!EqualityComparer<T>.Default.Equals(array[start + i], values[i]))
                {
                    array[start + i] = values[i];
                    (changed ??= new()).Add((start + i, toUshort(values[i])));
                }
            }
        }
        return changed;
    }

    /// <summary>锁外逐个触发端口变化事件：处理器可能阻塞，绝不在数据锁内调用。</summary>
    private void InvokeChanged(DataArea area, List<(int Address, ushort Value)>? changed)
    {
        if (changed is null)
        {
            return;
        }
        foreach ((int address, ushort value) in changed)
        {
            PortChanged?.Invoke(area, address, value);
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
