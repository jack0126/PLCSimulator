using System.Windows;

namespace PLCSimulator.App.Views;

/// <summary>单行文本输入对话框：确定返回去除首尾空白的非空文本（空名不允许确定），取消/Esc 关闭无结果。</summary>
public partial class InputDialog : Window
{
    /// <summary>确认后的输入文本（仅在 DialogResult=true 时有意义）。</summary>
    public string Value { get; private set; } = "";

    public InputDialog(string title, string message, string initialValue)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        InputBox.Text = initialValue;
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string text = InputBox.Text.Trim();
        if (text.Length == 0)
        {
            return; // 空名不关闭，等待重新输入或取消
        }
        Value = text;
        DialogResult = true;
    }
}
