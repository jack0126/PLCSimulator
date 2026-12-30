using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PLCSimulator.App.Views;

/// <summary>数值 TextBox 输入过滤模式。</summary>
public enum InputFilterMode
{
    /// <summary>不过滤。</summary>
    None,
    /// <summary>0~65535 数值文本：纯十进制数字，或 0x 前缀后的十六进制字符（与 U16Value 解析格式一致）。</summary>
    U16,
    /// <summary>十六进制地址文本：十六进制字符（可带 0x 前缀），与基地址输入框的 16 进制解析一致。</summary>
    Hex,
    /// <summary>仅十进制数字（点数、端口、行数等纯数字输入）。</summary>
    Digits,
    /// <summary>仅 ASCII 字母且最多 4 位，小写键入/粘贴自动转大写（面板区前缀等自定义名称输入）。</summary>
    Letters,
}

/// <summary>
/// TextBox 附加属性：按键入/粘贴字符拦截非法输入（粘贴串 Trim 并剥去前导 + 号后合法则接受修剪结果），
/// Letters 模式小写转大写（键入/粘贴/拖放同规则），
/// 拖放含非法字符集时在 PreviewDrop 直接拒绝（不插入、不产生撤销记录），
/// 结构性非法等罕见路径经 TextChanged 回退到最近一次合法文本，见 <see cref="InputFilterMode"/>。
/// 范围校验（0~65535、1~256 等）仍在确认/提交时进行。
/// </summary>
public static class NumericTextInputFilter
{
    // .NET 中 $ 与 \Z 均放行单个结尾换行符，严格锚定必须用 \z
    private static readonly Regex U16Allowed = new(@"^(?:[0-9]*|0[xX][0-9a-fA-F]*)\z", RegexOptions.Compiled);
    private static readonly Regex HexAllowed = new(@"^(?:[0-9a-fA-F]*|0[xX][0-9a-fA-F]*)\z", RegexOptions.Compiled);
    private static readonly Regex DigitsAllowed = new(@"^[0-9]*\z", RegexOptions.Compiled);
    private static readonly Regex LettersAllowed = new(@"^[A-Z]{0,4}\z", RegexOptions.Compiled);
    // 拖放字符集预检（结构合法性由插入后的 TextChanged 兜底）
    private static readonly Regex U16Chars = new(@"^[0-9a-fA-FxX]*\z", RegexOptions.Compiled);
    private static readonly Regex HexChars = U16Chars;
    private static readonly Regex DigitsChars = new(@"^[0-9]*\z", RegexOptions.Compiled);

    public static readonly DependencyProperty ModeProperty =
        DependencyProperty.RegisterAttached("Mode", typeof(InputFilterMode), typeof(NumericTextInputFilter),
            new PropertyMetadata(InputFilterMode.None, OnModeChanged));

    public static InputFilterMode GetMode(TextBox box) => (InputFilterMode)box.GetValue(ModeProperty);
    public static void SetMode(TextBox box, InputFilterMode value) => box.SetValue(ModeProperty, value);

    /// <summary>最近一次通过校验的文本，供拖放/撤销回退。</summary>
    private static readonly DependencyPropertyKey LastValidTextPropertyKey =
        DependencyProperty.RegisterAttachedReadOnly("LastValidText", typeof(string), typeof(NumericTextInputFilter),
            new PropertyMetadata(""));
    private static readonly DependencyProperty LastValidTextProperty = LastValidTextPropertyKey.DependencyProperty;

