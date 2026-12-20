using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>通讯日志行。</summary>
public sealed record LogLine(string Time, string Direction, string Hex);

/// <summary>
/// 寄存器表格行：一行对应数据区一个地址。
/// 编辑列的 setter 直接写入数据区；轮询刷新走 Refresh 避免写回。
/// 寄存器区附带 16 个可点击位（四区表格「二进制」列），切换经 Value 属性走完整写入/锁定链路。
/// </summary>
public partial class RegisterRow : ObservableObject
{
    private readonly PlcDataStore _store;
    private readonly DataArea _area;
    private readonly IAddressLockProvider? _lockProvider;
    private readonly IStatusReporter? _reporter;
    private readonly RegisterBitViewModel[]? _bits;

    private string _addressText = "";
    private ushort _value;
    private bool _bit;
    private string _hex = "0000";
    private string _bitBinary = "0";
    private string _floatText = "-";
    private FloatWordOrder _wordOrder;
    private bool _floatAutoUpdate;

    /// <summary>绑定数据区、区域与区内偏移；寄存器区额外构建 16 个可点击位行（位区无位行）。</summary>
    public RegisterRow(PlcDataStore store, DataArea area, int index,
        IAddressLockProvider? lockProvider = null, IStatusReporter? reporter = null)
    {
        _store = store;
        _area = area;
        _lockProvider = lockProvider;
        _reporter = reporter;
        Index = index;
        if (IsRegisterArea)
        {
            var bits = new RegisterBitViewModel[16];
            for (int i = 0; i < 16; i++)
            {
                int position = 15 - i;
                bits[i] = new RegisterBitViewModel(
                    position,
                    false,
                    i % 4 == 3 && i < 15,
                    // 以数据区实时值（而非最多陈旧 200ms 的展示值）异或，保证「仅翻转本位」
                    pos => Value = (ushort)(ReadCurrent() ^ (1 << pos)));
            }
            _bits = bits;
        }
    }

    private ushort ReadCurrent() => _area == DataArea.InputRegister
        ? _store.ReadInputRegisters(Index, 1)[0]
        : _store.ReadHoldingRegisters(Index, 1)[0];

    /// <summary>寄存器区的 16 个可点击二进制位（位区为 null）。</summary>
    public IReadOnlyList<RegisterBitViewModel>? Bits => _bits;

    private void SyncBits()
    {
        if (_bits is null)
        {
            return;
        }
        foreach (RegisterBitViewModel bit in _bits)
        {
            bit.IsSet = (_value & (1 << bit.Position)) != 0;
        }
    }

    /// <summary>梯形图运行期间锁定目标地址：拒绝手动写入并给出提示，不静默覆盖。</summary>
    private bool WriteBlocked()
    {
        if (_lockProvider is null || !_lockProvider.IsLocked(_area, Index))
        {
            return false;
        }
        _reporter?.Report($"地址 {AddressText} 正由梯形图驱动，手动修改已忽略");
        return true;
    }

    /// <summary>区内偏移（0 基）。</summary>
    public int Index { get; }

    /// <summary>是否寄存器区（3x/4x，支持 HEX/二进制/浮点视图）。</summary>
    public bool IsRegisterArea => _area is DataArea.InputRegister or DataArea.HoldingRegister;

    /// <summary>DataGrid 编辑进行中，轮询暂停覆盖该行，避免编辑被外部刷新打断。</summary>
    public bool IsEditing { get; set; }

    /// <summary>地址列显示文本（16 进制，由轮询方按 1 基/0 基开关换算后经 Refresh 写入）。</summary>
    public string AddressText
    {
        get => _addressText;
        private set => SetProperty(ref _addressText, value);
    }

