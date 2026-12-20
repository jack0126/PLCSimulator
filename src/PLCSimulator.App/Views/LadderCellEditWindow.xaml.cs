using System.Windows;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Views;

/// <summary>梯形图单元格编辑对话框（校验与结果构造在 LadderCellEditViewModel）。</summary>
public partial class LadderCellEditWindow : Window
{
    private readonly LadderCellEditViewModel _viewModel;

    /// <summary>校验通过后的编辑结果（ShowDialog 返回 true 时有效）。</summary>
    public LadderCellEditModel Result => _viewModel.Result;

    public LadderCellEditWindow(LadderCellEditModel current)
    {
        InitializeComponent();
        _viewModel = new LadderCellEditViewModel(current);
        DataContext = _viewModel;
        _viewModel.RequestClose += () => DialogResult = true;
    }
}
