using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>面板点位：标签可编辑，指示灯反映实时状态，点击可翻转。</summary>
public partial class PanelPointVm : ObservableObject
{
    /// <summary>按区前缀与序号创建（isInput 决定输入实心圆 / 输出空心环，不再依赖前缀文本判断）。</summary>
    public PanelPointVm(string prefix, int index, bool isInput)
    {
        Index = index;
        IsInput = isInput;
        _tag = $"{prefix}{index:D2}";
    }

    /// <summary>点位序号（区首地址起算，前缀改名后据此重建 <see cref="Tag"/>）。</summary>
    public int Index { get; }

    /// <summary>面板记法标签（区前缀 + 两位序号，如 X00 / I03；前缀可在配置页自定义）。</summary>
    [ObservableProperty]
    private string _tag;

    /// <summary>输入点用实心圆，输出点用空心圆环。</summary>
    public bool IsInput { get; }

    /// <summary>区前缀改名后重建标签（端口说明 Label 不受影响）。</summary>
    internal void SetPrefix(string prefix) => Tag = $"{prefix}{Index:D2}";

    /// <summary>端口说明标签（可编辑，随 Panel 节持久化，MCP 端口说明展示同源）。</summary>
    [ObservableProperty]
    private string _label = "";

    /// <summary>当前导通状态（200ms 轮询刷新）。</summary>
    [ObservableProperty]
    private bool _isOn;

    /// <summary>指示灯填充色：输入实心圆（红=无信号，绿=有信号），输出透明只显空心环。</summary>
    public string LedFill => IsInput ? (IsOn ? "#00B84D" : "#E53935") : "Transparent";
    /// <summary>指示灯描边色：输入为实心圆同系深色边，输出为空心环的红/绿色。</summary>
    public string LedStroke => IsInput
        ? (IsOn ? "#009A40" : "#C62828")
        : (IsOn ? "#00B84D" : "#E53935");

    partial void OnIsOnChanged(bool value)
    {
        OnPropertyChanged(nameof(LedFill));
        OnPropertyChanged(nameof(LedStroke));
    }
}

/// <summary>面板寄存器点位：显示输入/保持寄存器实时值。</summary>
public partial class PanelRegisterVm : ObservableObject
{
    /// <summary>按区前缀与序号创建。</summary>
    public PanelRegisterVm(string prefix, int index)
    {
        Index = index;
        _tag = $"{prefix}{index:D2}";
    }

    /// <summary>寄存器序号（区首地址起算，前缀改名后据此重建 <see cref="Tag"/>）。</summary>
    public int Index { get; }

    /// <summary>寄存器面板记法标签（区前缀 + 两位序号，前缀可在配置页自定义）。</summary>
    [ObservableProperty]
    private string _tag;

    /// <summary>区前缀改名后重建标签（端口说明 Label 不受影响）。</summary>
    internal void SetPrefix(string prefix) => Tag = $"{prefix}{Index:D2}";

    /// <summary>寄存器端口说明（经修改对话框编辑，随 Panel 节持久化）。</summary>
    [ObservableProperty]
    private string _label = "";

    /// <summary>行 ToolTip：已设端口说明时显示端口说明，否则提示双击编辑。</summary>
    public string RowToolTip => string.IsNullOrWhiteSpace(Label) ? "双击编辑端口" : $"双击编辑端口：{Tag}（{Label}）";

    partial void OnLabelChanged(string value) => OnPropertyChanged(nameof(RowToolTip));

    partial void OnTagChanged(string value) => OnPropertyChanged(nameof(RowToolTip));

    /// <summary>当前寄存器值（200ms 轮询刷新）。</summary>
    [ObservableProperty]
    private ushort _value;

    /// <summary>滑块弹窗是否打开（行触发按钮切换，点击弹窗外部自动关闭）。</summary>
    [ObservableProperty]
    private bool _sliderOpen;

    /// <summary>滑块拖动时的写入回调（IR/HR 行由 PanelViewModel 分别注入对应数据区的写入委托）。</summary>
    internal Action<PanelRegisterVm, ushort>? SliderWrite;