    /// <summary>寄存器值（3x/4x 区）。编辑提交后写入数据区。</summary>
    public ushort Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value))
            {
                return;
            }
            if (WriteBlocked())
            {
                // 回滚为数据区实际值，避免短暂显示被拒绝的输入
                _value = ReadCurrent();
                _hex = _value.ToString("X4");
                OnPropertyChanged(nameof(Value)); // 回显，拒绝写入
                OnPropertyChanged(nameof(Hex));
                SyncBits();
                return;
            }
            switch (_area)
            {
                case DataArea.InputRegister:
                    _store.WriteInputRegister(Index, value);
                    break;
                case DataArea.HoldingRegister:
                    _store.WriteRegister(Index, value);
                    break;
            }
            // 手动写入成功后同步派生列，避免 HEX 显示陈旧值直到外部再次改值
            _hex = value.ToString("X4");
            OnPropertyChanged(nameof(Hex));
            SyncBits();
        }
    }

    /// <summary>位值（0x/1x 区）。编辑提交后写入数据区。</summary>
    public bool BitValue
    {
        get => _bit;
        set
        {
            if (!SetProperty(ref _bit, value))
            {
                return;
            }
            if (WriteBlocked())
            {
                _bit = _area == DataArea.Coil
                    ? _store.ReadCoils(Index, 1)[0]
                    : _store.ReadDiscreteInputs(Index, 1)[0];
                OnPropertyChanged(nameof(BitValue)); // 回显，拒绝写入
                return;
            }
            if (_area == DataArea.Coil)
            {
                _store.WriteCoil(Index, value);
            }
            else
            {
                _store.WriteDiscreteInput(Index, value);
            }
        }
    }

    /// <summary>寄存器值 4 位大写十六进制文本（手动写入成功后即时同步）。</summary>
    public string Hex => _hex;

    /// <summary>位区 0/1 文本（寄存器区不使用）。</summary>
    public string BitBinary => _bitBinary;

    /// <summary>浮点列自动刷新开关：勾选时随轮询更新显示，取消勾选则冻结当前显示（手动编辑写入不受影响）。</summary>
    public bool FloatAutoUpdate
    {
        get => _floatAutoUpdate;
        set => SetProperty(ref _floatAutoUpdate, value);
    }

    /// <summary>Float32 视图：本行与下一行按字序组合。可编辑（写回寄存器对）。</summary>
    public string FloatText
    {
        get => _floatText;
        set
        {
            if (!float.TryParse(value, out float parsed))
            {
                OnPropertyChanged(); // 非法输入，回显原值
                return;
            }
            if (WriteBlocked())
            {
                OnPropertyChanged(); // 回显，拒绝写入
                return;
            }
            int areaSize = _area == DataArea.InputRegister
                ? _store.InputRegisterCount
                : _store.HoldingRegisterCount;
            if (Index + 1 >= areaSize)
            {
                _reporter?.Report($"地址 {AddressText} 位于区尾，无法组成浮点寄存器对，修改已忽略");
                OnPropertyChanged();
                return;
            }
            (ushort w0, ushort w1) = FloatCodec.Encode(parsed, _wordOrder);
            ushort[] pair = [w0, w1];
            if (_area == DataArea.HoldingRegister)
            {
                _store.WriteRegisters(Index, pair);
            }
            else if (_area == DataArea.InputRegister)
            {
                _store.WriteInputRegisters(Index, pair);
            }
            SetProperty(ref _floatText, parsed.ToString("R"));
        }
    }

    /// <summary>轮询刷新：只对变化的部分发通知，编辑中的行跳过值覆盖。</summary>
    internal void Refresh(bool bit, ushort value, ushort nextValue, bool hasNext, FloatWordOrder order, string addressText)
    {
        _wordOrder = order;
        AddressText = addressText;

        if (_bit != bit)
        {
            _bit = bit;
            _bitBinary = bit ? "1" : "0";
            OnPropertyChanged(nameof(BitValue));
            OnPropertyChanged(nameof(BitBinary));
        }

        if (!IsEditing && _value != value)
        {
            _value = value;
            _hex = value.ToString("X4");
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(Hex));
            SyncBits();
        }

        // 编辑中的行跳过浮点列覆盖，避免轮询打断用户输入（与值列保护一致）；
        // 未勾选自动刷新的行冻结当前显示，不随轮询覆盖
        if (IsRegisterArea && !IsEditing && _floatAutoUpdate)
        {
            string text = hasNext ? FloatCodec.Decode(value, nextValue, order).ToString("R") : "-";
            if (_floatText != text)
            {
                _floatText = text;
                OnPropertyChanged(nameof(FloatText));
            }
        }
    }
}
