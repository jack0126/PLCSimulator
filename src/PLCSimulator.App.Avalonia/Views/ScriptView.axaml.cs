using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>Lua 脚本页视图（DataContext 为 ScriptViewModel，由 MainWindow 注入）。</summary>
public partial class ScriptView : UserControl
{
    public ScriptView()
    {
        InitializeComponent();
    }

    /// <summary>编辑器内按 Tab 插入 4 个空格（替代默认的焦点切换；Tab 字符本身由 TextBox 忽略，不会重复插入）。</summary>
    private void Editor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && sender is TextBox box)
        {
            box.SelectedText = "    ";
            e.Handled = true;
        }
    }
}
