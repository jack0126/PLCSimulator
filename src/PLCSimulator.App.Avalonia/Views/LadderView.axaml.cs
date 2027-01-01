using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>
/// 梯形图编辑器（DataContext 为 LadderViewModel，由 MainWindow 注入）。
/// 变量名/说明与梯级说明的“双击进入编辑、失焦恢复只读”由 DoubleTapTextEditBehavior 承担；
/// 元件拖拽与梯级调序由 LadderCellDragBehavior / RungDragReorderBehavior 承担。
/// </summary>
public partial class LadderView : UserControl
{
    public LadderView()
    {
        InitializeComponent();
    }


    /// <summary>选中项变化（含"添加变量"后 ViewModel 设置 SelectedVariable）时把新选中行滚入可视区，
    /// 避免列表超出行高后新增项停在可视范围外。</summary>
    private void VariablesList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && sender is ListBox list)
        {
            list.ScrollIntoView(e.AddedItems[^1]);
        }
    }
}
