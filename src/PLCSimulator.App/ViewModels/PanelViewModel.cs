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
    /// <summary>按面板记法（如 X00 / Y03）创建。</summary>
    public PanelPointVm(string tag) => Tag = tag;

    /// <summary>面板记法标签（决定 X 输入 / Y 输出与点位序号）。</summary>
    public string Tag { get; }

    /// <summary>输入点用实心圆，输出点用空心圆环。</summary>
    public bool IsInput => Tag.StartsWith('X');

    /// <summary>点位别名标签（可编辑，随 Panel 节持久化，MCP 别名解析同源）。</summary>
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
    /// <summary>按寄存器记法（如 IR00 / HR05）创建。</summary>
    public PanelRegisterVm(string tag) => Tag = tag;

    /// <summary>寄存器面板记法标签。</summary>
    public string Tag { get; }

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

    /// <summary>按配置增减点位数量（保留已有标签）。</summary>
    private void ApplyCounts()
    {
        ResizePoints(XPoints, ParseCount(InputCountText), "X");
        ResizePoints(YPoints, ParseCount(OutputCountText), "Y");
        ResizeRegisters(IrPoints, ParseCount(IrCountText), "IR", WriteValueFromSlider);
        ResizeRegisters(HrPoints, ParseCount(HrCountText), "HR", WriteHrValueFromSlider);
        SaveConfig();
    }

    private void ResizePoints(ObservableCollection<PanelPointVm> points, int count, string prefix)
    {
        while (points.Count < count)
        {
            var point = new PanelPointVm($"{prefix}{points.Count:D2}");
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
            points.Add(new PanelRegisterVm($"{prefix}{points.Count:D2}") { SliderWrite = sliderWrite });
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
                _reporter.Report($"X{index:D2} 正由梯形图驱动，手动翻转已忽略");
                return;
            }
            _store.WriteDiscreteInput(index, !_store.ReadDiscreteInputs(index, 1)[0]);
            return;
        }
        index = YPoints.IndexOf(point);
        if (index >= 0 && _lockProvider.IsLocked(DataArea.Coil, index))
        {
            _reporter.Report($"Y{index:D2} 正由梯形图驱动，手动翻转已忽略");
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
        ushort? newValue = _dialogs.ShowRegisterEdit(point.Tag, point.Value);
        if (newValue is null)
        {
            return; // 用户取消编辑
        }
        if (area == DataArea.InputRegister)
        {
            _store.WriteInputRegister(index, newValue.Value);
        }
        else
        {
            _store.WriteRegister(index, newValue.Value);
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
        XLabels = XPoints.Select(p => p.Label).ToList(),
        YLabels = YPoints.Select(p => p.Label).ToList(),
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
                XPoints[i].Label = cfg.XLabels[i];
            }
            for (int i = 0; i < YPoints.Count && i < cfg.YLabels.Count; i++)
            {
                YPoints[i].Label = cfg.YLabels[i];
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
