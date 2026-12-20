using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PLCSimulator.App.ViewModels;

/// <summary>寄存器值编辑对话框的视图模型：十进制/十六进制解析校验与 16 位二进制逐位切换。</summary>
public partial class RegisterEditViewModel : ObservableObject
{
    /// <summary>校验通过后触发；窗口收到后置 DialogResult=true 关闭。</summary>
    public event Action? RequestClose;

    /// <summary>以点位标签与当前值初始化（标题为「修改 标签」，位行同步当前值）。</summary>
    public RegisterEditViewModel(string tag, ushort current)
    {
        TitleText = $"修改 {tag}";
        Bits = new BinaryBitsViewModel(current, value => InputText = value.ToString());
        _inputText = current.ToString();
        Refresh();
    }

    /// <summary>对话框标题（「修改 Xnn」）。</summary>
    public string TitleText { get; }

    /// <summary>二进制位编辑行（与梯形图常量编辑共用 BinaryBitsViewModel）。</summary>
    public BinaryBitsViewModel Bits { get; }

    /// <summary>确认后的最终值（RequestClose 触发时有效）。</summary>
    public ushort Value { get; private set; }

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
