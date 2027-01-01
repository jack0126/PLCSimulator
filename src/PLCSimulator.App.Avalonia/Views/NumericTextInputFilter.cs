using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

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
/// TextBox 附加属性：按键入/拖放字符拦截非法输入（隧道 TextInput/Drop 事件先行取消，
/// 粘贴串 Trim 并剥去前导 + 号后合法则接受修剪结果），
/// Letters 模式小写转大写（键入/拖放同规则），
/// 拖放含非法字符集时直接拒绝（不插入、不产生撤销记录），
/// 粘贴/撤销等罕见路径经 TextChanged 回退到最近一次合法文本，见 <see cref="InputFilterMode"/>。
/// 范围校验（0~65535、1~256 等）仍在确认/提交时进行。
/// （Avalonia 的 RegisterAttached 要求宿主类型非静态，故为 sealed 类而非 WPF 版的 static 类。）
/// </summary>
public sealed class NumericTextInputFilter
{
    private NumericTextInputFilter() { }

    // .NET 中 $ 与 \Z 均放行单个结尾换行符，严格锚定必须用 \z
    private static readonly Regex U16Allowed = new(@"^(?:[0-9]*|0[xX][0-9a-fA-F]*)\z", RegexOptions.Compiled);
    private static readonly Regex HexAllowed = new(@"^(?:[0-9a-fA-F]*|0[xX][0-9a-fA-F]*)\z", RegexOptions.Compiled);
    private static readonly Regex DigitsAllowed = new(@"^[0-9]*\z", RegexOptions.Compiled);
    private static readonly Regex LettersAllowed = new(@"^[A-Z]{0,4}\z", RegexOptions.Compiled);
    // 拖放字符集预检（结构合法性由插入后的 TextChanged 兜底）
    private static readonly Regex U16Chars = new(@"^[0-9a-fA-FxX]*\z", RegexOptions.Compiled);
    private static readonly Regex HexChars = U16Chars;
    private static readonly Regex DigitsChars = new(@"^[0-9]*\z", RegexOptions.Compiled);

    public static readonly AttachedProperty<InputFilterMode> ModeProperty =
        AvaloniaProperty.RegisterAttached<NumericTextInputFilter, TextBox, InputFilterMode>(
            "Mode", InputFilterMode.None);

    public static InputFilterMode GetMode(TextBox box) => box.GetValue(ModeProperty);
    public static void SetMode(TextBox box, InputFilterMode value) => box.SetValue(ModeProperty, value);

    /// <summary>最近一次通过校验的文本，供拖放/撤销/粘贴回退。</summary>
    private static readonly AttachedProperty<string> LastValidTextProperty =
        AvaloniaProperty.RegisterAttached<NumericTextInputFilter, TextBox, string>("LastValidText", "");

    /// <summary>事件钩子只挂一次（模式反复切换不重复订阅）。</summary>
    private static readonly AttachedProperty<bool> HookedProperty =
        AvaloniaProperty.RegisterAttached<NumericTextInputFilter, TextBox, bool>("Hooked");

    static NumericTextInputFilter()
    {
        ModeProperty.Changed.AddClassHandler<TextBox>(OnModeChanged);
    }

