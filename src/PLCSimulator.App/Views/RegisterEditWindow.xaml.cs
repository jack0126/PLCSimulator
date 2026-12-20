using System.Windows;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Views;

/// <summary>寄存器值编辑对话框（解析校验、二进制位切换与结果构造均在 RegisterEditViewModel）。</summary>
public partial class RegisterEditWindow : Window
{
    private readonly RegisterEditViewModel _viewModel;

    /// <summary>确认后的最终值（ShowDialog 返回 true 时有效）。</summary>
    public ushort Value => _viewModel.Value;

    public RegisterEditWindow(string tag, ushort current)
    {
        InitializeComponent();
        _viewModel = new RegisterEditViewModel(tag, current);
        DataContext = _viewModel;
        _viewModel.RequestClose += () => DialogResult = true;
        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }
}