    private static void OnModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.PreviewTextInput -= OnPreviewTextInput;
        box.PreviewDrop -= OnPreviewDrop;
        box.TextChanged -= OnTextChanged;
        if ((InputFilterMode)e.NewValue == InputFilterMode.None) return;
        // 基线只接受合法初值，非法则存空串，避免组件被以脏文本挂载后「回退目标本身非法」而冻结
        box.SetValue(LastValidTextPropertyKey, AllowedRegex(box).IsMatch(box.Text) ? box.Text : "");
        box.PreviewTextInput += OnPreviewTextInput;
        box.PreviewDrop += OnPreviewDrop;
        box.TextChanged += OnTextChanged;
    }

    private static Regex AllowedRegex(TextBox box) => GetMode(box) switch
    {
        InputFilterMode.Digits => DigitsAllowed,
        InputFilterMode.Letters => LettersAllowed,
        InputFilterMode.Hex => HexAllowed,
        _ => U16Allowed,
    };

    private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        var box = (TextBox)sender;
        Regex allowed = AllowedRegex(box);
        // Letters 模式小写自动转大写；转换发生后默认插入路径会写回原文，须自行落文本
        bool upper = GetMode(box) == InputFilterMode.Letters;
        string input = upper ? e.Text.ToUpperInvariant() : e.Text;
        // 模拟本次输入（粘贴时为整串）落入选区后的文本
        string head = box.Text.Remove(box.SelectionStart, box.SelectionLength);
        string prospective = head.Insert(box.SelectionStart, input);
        if (!upper && allowed.IsMatch(prospective)) return;

        // 粘贴容错：数值模式下游解析器（U16Value.Parse/int.TryParse）接受首尾空白与前导 + 号，
        // 修剪后合法则接受修剪结果，避免带空白的复制粘贴被静默拒绝；Letters（前缀名）不含 + 号，仅修剪空白
        e.Handled = true;
        string normalized = upper ? input.Trim() : input.Trim().TrimStart('+');
        if (normalized.Length == 0) return;
        string candidate = head.Insert(box.SelectionStart, normalized);
        if (!allowed.IsMatch(candidate)) return;
        int caret = box.SelectionStart + normalized.Length;
        box.Text = candidate;
        box.CaretIndex = caret;
        box.SelectionLength = 0;
    }

    private static void OnPreviewDrop(object sender, DragEventArgs e)
    {
        var box = (TextBox)sender;
        // UnicodeText/Text 两种文本格式都预检，覆盖不提供 UnicodeText 且无自动转换的拖放源
        bool hasUnicode = e.Data.GetDataPresent(DataFormats.UnicodeText);
        if (!hasUnicode && !e.Data.GetDataPresent(DataFormats.Text)) return;
        object? data = hasUnicode ? e.Data.GetData(DataFormats.UnicodeText) : e.Data.GetData(DataFormats.Text);
        string dropped = data as string ?? "";
        if (GetMode(box) == InputFilterMode.Letters)
        {
            // 与键入/粘贴同规则：小写转大写，整体合法则自行插入，否则拒绝（不落文本、无撤销记录、光标不受扰）
            string normalized = dropped.Trim().ToUpperInvariant();
            if (normalized.Length == 0)
            {
                e.Handled = true;
                return;
            }
            string head = box.Text.Remove(box.SelectionStart, box.SelectionLength);
            string candidate = head.Insert(box.SelectionStart, normalized);
            if (!AllowedRegex(box).IsMatch(candidate))
            {
                e.Handled = true;
                return;
            }
            int caret = box.SelectionStart + normalized.Length;
            e.Handled = true;
            box.Text = candidate;
            box.CaretIndex = caret;
            box.SelectionLength = 0;
            return;
        }
        Regex chars = GetMode(box) switch
        {
            InputFilterMode.Digits => DigitsChars,
            InputFilterMode.Hex => HexChars,
            _ => U16Chars,
        };
        // 字符集预检失败直接拒绝拖放：文本不落入、无撤销记录、光标不受扰
        if (!chars.IsMatch(dropped)) e.Handled = true;
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var box = (TextBox)sender;
        string lastValid = (string)box.GetValue(LastValidTextProperty);
        if (AllowedRegex(box).IsMatch(box.Text))
        {
            box.SetValue(LastValidTextPropertyKey, box.Text);
            return;
        }
        // 罕见兜底（如拖入字符集合法但结构非法的中间态）：回退最近合法文本并恢复光标/选区。
        // 注意回退赋值本身会生成撤销单元，主路径已由 PreviewDrop 拦截避免走到这里。
        if (box.Text == lastValid) return;
        int caret = box.CaretIndex;
        int selStart = box.SelectionStart;
        int selLen = box.SelectionLength;
        box.Text = lastValid;
        if (selLen > 0)
        {
            box.SelectionStart = Math.Min(selStart, lastValid.Length);
            box.SelectionLength = Math.Min(selLen, lastValid.Length - box.SelectionStart);
        }
        else
        {
            box.CaretIndex = Math.Min(caret, lastValid.Length);
        }
    }
}
