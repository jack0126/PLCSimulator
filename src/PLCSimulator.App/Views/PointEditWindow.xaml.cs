using System.Windows;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Views;

/// <summary>点位编辑对话框（寄存器数值与 X/Y 单比特两种模式；解析校验、二进制位切换与结果构造均在 PointEditViewModel）。</summary>
public partial class PointEditWindow : Window
{
    private readonly PointEditViewModel _viewModel;

    /// <summary>确认后的最终值（ShowDialog 返回 true 时有效）。</summary>
    public ushort Value => _viewModel.Value;

    /// <summary>确认后的端口说明（去首尾空白，ShowDialog 返回 true 时有效）。</summary>
    public string Label => _viewModel.LabelText.Trim();

    /// <summary>确认后的通断状态（X/Y 点位模式，ShowDialog 返回 true 时有效）。</summary>
    public bool BitValue => _viewModel.BitResult;

    public PointEditWindow(string tag, ushort current, string currentLabel, bool canEditLabel)
    {
        InitializeComponent();
        _viewModel = new PointEditViewModel(tag, current, currentLabel, canEditLabel);
        DataContext = _viewModel;
        _viewModel.RequestClose += () => DialogResult = true;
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
        _viewModel.RequestClose += () => DialogResult = true;
        Loaded += (_, _) =>
        {
            LabelBox.Focus();
            LabelBox.SelectAll();
        };
    }
}
