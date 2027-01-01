using PLCSimulator.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>点位编辑对话框（寄存器数值与 X/Y 单比特两种模式；解析校验、二进制位切换与结果构造均在 PointEditViewModel）。
/// Avalonia 差异：无 IsDefault/IsCancel，回车/ Esc 在窗口级按键处理中手动映射为 确定/取消。</summary>
public partial class PointEditWindow : Window
{
    private readonly PointEditViewModel? _viewModel;

    /// <summary>确认后的最终值（对话框返回 true 时有效）。</summary>
    public ushort Value => _viewModel.Value;

    /// <summary>确认后的端口说明（去首尾空白，对话框返回 true 时有效）。</summary>
    public string Label => _viewModel.LabelText.Trim();

    /// <summary>确认后的通断状态（X/Y 点位模式，对话框返回 true 时有效）。</summary>
    public bool BitValue => _viewModel.BitResult;

    /// <summary>Avalonia 编译 XAML 要求 x:Class 类型具备公开无参构造；实际入口是带参构造。</summary>
    public PointEditWindow()
    {
        InitializeComponent();
    }

    public PointEditWindow(string tag, ushort current, string currentLabel, bool canEditLabel)
    {
        InitializeComponent();
        _viewModel = new PointEditViewModel(tag, current, currentLabel, canEditLabel);
        DataContext = _viewModel;
        WireDialog();
        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }

    /// <summary>X/Y 点位编辑（复用本窗口：数值区替换为单比特通断切换，标题同为「编辑端口」）。</summary>
    public PointEditWindow(string tag, bool currentBit, string currentLabel, bool canEditLabel)
    {
        InitializeComponent();
        _viewModel = new PointEditViewModel(tag, currentBit, currentLabel, canEditLabel);
        DataContext = _viewModel;
        WireDialog();
        Loaded += (_, _) =>
        {
            LabelBox.Focus();
            LabelBox.SelectAll();
        };
    }

    private void WireDialog()
    {
        _viewModel!.RequestClose += () => Close(true);
        CancelButton.Click += (_, _) => Close(false);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble);
    }


    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _viewModel.ConfirmCommand.CanExecute(null))
        {
            _viewModel.ConfirmCommand.Execute(null);
            e.Handled = true;
        }
    }
}
