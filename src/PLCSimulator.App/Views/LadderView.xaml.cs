using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PLCSimulator.App.Views;

/// <summary>梯形图编辑视图（DataContext 为 LadderViewModel，由 MainWindow 注入）。</summary>
public partial class LadderView : UserControl
{
    public LadderView()
    {
        InitializeComponent();
    }

    /// <summary>变量名/变量说明默认只读且不可聚焦，用 PreviewMouseDown 的 ClickCount==2 识别双击
    /// （TextBoxBase 会吞掉 MouseDown，MouseDoubleClick 不一定触发），双击进入编辑态并聚焦到文本末尾。</summary>
    private void VarField_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is TextBox box)
        {
            box.IsReadOnly = false;
            box.Focusable = true;
            box.Cursor = Cursors.IBeam;
            box.Focus();
            box.CaretIndex = box.Text.Length;
            box.SelectAll();
            e.Handled = true;
        }
    }

    /// <summary>变量名/变量说明编辑中按回车结束输入：先把 Text 绑定源刷新（变量名绑定是 LostFocus 触发），
    /// 再把焦点移走，由 LostFocus 统一恢复只读。</summary>
    private void VarField_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        }
    }

    /// <summary>变量名/变量说明编辑结束（失焦）后恢复只读并取消聚焦能力。</summary>
    private void VarField_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
        {
            ExitEdit(box);
        }
    }

    private static void ExitEdit(TextBox box)
    {
        box.IsReadOnly = true;
        box.Focusable = false;
        box.Cursor = Cursors.Arrow;
    }

    /// <summary>选中项变化（含"添加变量"后 ViewModel 设置 SelectedVariable）时把新选中行滚入可视区，
    /// 避免列表超出行高后新增项停在可视范围外；点击已有项时该项本来可见，滚动无副作用。</summary>
    private void VariablesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && sender is ListBox list)
        {
            list.ScrollIntoView(e.AddedItems[^1]);
        }
    }
}