    /// <summary>竖向滑块绑定值：拖动经回调写入数据区并即时回显 <see cref="Value"/>，不等 200ms 轮询。</summary>
    public ushort SliderValue
    {
        get => Value;
        set
        {
            if (value == Value || SliderWrite is null)
            {
                return;
            }
            SliderWrite(this, value);
            Value = value;
        }
    }

    partial void OnSliderOpenChanged(bool value)
    {
        // 绑定只在源属性变化时同步；弹窗打开瞬间手动推一次，让滑块定位到当前寄存器值
        if (value)
        {
            OnPropertyChanged(nameof(SliderValue));
        }
    }

    partial void OnValueChanged(ushort value)
    {
        // 弹窗打开期间不把轮询值回推给滑块：轮询最多滞后 200ms，回推会在拖动中把滑块拽回旧位置造成卡顿；
        // 拖动写入已在 SliderValue 中即时更新 Value，关闭弹窗后下一次轮询自然重同步
        if (!SliderOpen)
        {
            OnPropertyChanged(nameof(SliderValue));
        }
    }
}

/// <summary>面板监视视图模型：X 输入 / Y 输出点位与模拟量寄存器监视，标签与配置随 settings.json 的 Panel 节持久化；
/// 经 <see cref="IPanelSnapshotProvider"/> 向 MCP 服务暴露配置快照。</summary>
public partial class PanelViewModel : ObservableObject, IPanelSnapshotProvider
{
    private static readonly string s_legacyConfigPath = Path.Combine(AppContext.BaseDirectory, "panel.json");

    private readonly PlcDataStore _store;
    private readonly IAddressLockProvider _lockProvider;
    private readonly IStatusReporter _reporter;
    private readonly IDialogService _dialogs;
    private readonly Action _persistRequested;

    /// <summary>X 输入点位集合（按配置数量重建）。</summary>
    public ObservableCollection<PanelPointVm> XPoints { get; }
    /// <summary>Y 输出点位集合（按配置数量重建）。</summary>
    public ObservableCollection<PanelPointVm> YPoints { get; }
    /// <summary>IR 输入寄存器监视集合。</summary>
    public ObservableCollection<PanelRegisterVm> IrPoints { get; }
    /// <summary>HR 保持寄存器监视集合。</summary>
    public ObservableCollection<PanelRegisterVm> HrPoints { get; }

    /// <summary>X 输入点位数文本（配置页输入框；解析限幅 1~256 后应用并落盘）。</summary>
    [ObservableProperty]
    private string _inputCountText = "12";

    /// <summary>Y 输出点位数文本（配置页输入框；解析限幅 1~256 后应用并落盘）。</summary>
    [ObservableProperty]
    private string _outputCountText = "12";

    /// <summary>IR 寄存器数量文本（配置页输入框；解析限幅 1~256 后应用并落盘）。</summary>
    [ObservableProperty]
    private string _irCountText = "8";

    /// <summary>HR 寄存器数量文本（配置页输入框；解析限幅 1~256 后应用并落盘）。</summary>
    [ObservableProperty]
    private string _hrCountText = "8";

    partial void OnInputCountTextChanged(string value) => ApplyCounts();

    partial void OnOutputCountTextChanged(string value) => ApplyCounts();

    partial void OnIrCountTextChanged(string value) => ApplyCounts();

    partial void OnHrCountTextChanged(string value) => ApplyCounts();

    private static int ParseCount(string? text) => int.TryParse(text?.Trim(), out int n) ? Math.Clamp(n, 1, 256) : 1;

    /// <summary>离散输入区前缀文本（配置页输入框；1~4 位 ASCII 字母，自动转大写，四区互不重复且不占用他区规范名）。</summary>
    [ObservableProperty]
    private string _inputPrefixText = Notation.CanonicalInput;

    /// <summary>线圈区前缀文本（配置页输入框）。</summary>
    [ObservableProperty]
    private string _outputPrefixText = Notation.CanonicalOutput;

    /// <summary>输入寄存器区前缀文本（配置页输入框）。</summary>
    [ObservableProperty]
    private string _irPrefixText = Notation.CanonicalInputRegister;

