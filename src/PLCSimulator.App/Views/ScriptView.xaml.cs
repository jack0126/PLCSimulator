using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PLCSimulator.App.Views;

/// <summary>Lua 脚本页视图（DataContext 为 ScriptViewModel，由 MainWindow 注入）。</summary>
public partial class ScriptView : UserControl
{
    public ScriptView()
    {
        InitializeComponent();
    }

    /// <summary>编辑器内按 Tab 插入 4 个空格（替代默认的焦点切换）。</summary>
    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && sender is TextBox box)
        {
            box.SelectedText = "    ";
            e.Handled = true;
        }
    }
}
