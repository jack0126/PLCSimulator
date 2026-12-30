using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PLCSimulator.App.ViewModels;

/// <summary>点位编辑对话框的视图模型：十进制/十六进制解析校验与 16 位二进制逐位切换。</summary>
public partial class PointEditViewModel : ObservableObject
{
    /// <summary>校验通过后触发；窗口收到后置 DialogResult=true 关闭。</summary>
    public event Action? RequestClose;

    /// <summary>以点位标签、当前值与当前端口说明初始化（标题为「修改 标签」，位行同步当前值；canEditLabel 为 false 时端口说明输入锁定）。</summary>
    public PointEditViewModel(string tag, ushort current, string currentLabel, bool canEditLabel)
    {
        TitleText = $"修改 {tag}";
        CanEditLabel = canEditLabel;
        _labelText = currentLabel;
        Bits = new BinaryBitsViewModel(current, value => InputText = value.ToString());
        _inputText = current.ToString();
        Refresh();
    }

    /// <summary>X/Y 点位编辑初始化（数值区替换为单比特通断切换，确认时值与说明一并生效）。</summary>
    public PointEditViewModel(string tag, bool currentBit, string currentLabel, bool canEditLabel)
    {
        ShowValueSection = false;
        ShowBitSection = true;
        TitleText = $"修改 {tag}";
        CanEditLabel = canEditLabel;
        _labelText = currentLabel;
        _bitValue = currentBit;
        Bits = new BinaryBitsViewModel(0, _ => { });
    }

    /// <summary>对话框标题（两种模式均为「修改 Xnn」）。</summary>
    public string TitleText { get; }

    /// <summary>是否显示数值编辑区（false 时为 X/Y 点位模式）。</summary>
    public bool ShowValueSection { get; } = true;

    /// <summary>是否显示单比特通断切换区（X/Y 点位模式为 true）。</summary>
    public bool ShowBitSection { get; }

    /// <summary>端口说明是否可编辑（任一服务运行中锁定，数值区不受影响）。</summary>
    public bool CanEditLabel { get; }

    /// <summary>端口说明输入（标题行输入框，确认时去首尾空白后生效）。</summary>
    [ObservableProperty]
    private string _labelText = "";

    /// <summary>二进制位编辑行（与梯形图常量编辑共用 BinaryBitsViewModel）。</summary>
    public BinaryBitsViewModel Bits { get; }

    /// <summary>确认后的最终值（RequestClose 触发时有效）。</summary>
    public ushort Value { get; private set; }

    /// <summary>确认后的通断状态（X/Y 点位模式，RequestClose 触发时有效）。</summary>
    public bool BitResult { get; private set; }

    /// <summary>点位当前通断状态（复选框驱动，确认后才写入数据区）。</summary>
    [ObservableProperty]
    private bool _bitValue;

    partial void OnBitValueChanged(bool value) => OnPropertyChanged(nameof(BitInputText));

    /// <summary>通断数值回显文本（只读输入框展示，恒为 0/1）。</summary>
    public string BitInputText => BitValue ? "1" : "0";

    [ObservableProperty]
    private string _inputText = "0";

    [ObservableProperty]
    private string _errorText = "";

    partial void OnInputTextChanged(string value)
    {
        ErrorText = "";
        Refresh();
    }

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));

    // 错误行显隐为 bool，XAML 端经 BooleanToVisibilityConverter 映射（VM 不依赖 WPF 类型）
    /// <summary>是否存在校验错误（驱动错误提示条显隐）。</summary>
    public bool HasError => ErrorText.Length > 0;

    private void Refresh()
    {
        if (TryParse(InputText, out ushort value, out _))
        {
            Bits.SyncFrom(value);
        }
        else
        {
            Bits.Hide();
        }
    }

    [RelayCommand]
    private void Confirm()
    {
        if (!ShowValueSection)
        {
            BitResult = BitValue;
            RequestClose?.Invoke();
            return;
        }
        if (!TryParse(InputText, out ushort value, out string error))
        {
            ErrorText = error;
            return;
        }
        Value = value;
        RequestClose?.Invoke();
    }

    private static bool TryParse(string text, out ushort value, out string error)
    {
        switch (U16Value.Parse(text, out value))
        {
            case U16ParseResult.Ok:
                error = "";
                return true;
            case U16ParseResult.Empty:
                error = "请输入数值";
                return false;
            case U16ParseResult.InvalidFormat:
                error = "格式无效，请输入 0~65535 的十进制数或 0x 开头的十六进制数";
                return false;
            default:
                error = "超出范围（0~65535）";
                return false;
        }
    }
}