    /// <summary>保持寄存器区前缀文本（配置页输入框）。</summary>
    [ObservableProperty]
    private string _hrPrefixText = Notation.CanonicalHoldingRegister;

    /// <summary>四区前缀的读写入口（kind 选择对应 Notation 属性）。</summary>
    private enum PrefixKind { Input, Output, Ir, Hr }

    private string GetPrefix(PrefixKind kind) => kind switch
    {
        PrefixKind.Input => Notation.Input,
        PrefixKind.Output => Notation.Output,
        PrefixKind.Ir => Notation.InputRegister,
        _ => Notation.HoldingRegister,
    };

    private void SetNotationPrefix(PrefixKind kind, string value)
    {
        switch (kind)
        {
            case PrefixKind.Input: Notation.Input = value; break;
            case PrefixKind.Output: Notation.Output = value; break;
            case PrefixKind.Ir: Notation.InputRegister = value; break;
            default: Notation.HoldingRegister = value; break;
        }
    }

    private void SetPrefixText(PrefixKind kind, string value)
    {
        switch (kind)
        {
            case PrefixKind.Input: InputPrefixText = value; break;
            case PrefixKind.Output: OutputPrefixText = value; break;
            case PrefixKind.Ir: IrPrefixText = value; break;
            default: HrPrefixText = value; break;
        }
    }

    /// <summary>回写输入框文本时挂起应用逻辑，避免"非法回退"再次触发校验形成递归。</summary>
    private bool _syncingPrefix;

    partial void OnInputPrefixTextChanged(string value) => ApplyPrefix(PrefixKind.Input, value);

    partial void OnOutputPrefixTextChanged(string value) => ApplyPrefix(PrefixKind.Output, value);

    partial void OnIrPrefixTextChanged(string value) => ApplyPrefix(PrefixKind.Ir, value);

    partial void OnHrPrefixTextChanged(string value) => ApplyPrefix(PrefixKind.Hr, value);

    /// <summary>校验并应用区前缀改名：非法（非大写字母/超长/与他区重复/占用他区规范名）时提示并回退输入框；
    /// 合法则更新全局 <see cref="Notation"/>、原地重建该区点位 Tag（保留端口说明）并落盘。</summary>
    private void ApplyPrefix(PrefixKind kind, string value)
    {
        if (_syncingPrefix)
        {
            return;
        }
        string current = GetPrefix(kind);
        string upper = value?.Trim().ToUpperInvariant() ?? "";
        bool valid = upper.Length is >= 1 and <= 4;
        if (valid)
        {
            foreach (char ch in upper)
            {
                if (!char.IsAsciiLetter(ch))
                {
                    valid = false;
                    break;
                }
            }
        }
        if (!valid)
        {
            _reporter.Report($"区前缀 \"{value}\" 无效：应为 1~4 位大写字母（如 X / IR / AVI），已还原为 {current}");
            RevertPrefixText(kind, current);
            return;
        }
        var others = new[] { PrefixKind.Input, PrefixKind.Output, PrefixKind.Ir, PrefixKind.Hr }
            .Where(k => k != kind).Select(GetPrefix);
        if (others.Contains(upper, StringComparer.OrdinalIgnoreCase))
        {
            _reporter.Report($"区前缀 \"{upper}\" 与其他区重复，四个区前缀必须互不相同，已还原为 {current}");
            RevertPrefixText(kind, current);
            return;
        }
        // 其他区的规范名是保留字：内部记法与梯形图 XML 恒按规范名解析/持久化，若被窃取为自定义前缀，
        // 规范名地址会被优先解释到本区（触点静默读错数据区），故禁止
        string[] reserved = { Notation.CanonicalInput, Notation.CanonicalOutput, Notation.CanonicalInputRegister, Notation.CanonicalHoldingRegister };
        string selfCanonical = kind switch
        {
            PrefixKind.Input => Notation.CanonicalInput,
            PrefixKind.Output => Notation.CanonicalOutput,
            PrefixKind.Ir => Notation.CanonicalInputRegister,
            _ => Notation.CanonicalHoldingRegister,
        };
        if (upper != selfCanonical && reserved.Contains(upper, StringComparer.OrdinalIgnoreCase))
        {
            _reporter.Report($"区前缀 \"{upper}\" 是其他区的默认记法（保留名，梯形图文件按其持久化地址），不能用作自定义名，已还原为 {current}");
            RevertPrefixText(kind, current);
            return;
        }
        if (upper == current)
        {
            return;
        }
        SetNotationPrefix(kind, upper);
        switch (kind)
        {
            case PrefixKind.Input:
                foreach (PanelPointVm p in XPoints) p.SetPrefix(upper);
                break;
            case PrefixKind.Output:
                foreach (PanelPointVm p in YPoints) p.SetPrefix(upper);
                break;
            case PrefixKind.Ir:
                foreach (PanelRegisterVm p in IrPoints) p.SetPrefix(upper);
                break;
            default:
                foreach (PanelRegisterVm p in HrPoints) p.SetPrefix(upper);
                break;
        }
        OnPropertyChanged(nameof(InputTerminalLabel));
        OnPropertyChanged(nameof(OutputTerminalLabel));
        SaveConfig();
    }

