using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PLCSimulator.App.ViewModels;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.Views;

/// <summary>梯形图单元格编辑对话框（校验与结果构造在 LadderCellEditViewModel）。
/// 地址输入框（目标地址 / 操作数寄存器）带前缀建议菜单：输入区前缀首字符（默认 X / Y / I(IR) / H(HR)）或 $（变量）
/// 时弹出可输入值列表，随输入按前缀过滤（不分大小写），↑↓ 选择、回车 / Tab / 点击确认、Esc 关闭；
/// 候选按元件类型上下文过滤（触点→输入/输出+位区变量、输出线圈→输出+输出区变量、比较/操作数→输入寄存器/保持寄存器+寄存器区变量、
/// 运算线圈输出→保持寄存器+保持寄存器区变量），地址候选覆盖 00~99（建议列表仅列当前端口名段，规范名 X/Y/IR/HR 仍可直接键入解析），
/// 输入列表外的地址（如 X120）仍可自由键入；
/// 区前缀跟随 配置→面板点位 的自定义记法（<see cref="Notation"/>）。</summary>
public partial class LadderCellEditWindow : Window
{
    private readonly LadderCellEditViewModel _viewModel;

    /// <summary>建议提交后抑制 TextChanged 立即重开菜单（提交时置位，下一次真实输入复位）。</summary>
    private bool _suppressSuggest;

    /// <summary>校验通过后的编辑结果（ShowDialog 返回 true 时有效）。</summary>
    public LadderCellEditModel Result => _viewModel.Result;

    public LadderCellEditWindow(LadderCellEditModel current)
    {
        InitializeComponent();
        _viewModel = new LadderCellEditViewModel(current);
        DataContext = _viewModel;
        _viewModel.RequestClose += () => DialogResult = true;
        AttachSuggest(TargetBox, TargetPopup, TargetList, isOperand: false);
        AttachSuggest(OperandBox, OperandPopup, OperandList, isOperand: true);
    }

    /// <summary>地址建议候选条目：候选值 + 区类型说明。</summary>
    private sealed record SuggestItem(string Value, string Hint);

    /// <summary>为地址输入框挂接建议菜单：文本变化刷新候选，键盘导航确认，点击条目确认。</summary>
    private void AttachSuggest(TextBox box, Popup popup, ListBox list, bool isOperand)
    {
        box.TextChanged += (_, _) =>
        {
            if (_suppressSuggest)
            {
                _suppressSuggest = false;
                popup.IsOpen = false;
                return;
            }
            RefreshSuggest(box, popup, list, isOperand);
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up)
            {
                if (!popup.IsOpen && box.IsKeyboardFocusWithin)
                {
                    RefreshSuggest(box, popup, list, isOperand);
                }
                if (!popup.IsOpen || list.Items.Count == 0)
                {
                    return;
                }
                int delta = e.Key == Key.Down ? 1 : -1;
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + delta, 0, list.Items.Count - 1);
                list.ScrollIntoView(list.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key is Key.Enter or Key.Tab && popup.IsOpen && list.SelectedItem is SuggestItem item)
            {
                // 建议菜单打开时回车/Tab 确认候选并吞掉按键，避免误触发「确定」默认按钮
                CommitSuggest(box, popup, item);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && popup.IsOpen)
            {
                popup.IsOpen = false;
                e.Handled = true;
            }
        };
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject)
                is ListBoxItem { DataContext: SuggestItem clicked })
            {
                CommitSuggest(box, popup, clicked);
            }
        };
    }

    /// <summary>按当前输入文本刷新候选列表并决定弹层开关（仅在输入框持有键盘焦点时弹出，
    /// 避免打开对话框预填地址时直接弹菜单）。</summary>
    private void RefreshSuggest(TextBox box, Popup popup, ListBox list, bool isOperand)
    {
        string text = box.Text.Trim();
        List<SuggestItem> items = BuildCandidates(isOperand, text);
        list.ItemsSource = items;
        bool open = text.Length > 0 && items.Count > 0 && box.IsKeyboardFocusWithin;
        list.SelectedIndex = items.Count > 0 ? 0 : -1;
        popup.IsOpen = open;
    }

    /// <summary>构建候选：按元件类型上下文生成地址段（00~99）与匹配区类型的 $ 变量，再按输入前缀不分大小写过滤。</summary>
    private List<SuggestItem> BuildCandidates(bool isOperand, string prefix)
    {
        string kind = _viewModel.SelectedKind;
        // 运算线圈输出目标仅 HR；比较目标与操作数寄存器为 IR/HR；输出线圈目标仅 Y；触点目标 X/Y
        bool hrOnly = !isOperand && LadderCellEditViewModel.IsWordCoilKey(kind, _viewModel.IsOutput);
        bool wordContext = isOperand || LadderCellEditViewModel.NeedsWordTarget(kind, _viewModel.IsOutput);

        var candidates = new List<(string Value, string Hint)>();
        if (wordContext)
        {
            if (!hrOnly)
            {
                AddAddresses(candidates, Notation.InputRegister, "输入寄存器");
            }
            AddAddresses(candidates, Notation.HoldingRegister, "保持寄存器");
        }
        else
        {
            if (!_viewModel.IsOutput)
            {
                AddAddresses(candidates, Notation.Input, "离散输入");
            }
            AddAddresses(candidates, Notation.Output, "线圈");
        }
        foreach (LadderVariable variable in _viewModel.Variables ?? [])
        {
            bool match = wordContext
                ? variable.IsWordArea && (!hrOnly || variable.Area == LadderVarArea.HR)
                : !variable.IsWordArea && (!_viewModel.IsOutput || variable.Area == LadderVarArea.Y);
            if (match)
            {
                candidates.Add(($"${variable.Name}", $"{LadderVariable.AreaText(variable.Area)} 区变量"));
            }
        }
        return candidates
            .Where(c => c.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(c => new SuggestItem(c.Value, c.Hint))
            .ToList();
    }

    /// <summary>追加一段地址候选（如 X00~X99，两位面板记法）。</summary>
    private static void AddAddresses(List<(string Value, string Hint)> candidates, string prefix, string hint)
    {
        for (int i = 0; i <= 99; i++)
        {
            candidates.Add(($"{prefix}{i:D2}", hint));
        }
    }

    /// <summary>确认候选：整框替换为候选值（$变量按声明名规范化大小写），光标移至末尾并关闭弹层；
    /// 文本未变化时不置抑制标记，避免吞掉下一次输入。</summary>
    private void CommitSuggest(TextBox box, Popup popup, SuggestItem item)
    {
        if (box.Text != item.Value)
        {
            _suppressSuggest = true; // 提交引发的 TextChanged 仅关层不重开
            box.Text = item.Value;
        }
        box.CaretIndex = box.Text.Length;
        popup.IsOpen = false;
    }
}
