using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>离散输入区表格视图模型（1x 位区，对应 DiscreteInputsView）。</summary>
public sealed class DiscreteInputsViewModel : RegisterAreaViewModel
{
    /// <summary>固定离散输入区（1x）、标题「离散输入」、显示基地址 0x10000（16 进制 1xxxx 记法）。</summary>
    public DiscreteInputsViewModel(PlcDataStore store, IAddressLockProvider? lockProvider, IStatusReporter? reporter)
        : base(store, DataArea.DiscreteInput, "离散输入", store.DiscreteInputCount, 0x10000, lockProvider, reporter)
    {
    }

    /// <summary>读取当前页离散输入位值刷新位行。</summary>
    protected override void RefreshRows(FloatWordOrder order)
        => RefreshBitRows(Store.ReadDiscreteInputs(StartIndex, Rows.Count), order);
}