    private void RevertPrefixText(PrefixKind kind, string current)
    {
        _syncingPrefix = true;
        try
        {
            SetPrefixText(kind, current);
        }
        finally
        {
            _syncingPrefix = false;
        }
    }

    /// <summary>面板左侧接线端子文字（跟随输入区前缀）。</summary>
    public string InputTerminalLabel => $"输  入  端  （{Notation.Input}）";

    /// <summary>面板右侧接线端子文字（跟随输出区前缀）。</summary>
    public string OutputTerminalLabel => $"输  出  端  （{Notation.Output}）";

    /// <summary>端口说明是否可编辑（任一服务运行中锁定，X/Y 行内输入框与 IR/HR 编辑对话框共用，由主 VM 启停时更新）。</summary>
    [ObservableProperty]
    private bool _canEditLabel = true;

    /// <summary>注入数据区、地址锁定、状态上报、对话框服务与持久化回调（配置变更时回写 settings.json）。</summary>
    public PanelViewModel(PlcDataStore store, IAddressLockProvider lockProvider, IStatusReporter reporter,
        IDialogService dialogs, Action persistRequested)
    {
        _store = store;
        _lockProvider = lockProvider;
        _reporter = reporter;
        _dialogs = dialogs;
        _persistRequested = persistRequested;

        XPoints = [];
        YPoints = [];
        IrPoints = [];
        HrPoints = [];
        // 构造期建点会触发 ApplyCounts，此时主 VM 尚未完成装配（SaveSettings 会引用其 Panel 属性），先挂起落盘
        _suppressPersist = true;
        try
        {
            ApplyCounts();
        }
        finally
        {
            _suppressPersist = false;
        }
    }

    /// <summary>按配置增减点位数量（保留已有标签，前缀取 <see cref="Notation"/> 当前配置）。</summary>
    private void ApplyCounts()
    {
        ResizePoints(XPoints, ParseCount(InputCountText), isInput: true);
        ResizePoints(YPoints, ParseCount(OutputCountText), isInput: false);
        ResizeRegisters(IrPoints, ParseCount(IrCountText), Notation.InputRegister, WriteValueFromSlider);
        ResizeRegisters(HrPoints, ParseCount(HrCountText), Notation.HoldingRegister, WriteHrValueFromSlider);
        SaveConfig();
    }

    private void ResizePoints(ObservableCollection<PanelPointVm> points, int count, bool isInput)
    {
        string prefix = isInput ? Notation.Input : Notation.Output;
        while (points.Count < count)
        {
            var point = new PanelPointVm(prefix, points.Count, isInput);
            point.PropertyChanged += ChildConfigChanged;
            points.Add(point);
        }
        while (points.Count > count)
        {
            PanelPointVm last = points[^1];
            last.PropertyChanged -= ChildConfigChanged;
            points.Remove(last);
        }
    }

    private static void ResizeRegisters(ObservableCollection<PanelRegisterVm> points, int count, string prefix,
        Action<PanelRegisterVm, ushort>? sliderWrite = null)
    {
        while (points.Count < count)
        {
            points.Add(new PanelRegisterVm(prefix, points.Count) { SliderWrite = sliderWrite });
        }
        while (points.Count > count)
        {
            points.RemoveAt(points.Count - 1);
        }
    }

