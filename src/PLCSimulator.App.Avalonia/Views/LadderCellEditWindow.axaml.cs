using PLCSimulator.App.ViewModels;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;

namespace PLCSimulator.App.Views;

/// <summary>梯形图单元格编辑对话框（校验与结果构造在 LadderCellEditViewModel；语义与 WPF 版一致）。
/// 地址输入框（目标地址 / 操作数寄存器）带前缀建议菜单：输入区前缀首字符或 $（变量）时弹出候选，
/// 随输入按前缀过滤（不分大小写），↑↓ 选择、回车 / Tab / 点击确认、Esc 关闭。
/// Avalonia 差异：无 IsDefault/IsCancel，回车/ Esc 在窗口级按键处理中手动映射为 确定/取消。</summary>
public partial class LadderCellEditWindow : Window
{
    private readonly LadderCellEditViewModel? _viewModel;

    /// <summary>建议提交后抑制 TextChanged 立即重开菜单（提交时置位，下一次真实输入复位）。</summary>
    private bool _suppressSuggest;

    /// <summary>校验通过后的编辑结果（对话框返回 true 时有效）。</summary>
    public LadderCellEditModel Result => _viewModel.Result;

    /// <summary>Avalonia 编译 XAML 要求 x:Class 类型具备公开无参构造；实际入口是带参构造。</summary>
    public LadderCellEditWindow()
    {
        InitializeComponent();
    }

    public LadderCellEditWindow(LadderCellEditModel current)
    {
        InitializeComponent();
        _viewModel = new LadderCellEditViewModel(current);
        DataContext = _viewModel;
        _viewModel.RequestClose += () => Close(true);
        AttachSuggest(TargetBox, TargetPopup, TargetList, isOperand: false);
        AttachSuggest(OperandBox, OperandPopup, OperandList, isOperand: true);
        CancelButton.Click += (_, _) => Close(false);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble);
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
        box.AddHandler(KeyDownEvent, (object? _, KeyEventArgs e) =>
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
                // 建议菜单打开时回车/Tab 确认候选并吞掉按键，避免误触发「确定」
                CommitSuggest(box, popup, item);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && popup.IsOpen)
            {
                popup.IsOpen = false;
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        list.AddHandler(PointerReleasedEvent, (object? _, PointerReleasedEventArgs e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left)
            {
                return;
            }
            if (FindItemContainer(list, e.Source as Visual) is ListBoxItem { DataContext: SuggestItem clicked })
            {
                CommitSuggest(box, popup, clicked);
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>沿可视树向上找建议列表的行容器（对应 WPF ItemsControl.ContainerFromElement）。</summary>
    private static ListBoxItem? FindItemContainer(ListBox list, Visual? source)
    {
        while (source is not null && !ReferenceEquals(source, list))
        {
            if (source is ListBoxItem item)
            {
                return item;
            }
            source = source.GetVisualParent();
        }
        return null;
    }

    /// <summary>按当前输入文本刷新候选列表并决定弹层开关（仅在输入框持有键盘焦点时弹出，
    /// 避免打开对话框预填地址时直接弹菜单）。</summary>
    private void RefreshSuggest(TextBox box, Popup popup, ListBox list, bool isOperand)
    {
        string text = (box.Text ?? "").Trim();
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

    /// <summary>确认候选：整框替换为候选值，光标移至末尾并关闭弹层；文本未变化时不置抑制标记。</summary>
    private void CommitSuggest(TextBox box, Popup popup, SuggestItem item)
    {
        if (box.Text != item.Value)
        {
            _suppressSuggest = true; // 提交引发的 TextChanged 仅关层不重开
            box.Text = item.Value;
        }
        box.CaretIndex = box.Text?.Length ?? 0;
        popup.IsOpen = false;
    }

    /// <summary>Avalonia 无 IsDefault/IsCancel：回车等效点「确定」（建议弹层打开时已被输入框隧道处理吞掉），
    /// Esc 等效「取消」。</summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && !TargetPopup.IsOpen && !OperandPopup.IsOpen
                 && _viewModel.ConfirmCommand.CanExecute(null))
        {
            _viewModel.ConfirmCommand.Execute(null);
            e.Handled = true;
        }
    }
}
