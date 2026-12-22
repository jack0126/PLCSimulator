using System.Windows;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Views;

/// <summary>IDialogService 的 WPF 实现：所有对话框以主窗口为 Owner，保证模态归属与置顶行为一致。</summary>
public sealed class DialogService(Window owner) : IDialogService
{
    public bool Confirm(string message, string title, ConfirmKind kind)
    {
        var image = kind == ConfirmKind.Warning ? MessageBoxImage.Warning : MessageBoxImage.Question;
        return MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, image) == MessageBoxResult.Yes;
    }

    public void Alert(string message, string title, ConfirmKind kind)
    {
        var image = kind == ConfirmKind.Warning ? MessageBoxImage.Warning : MessageBoxImage.Information;
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, image);
    }

    public string? PickSavePath(string filter, string fileName, string initialDir)
    {
        // Microsoft.Win32 文件对话框无 Owner 属性，模态归属由当前活动窗口决定（与既有行为一致）
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = fileName };
        if (initialDir.Length > 0)
        {
            dialog.InitialDirectory = initialDir;
        }
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickOpenPath(string filter, string initialDir)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter };
        if (initialDir.Length > 0)
        {
            dialog.InitialDirectory = initialDir;
        }
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public LadderCellEditModel? ShowLadderCellEdit(LadderCellEditModel current)
    {
        var dialog = new LadderCellEditWindow(current) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public ushort? ShowRegisterEdit(string tag, ushort currentValue)
    {
        var dialog = new RegisterEditWindow(tag, currentValue) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    public void ShowSettings(MainWindowViewModel viewModel)
    {
        var dialog = new SettingsWindow { Owner = owner, DataContext = viewModel };
        dialog.ShowDialog();
    }
}