    /// <summary>UI 定时器调用：刷新指示灯与模拟量。</summary>
    public void Refresh()
    {
        bool[] inputs = _store.ReadDiscreteInputs(0, XPoints.Count);
        bool[] outputs = _store.ReadCoils(0, YPoints.Count);
        ushort[] ir = _store.ReadInputRegisters(0, IrPoints.Count);
        ushort[] hr = _store.ReadHoldingRegisters(0, HrPoints.Count);
        for (int i = 0; i < XPoints.Count; i++)
        {
            XPoints[i].IsOn = inputs[i];
        }
        for (int i = 0; i < YPoints.Count; i++)
        {
            YPoints[i].IsOn = outputs[i];
        }
        for (int i = 0; i < IrPoints.Count; i++)
        {
            IrPoints[i].Value = ir[i];
        }
        for (int i = 0; i < HrPoints.Count; i++)
        {
            HrPoints[i].Value = hr[i];
        }
    }

    [RelayCommand]
    private void TogglePoint(PanelPointVm? point)
    {
        if (point is null)
        {
            return;
        }
        int index = XPoints.IndexOf(point);
        if (index >= 0)
        {
            if (_lockProvider.IsLocked(DataArea.DiscreteInput, index))
            {
                _reporter.Report($"{point.Tag} 正由梯形图驱动，手动翻转已忽略");
                return;
            }
            _store.WriteDiscreteInput(index, !_store.ReadDiscreteInputs(index, 1)[0]);
            return;
        }
        index = YPoints.IndexOf(point);
        if (index >= 0 && _lockProvider.IsLocked(DataArea.Coil, index))
        {
            _reporter.Report($"{point.Tag} 正由梯形图驱动，手动翻转已忽略");
            return;
        }
        if (index >= 0)
        {
            _store.WriteCoil(index, !_store.ReadCoils(index, 1)[0]);
        }
    }

    /// <summary>IR 滑块拖动写入：直接写入对应输入寄存器（梯形图锁定已在弹窗打开前拦截）。</summary>
    private void WriteValueFromSlider(PanelRegisterVm point, ushort value)
    {
        int index = IrPoints.IndexOf(point);
        if (index >= 0)
        {
            _store.WriteInputRegister(index, value);
        }
    }

    /// <summary>HR 滑块拖动写入：直接写入对应保持寄存器（梯形图锁定已在弹窗打开前拦截）。</summary>
    private void WriteHrValueFromSlider(PanelRegisterVm point, ushort value)
    {
        int index = HrPoints.IndexOf(point);
        if (index >= 0)
        {
            _store.WriteRegister(index, value);
        }
    }

    /// <summary>寄存器行触发按钮：地址被梯形图驱动时提示并拒绝打开，否则切换竖向滑块弹窗（同时收起其他行的弹窗）。</summary>
    [RelayCommand]
    private void ToggleSlider(PanelRegisterVm? point)
    {
        if (point is null)
        {
            return;
        }
        DataArea area;
        int index = IrPoints.IndexOf(point);
        if (index >= 0)
        {
            area = DataArea.InputRegister;
        }
        else
        {
            index = HrPoints.IndexOf(point);
            if (index < 0)
            {
                return;
            }
            area = DataArea.HoldingRegister;
        }
        if (_lockProvider.IsLocked(area, index))
        {
            _reporter.Report($"{point.Tag} 正由梯形图驱动，滑块调节已忽略");
            return;
        }
        bool opening = !point.SliderOpen;
        if (opening)
        {
            foreach (PanelRegisterVm other in IrPoints)
            {
                other.SliderOpen = false;
            }
            foreach (PanelRegisterVm other in HrPoints)
            {
                other.SliderOpen = false;
            }
        }
        point.SliderOpen = opening;
    }

