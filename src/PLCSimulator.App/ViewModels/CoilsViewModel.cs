using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>线圈区表格视图模型（0x 位区，对应 CoilsView）。</summary>
public sealed class CoilsViewModel : RegisterAreaViewModel
{
    /// <summary>固定线圈区（0x）、标题「线圈」、显示基地址 0x0000（16 进制 0xxxx 记法）。</summary>
    public CoilsViewModel(PlcDataStore store, IAddressLockProvider? lockProvider, IStatusReporter? reporter)
        : base(store, DataArea.Coil, "线圈", store.CoilCount, 0x0000, lockProvider, reporter)
    {
    }

    /// <summary>读取当前页线圈位值刷新位行。</summary>
    protected override void RefreshRows(FloatWordOrder order)
        => RefreshBitRows(Store.ReadCoils(StartIndex, Rows.Count), order);
}
