using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>数据区表格视图模型基类：分页、地址显示与轮询刷新的共享逻辑；
/// 区域容量与显示起始地址由四区子类（Coils / DiscreteInputs / InputRegisters / HoldingRegisters）构造时传入，
/// 行数据读取由子类实现 RefreshRows（容量在 PlcDataStore 中固定，构造期快照一次即可，避免构造期虚分派）。</summary>
public abstract partial class RegisterAreaViewModel : ObservableObject
{
    private bool _oneBased = true;
    private readonly IAddressLockProvider? _lockProvider;
    private readonly IStatusReporter? _reporter;

    /// <summary>由子类传入区域、标题、容量与 16 进制显示基地址；构造期建首页行数据并回显分页信息。</summary>
    protected RegisterAreaViewModel(PlcDataStore store, DataArea area, string title,
        int areaSize, int areaBaseDisplay,
        IAddressLockProvider? lockProvider = null, IStatusReporter? reporter = null)
    {
        Store = store;
        Area = area;
        Title = title;
        AreaSize = areaSize;
        AreaBaseDisplay = areaBaseDisplay;
        _lockProvider = lockProvider;
        _reporter = reporter;
        StartAddressText = DisplayAddress(0);
        PageSizeText = DefaultPageSize.ToString();
        RebuildRows();
    }

    /// <summary>数据区存储（子类读取行数据用）。</summary>
    protected PlcDataStore Store { get; }

    /// <summary>每页行数默认值。</summary>
    public const int DefaultPageSize = 16;

    /// <summary>区域标题（页签与表头显示）。</summary>
    public string Title { get; }

    /// <summary>本视图模型负责的数据区。</summary>
    public DataArea Area { get; }

    /// <summary>当前页的行视图模型（翻页/改分页参数时重建）。</summary>
    public ObservableCollection<RegisterRow> Rows { get; } = new();

    /// <summary>分页起始的数据区偏移（0 基）。</summary>
    public int StartIndex { get; private set; }

    /// <summary>每页行数。</summary>
    public int PageSize { get; private set; } = DefaultPageSize;

    /// <summary>基地址输入（按表格「地址」列口径，随 1 基显示开关联动换算）。</summary>
    [ObservableProperty]
    private string _startAddressText = "0";

    /// <summary>每页行数输入。</summary>
    [ObservableProperty]
    private string _pageSizeText = DefaultPageSize.ToString();

    /// <summary>本数据区容量（分页钳位上界，子类构造时传入）。</summary>
    protected int AreaSize { get; }

    /// <summary>1 基显示时该区的显示基地址（16 进制前缀，子类构造时传入：0x/1x/3x/4x → 0x0000/0x10000/0x30000/0x40000）。</summary>
    protected int AreaBaseDisplay { get; }

    /// <summary>
    /// 可显示的最大数据区索引。16 进制前缀记法上限为「前缀基址 + 0xFFFF」（0x/1x/3x/4x 区即 FFFF/1FFFF/3FFFF/4FFFF），
    /// 1 基显示时末行整体加 1 会溢出到下一区前缀（如 3x 区索引 0xFFFF 显示 40000，与 4x 前缀冲突），故上限取 0xFFFE；
    /// 0 基显示时末行恰为基址 + 0xFFFF，全区可显示。
    /// </summary>
    private int MaxRowIndex => Math.Min(AreaSize - 1, 0xFFFF - (_oneBased ? 1 : 0));

    /// <summary>刷新当前分页窗口内的行数据：位区读布尔值，寄存器区读寄存器值（含浮点视图所需的额外一行）。</summary>
    protected abstract void RefreshRows(FloatWordOrder order);

    /// <summary>数据区偏移 → 表格显示地址（16 进制文本，前缀 + 4 位十六进制恰好覆盖 65536 个点位；1 基显示时整体加 1）。</summary>
    private string DisplayAddress(int storeIndex) =>
        (AreaBaseDisplay + storeIndex + (_oneBased ? 1 : 0)).ToString("X");

    /// <summary>应用分页命令（回车/跳转按钮）：同 <see cref="CommitPageInput"/>，但无论有无变化都上报结果。</summary>
    [RelayCommand]
    private void ApplyPage() => CommitPageInput(reportAlways: true);

    /// <summary>提交两框输入（任一框失去焦点、回车或跳转时调用）：解析并应用分页窗口，规范化回显输入框。
    /// 输入基地址即窗口第一行（不向下对齐页边界）；窗口末尾越过最大显示地址时按末段余量截断，
    /// 实际行数变少，但每页行数保持用户输入不变。无变化时静默，除非 <paramref name="reportAlways"/>。</summary>
    public void CommitPageInput(bool reportAlways = false)
    {
        if (!TryParsePageInputs(out int displayStart, out int pageSize, out string? error))
        {
            _reporter?.Report(error);
            StartAddressText = DisplayAddress(StartIndex);
            PageSizeText = PageSize.ToString();
            return;
        }
        bool changed = ApplyPageWindow(displayStart, pageSize);
        StartAddressText = DisplayAddress(StartIndex);
        PageSizeText = PageSize.ToString();
        if (changed || reportAlways)
        {
            _reporter?.Report($"{Title}显示 {StartAddressText}–{DisplayAddress(StartIndex + Rows.Count - 1)}");
        }
    }