    /// <summary>双击寄存器显示框：弹出对话框修改对应寄存器值（引擎锁定时提示并忽略）。</summary>
    [RelayCommand]
    private void EditRegister(PanelRegisterVm point)
    {
        DataArea area;
        int index = IrPoints.IndexOf(point);
        if (index >= 0)
        {
            area = DataArea.InputRegister;
        }
        else
        {
            index = HrPoints.IndexOf(point);
            if (index < 0)
            {
                return;
            }
            area = DataArea.HoldingRegister;
        }
        if (_lockProvider.IsLocked(area, index))
        {
            _reporter.Report($"{point.Tag} 正由梯形图驱动，手动修改已忽略");
            return;
        }
        (ushort Value, string Label)? edit = _dialogs.ShowPointEdit(point.Tag, point.Value, point.Label, CanEditLabel);
        if (edit is null)
        {
            return; // 用户取消编辑
        }
        // 对话框返回值已去首尾空白，与原值比较需同样 Trim，避免未编辑说明时因存量空白差异被误判为已修改（运行中还会绕过锁定落盘）
        if (edit.Value.Label != point.Label.Trim())
        {
            // 弹窗前 CanEditLabel 为 true 但停留期间服务启动时，说明输入框已渲染为可编辑，写回前复查避免绕过锁定落盘
            if (CanEditLabel)
            {
                point.Label = edit.Value.Label;
                SaveConfig();
            }
            else
            {
                _reporter.Report($"{point.Tag} 服务运行中，端口说明修改已忽略");
            }
        }
        // 模态窗口期内引擎可能开始驱动该地址，写入前复查锁定（与弹窗前检查同语义）
        if (_lockProvider.IsLocked(area, index))
        {
            _reporter.Report($"{point.Tag} 正由梯形图驱动，手动修改已忽略");
        }
        else if (area == DataArea.InputRegister)
        {
            _store.WriteInputRegister(index, edit.Value.Value);
        }
        else
        {
            _store.WriteRegister(index, edit.Value.Value);
        }
    }

    /// <summary>双击 X/Y 端口说明框：弹出对话框编辑通断值与说明，确定后一并更新（地址被梯形图驱动时提示并忽略）。</summary>
    [RelayCommand]
    private void EditPoint(PanelPointVm? point)
    {
        if (point is null)
        {
            return;
        }
        DataArea area;
        int index = XPoints.IndexOf(point);
        if (index >= 0)
        {
            area = DataArea.DiscreteInput;
        }
        else
        {
            index = YPoints.IndexOf(point);
            if (index < 0)
            {
                return;
            }
            area = DataArea.Coil;
        }
        if (_lockProvider.IsLocked(area, index))
        {
            _reporter.Report($"{point.Tag} 正由梯形图驱动，手动修改已忽略");
            return;
        }
        bool current = area == DataArea.DiscreteInput
            ? _store.ReadDiscreteInputs(index, 1)[0]
            : _store.ReadCoils(index, 1)[0];
        (bool Value, string Label)? edit = _dialogs.ShowPointEdit(point.Tag, current, point.Label, CanEditLabel);
        if (edit is null)
        {
            return; // 用户取消编辑
        }
        // 对话框返回值已去首尾空白，与原值比较需同样 Trim，避免未编辑说明时因存量空白差异被误判为已修改（运行中还会绕过锁定落盘）
        if (edit.Value.Label != point.Label.Trim())
        {
            // 弹窗前 CanEditLabel 为 true 但停留期间服务启动时，说明输入框已渲染为可编辑，写回前复查避免绕过锁定落盘
            if (CanEditLabel)
            {
                point.Label = edit.Value.Label; // ChildConfigChanged 监听 Label 变化自动持久化
            }
            else
            {
                _reporter.Report($"{point.Tag} 服务运行中，端口说明修改已忽略");
            }
        }
        if (edit.Value.Value != current)
        {
            // 模态窗口期内引擎可能开始驱动该地址，写入前复查锁定（与弹窗前检查同语义）
            if (_lockProvider.IsLocked(area, index))
            {
                _reporter.Report($"{point.Tag} 正由梯形图驱动，手动修改已忽略");
            }
            else if (area == DataArea.DiscreteInput)
            {
                _store.WriteDiscreteInput(index, edit.Value.Value);
            }
            else
            {
                _store.WriteCoil(index, edit.Value.Value);
            }
        }
    }

