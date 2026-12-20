using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PLCSimulator.App.ViewModels;

/// <summary>16 位无符号值文本的解析结果。</summary>
public enum U16ParseResult { Ok, Empty, InvalidFormat, OutOfRange }

/// <summary>0~65535 常量文本解析（十进制或 0x 十六进制，前缀忽略大小写）——寄存器编辑与梯形图常量编辑的共用判定。</summary>
public static class U16Value
{
    /// <summary>解析常量文本，返回判定结果而非抛异常（错误文案由调用方拼装）。</summary>
    public static U16ParseResult Parse(string text, out ushort value)
    {
        value = 0;
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return U16ParseResult.Empty;
        }
        bool isHex = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        bool parsed = isHex
            ? int.TryParse(trimmed[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int num)
            : int.TryParse(trimmed, out num);
        if (!parsed)
        {
            return U16ParseResult.InvalidFormat;
        }
        if (num is < 0 or > 65535)
        {
            return U16ParseResult.OutOfRange;
        }
        value = (ushort)num;
        return U16ParseResult.Ok;
    }
}

/// <summary>单个二进制位项：供 ItemsControl 模板绑定，点击经 ToggleCommand 回调行 VM 切换。</summary>
public partial class RegisterBitViewModel : ObservableObject
{
    private readonly Action<int> _toggle;

    /// <summary>指定位权、初始状态、是否 4 位分组末尾与点击回调（入参为位权位置）。</summary>
    public RegisterBitViewModel(int position, bool isSet, bool isGroupEnd, Action<int> toggle)
    {
        Position = position;
        _isSet = isSet;
        IsGroupEnd = isGroupEnd;
        _toggle = toggle;
    }

    /// <summary>位权位置（0=最低位 … 15=最高位）。</summary>
    public int Position { get; }

    /// <summary>是否为 4 位分组末尾（组间留距，间距值由 XAML 样式定义）。</summary>
    public bool IsGroupEnd { get; }

    [ObservableProperty]
    private bool _isSet;

    /// <summary>位文本 0/1（随 IsSet 联动）。</summary>
    public string Text => IsSet ? "1" : "0";

    partial void OnIsSetChanged(bool value) => OnPropertyChanged(nameof(Text));

    [RelayCommand]
    private void Toggle() => _toggle(Position);
}

/// <summary>16 位二进制编辑行（0000 0000 0000 0000 = 0x0000）：各位点击切换后经回调写回宿主文本框，
/// 宿主文本解析成功时 SyncFrom 同步位状态，无效时 Hide 收起整行。寄存器编辑与梯形图常量编辑共用。</summary>
public sealed partial class BinaryBitsViewModel : ObservableObject
{
    private readonly Action<ushort> _applyValue;
    private ushort _value;

    /// <summary>以初始值与「位切换后写回宿主文本」的回调创建 16 个位行。</summary>
    public BinaryBitsViewModel(ushort initial, Action<ushort> applyValue)
    {
        _value = initial;
        _applyValue = applyValue;
        var bits = new RegisterBitViewModel[16];
        for (int i = 0; i < 16; i++)
        {
            int position = 15 - i;
            bits[i] = new RegisterBitViewModel(
                position,
                (initial & (1 << position)) != 0,
                i % 4 == 3 && i < 15,
                ToggleBit);
        }
        Bits = bits;
        HexText = $"= 0x{initial:X4}";
    }

    /// <summary>16 个二进制位（索引 0 为最高位 B15，显示顺序高位在左）。</summary>
    public IReadOnlyList<RegisterBitViewModel> Bits { get; }

    [ObservableProperty]
    private string _hexText;

    [ObservableProperty]
    private bool _rowVisible = true;

    /// <summary>按有效值同步位状态与十六进制回显，并显示行。</summary>
    public void SyncFrom(ushort value)
    {
        _value = value;
        foreach (RegisterBitViewModel bit in Bits)
        {
            bit.IsSet = (value & (1 << bit.Position)) != 0;
        }
        HexText = $"= 0x{value:X4}";
        RowVisible = true;
    }

    /// <summary>宿主文本无效时收起整行。</summary>
    public void Hide() => RowVisible = false;

    private void ToggleBit(int position) => _applyValue((ushort)(_value ^ (1 << position)));
}