    private static void OnModeChanged(TextBox box, AvaloniaPropertyChangedEventArgs e)
    {
        if ((InputFilterMode)(e.NewValue ?? InputFilterMode.None) == InputFilterMode.None) return;
        // 基线只接受合法初值，非法则存空串，避免组件被以脏文本挂载后「回退目标本身非法」而冻结
        string initial = box.Text ?? "";
        box.SetValue(LastValidTextProperty, AllowedRegex(box).IsMatch(initial) ? initial : "");
        if (box.GetValue(HookedProperty)) return;
        box.SetValue(HookedProperty, true);
        // 隧道阶段先于 TextBox 类处理器，置 Handled 即可阻止默认插入
        box.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
        // Avalonia 粘贴由 Paste() 直接插文本、不触发 TextInput，须隧道拦 Ctrl+V 走同一归一化逻辑（对齐 WPF 粘贴经 PreviewTextInput）
        box.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        box.AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Tunnel);
        box.TextChanged += OnTextChanged;
    }

    /// <summary>归一化选区为（起点, 长度）：Avalonia 反向选择时 SelectionStart（锚点）大于 SelectionEnd。</summary>
    private static (int Start, int Length) NormalizedSelection(TextBox box)
    {
        int a = box.SelectionStart;
        int b = box.SelectionEnd;
        return (Math.Min(a, b), Math.Abs(b - a));
    }

    private static Regex AllowedRegex(TextBox box) => GetMode(box) switch
    {
        InputFilterMode.Digits => DigitsAllowed,
        InputFilterMode.Letters => LettersAllowed,
        InputFilterMode.Hex => HexAllowed,
        _ => U16Allowed,
    };

    /// <summary>
    /// 归一化落文本计算：模拟插入后原文合法则 rawOk=true（键入路径可放行默认插入）；
    /// 否则修剪（数值模式并剥去前导 + 号）后合法则输出修剪结果与光标位，非法返回 false（拦截）。
    /// </summary>
    private static bool TryNormalize(TextBox box, string text, out string result, out int caret, out bool rawOk)
    {
        Regex allowed = AllowedRegex(box);
        // Letters 模式小写自动转大写；转换发生后默认插入路径会写回原文，须自行落文本
        bool upper = GetMode(box) == InputFilterMode.Letters;
        string input = upper ? text.ToUpperInvariant() : text;
        // 模拟本次输入落入选区后的文本（Avalonia 的 SelectionStart 是锚点，反向选择时可大于
        // SelectionEnd，须归一化，WPF 引擎始终 Start≤End）
        string current = box.Text ?? "";
        (int start, int length) = NormalizedSelection(box);
        string head = current.Remove(start, Math.Min(length, current.Length - start));
        rawOk = !upper && allowed.IsMatch(head.Insert(start, input));

        // 粘贴容错：数值模式下游解析器（U16Value.Parse/int.TryParse）接受首尾空白与前导 + 号，
        // 修剪后合法则接受修剪结果，避免带空白的复制粘贴被静默拒绝；Letters（前缀名）不含 + 号，仅修剪空白
        string normalized = upper ? input.Trim() : input.Trim().TrimStart('+');
        if (normalized.Length == 0)
        {
            result = current;
            caret = start;
            return rawOk;
        }
        string candidate = head.Insert(start, normalized);
        result = candidate;
        caret = start + normalized.Length;
        return allowed.IsMatch(candidate);
    }

    private static void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (sender is not TextBox box || e.Text is not { Length: > 0 } text) return;
        if (!TryNormalize(box, text, out string result, out int caret, out bool rawOk))
        {
            e.Handled = true;
            return;
        }
        if (rawOk) return; // 原文合法：放行默认插入路径
        e.Handled = true;
        box.Text = result;
        box.CaretIndex = caret;
    }

    /// <summary>粘贴路径：Avalonia 的 TextBox.Paste() 直接插入剪贴板文本、不触发 TextInput，
    /// 隧道拦截 Ctrl+V 后自行读剪贴板，走与键入相同的归一化逻辑（对齐 WPF 粘贴经 PreviewTextInput）。</summary>
    private static async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (e.Key != Key.V || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        e.Handled = true; // 阻止默认 Paste() 的裸插入
        Avalonia.Input.Platform.IClipboard? clipboard = TopLevel.GetTopLevel(box)?.Clipboard;
        if (clipboard is null) return;
        // Avalonia 12：剪贴板文本经 ClipboardExtensions.TryGetTextAsync 扩展读取
        string? text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text)) return;
        if (!TryNormalize(box, text, out string result, out int caret, out _)) return;
        box.Text = result;
        box.CaretIndex = caret;
    }

    private static void OnDrop(object? sender, DragEventArgs e)
    {
        if (sender is not TextBox box) return;
        string dropped = e.DataTransfer?.TryGetText() ?? "";
        if (GetMode(box) == InputFilterMode.Letters)
        {
            // 与键入同规则：小写转大写，整体合法则自行插入，否则拒绝（不落文本、无撤销记录、光标不受扰）
            string normalized = dropped.Trim().ToUpperInvariant();
            e.Handled = true;
            if (normalized.Length == 0) return;
            string current = box.Text ?? "";
            (int start, int length) = NormalizedSelection(box);
            string head = current.Remove(start, Math.Min(length, current.Length - start));
            string candidate = head.Insert(start, normalized);
            if (!AllowedRegex(box).IsMatch(candidate)) return;
            box.Text = candidate;
            box.CaretIndex = start + normalized.Length;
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

    private static void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox box) return;
        string lastValid = box.GetValue(LastValidTextProperty);
        string current = box.Text ?? "";
        if (AllowedRegex(box).IsMatch(current))
        {
            box.SetValue(LastValidTextProperty, current);
            return;
        }
        // 罕见兜底（粘贴/撤销/拖入字符集合法但结构非法的中间态）：回退最近合法文本并恢复光标/选区。
        // 注意回退赋值本身会生成撤销单元，主路径已由隧道 TextInput/Drop 拦截避免走到这里。
        if (current == lastValid) return;
        int caret = box.CaretIndex;
        (int selStart, int selLen) = NormalizedSelection(box);
        box.Text = lastValid;
        if (selLen > 0)
        {
            box.SelectionStart = Math.Min(selStart, lastValid.Length);
            box.SelectionEnd = Math.Min(box.SelectionStart + selLen, lastValid.Length);
        }
        else
        {
            box.CaretIndex = Math.Min(caret, lastValid.Length);
        }
    }
}