    // ---------- 配置持久化 ----------

    private void ChildConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PanelPointVm.Label))
        {
            SaveConfig();
        }
    }

    /// <summary>加载期间挂起落盘，避免用未加载完的内存状态覆盖 settings.json 并消除重复写盘。</summary>
    private bool _suppressPersist;

    private void SaveConfig()
    {
        if (!_suppressPersist)
        {
            _persistRequested();
        }
    }

    /// <summary>捕获当前面板配置，供 SettingsStore 写入 settings.json 的 Panel 节。</summary>
    public SettingsStore.PanelConfig CaptureConfig() => new()
    {
        InputCount = ParseCount(InputCountText),
        OutputCount = ParseCount(OutputCountText),
        IrCount = ParseCount(IrCountText),
        HrCount = ParseCount(HrCountText),
        InputPrefix = Notation.Input,
        OutputPrefix = Notation.Output,
        IrPrefix = Notation.InputRegister,
        HrPrefix = Notation.HoldingRegister,
        // 采集时统一去首尾空白，与寄存器对话框编辑路径（返回值恒 Trim）保持同一规范化口径
        XLabels = XPoints.Select(p => p.Label.Trim()).ToList(),
        YLabels = YPoints.Select(p => p.Label.Trim()).ToList(),
        IrLabels = IrPoints.Select(p => p.Label.Trim()).ToList(),
        HrLabels = HrPoints.Select(p => p.Label.Trim()).ToList(),
    };

    /// <summary>应用已保存的面板配置；计数与默认值相同时属性 setter 不触发 ApplyCounts，先显式建点再回填标签。</summary>
    public void ApplyConfig(SettingsStore.PanelConfig? cfg)
    {
        if (cfg is null)
        {
            return;
        }
        _suppressPersist = true;
        try
        {
            // 先应用区前缀（setter 内更新 Notation 并重建已有点位 Tag），再建点使新前缀生效
            InputPrefixText = Notation.Normalize(cfg.InputPrefix, Notation.CanonicalInput);
            OutputPrefixText = Notation.Normalize(cfg.OutputPrefix, Notation.CanonicalOutput);
            IrPrefixText = Notation.Normalize(cfg.IrPrefix, Notation.CanonicalInputRegister);
            HrPrefixText = Notation.Normalize(cfg.HrPrefix, Notation.CanonicalHoldingRegister);
            if (cfg.InputCount > 0)
            {
                InputCountText = cfg.InputCount.ToString();
            }
            if (cfg.OutputCount > 0)
            {
                OutputCountText = cfg.OutputCount.ToString();
            }
            if (cfg.IrCount > 0)
            {
                IrCountText = cfg.IrCount.ToString();
            }
            if (cfg.HrCount > 0)
            {
                HrCountText = cfg.HrCount.ToString();
            }
            ApplyCounts();
            for (int i = 0; i < XPoints.Count && i < cfg.XLabels.Count; i++)
            {
                XPoints[i].Label = cfg.XLabels[i].Trim();
            }
            for (int i = 0; i < YPoints.Count && i < cfg.YLabels.Count; i++)
            {
                YPoints[i].Label = cfg.YLabels[i].Trim();
            }
            for (int i = 0; i < IrPoints.Count && i < cfg.IrLabels.Count; i++)
            {
                IrPoints[i].Label = cfg.IrLabels[i].Trim();
            }
            for (int i = 0; i < HrPoints.Count && i < cfg.HrLabels.Count; i++)
            {
                HrPoints[i].Label = cfg.HrLabels[i].Trim();
            }
        }
        finally
        {
            _suppressPersist = false;
        }
    }

    /// <summary>一次性迁移：读取旧版独立文件 panel.json（settings.json 尚无 Panel 节时使用）；缺失或损坏返回 null。</summary>
    public static SettingsStore.PanelConfig? LoadLegacyFileConfig()
    {
        try
        {
            if (File.Exists(s_legacyConfigPath))
            {
                return JsonSerializer.Deserialize<SettingsStore.PanelConfig>(File.ReadAllText(s_legacyConfigPath));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 旧配置损坏时忽略，使用默认值
        }
        return null;
    }
}