    /// <summary>解析两框输入；地址需 16 进制、行数需正整数。error 供命令路径提示（仅返回 false 时非空），即时路径忽略。</summary>
    private bool TryParsePageInputs(out int displayStart, out int pageSize,
        [NotNullWhen(false)] out string? error)
    {
        displayStart = 0;
        pageSize = 0;
        error = null;
        string addressInput = StartAddressText?.Trim() ?? "";
        if (addressInput.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            addressInput = addressInput[2..];
        }
        if (!int.TryParse(addressInput, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out displayStart))
        {
            error = $"{Title}基地址无效（需 16 进制），已还原";
            return false;
        }
        if (!int.TryParse(PageSizeText?.Trim(), out pageSize) || pageSize < 1)
        {
            error = $"{Title}每页行数无效，已还原";
            return false;
        }
        return true;
    }

    /// <summary>按解析结果应用分页窗口：输入基地址即窗口第一行，不向下对齐页边界；窗口末尾越过最大显示地址
    /// （如 3x 区 3FFFF）时实际行数由 RebuildRows 按末段余量截断，PageSize 仍保持用户输入（末段少显示几行）。
    /// 返回窗口是否发生变化。</summary>
    private bool ApplyPageWindow(int displayStart, int pageSize)
    {
        int start = Math.Clamp(displayStart - AreaBaseDisplay - (_oneBased ? 1 : 0), 0, MaxRowIndex);
        pageSize = Math.Clamp(pageSize, 1, MaxRowIndex + 1);
        if (start == StartIndex && pageSize == PageSize)
        {
            return false;
        }
        StartIndex = start;
        PageSize = pageSize;
        RebuildRows();
        return true;
    }

    /// <summary>前一页：窗口整体前移一页，已在首页时提示不动。</summary>
    [RelayCommand]
    private void PrevPage() => ShiftPage(-1);

    /// <summary>后一页：窗口整体后移一页，已在末页时提示不动。</summary>
    [RelayCommand]
    private void NextPage() => ShiftPage(1);

    private void ShiftPage(int delta)
    {
        int start = Math.Clamp(StartIndex + delta * PageSize, 0, Math.Max(0, MaxRowIndex + 1 - PageSize));
        if (start == StartIndex)
        {
            _reporter?.Report($"{Title}已在{(delta < 0 ? "第一" : "最后")}页");
            return;
        }
        StartIndex = start;
        RebuildRows();
        StartAddressText = DisplayAddress(StartIndex);
        _reporter?.Report($"{Title}显示 {StartAddressText}–{DisplayAddress(StartIndex + Rows.Count - 1)}");
    }

    /// <summary>按当前分页窗口重建行集合（窗口末尾不超过最大显示地址）。</summary>
    private void RebuildRows()
    {
        Rows.Clear();
        int count = Math.Max(0, Math.Min(PageSize, MaxRowIndex + 1 - StartIndex));
        for (int i = 0; i < count; i++)
        {
            Rows.Add(new RegisterRow(Store, Area, StartIndex + i, _lockProvider, _reporter));
        }
    }

    /// <summary>轮询刷新入口：处理 1 基显示切换后委托子类读取当前窗口行数据。</summary>
    public void Refresh(FloatWordOrder order, bool oneBased)
    {
        if (oneBased != _oneBased)
        {
            // 1 基显示开关切换后，可显示上限随记法变化（1 基时末行溢出下一区前缀不可显示），
            // 窗口整体收口到「起点 ≤ 上限-页大小」保证整窗可见，输入框按新口径回显
            _oneBased = oneBased;
            int maxStart = Math.Max(0, MaxRowIndex + 1 - PageSize);
            if (StartIndex > maxStart || PageSize > MaxRowIndex + 1)
            {
                PageSize = Math.Min(PageSize, MaxRowIndex + 1);
                StartIndex = Math.Clamp(StartIndex, 0, Math.Max(0, MaxRowIndex + 1 - PageSize));
                RebuildRows();
            }
            StartAddressText = DisplayAddress(StartIndex);
        }

        if (Rows.Count == 0)
        {
            return;
        }
        RefreshRows(order);
    }

    /// <summary>位区行数据回写：逐行更新布尔值与显示地址。</summary>
    private protected void RefreshBitRows(bool[] bits, FloatWordOrder order)
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            Rows[i].Refresh(bits[i], 0, 0, false, order, DisplayAddress(StartIndex + i));
        }
    }

    /// <summary>寄存器区行数据回写：多读的一行供浮点视图拼接高位字。</summary>
    private protected void RefreshRegisterRows(ushort[] values, int readCount, FloatWordOrder order)
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            bool hasNext = i + 1 < readCount;
            Rows[i].Refresh(false, values[i], hasNext ? values[i + 1] : values[i], hasNext, order, DisplayAddress(StartIndex + i));
        }
    }
}
