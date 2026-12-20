using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>保持寄存器区表格视图模型（4x 寄存器区，对应 HoldingRegistersView）。</summary>
public sealed class HoldingRegistersViewModel : RegisterAreaViewModel
{
    /// <summary>固定保持寄存器区（4x）、标题「保持寄存器」、显示基地址 0x40000（16 进制 4xxxx 记法）。</summary>
    public HoldingRegistersViewModel(PlcDataStore store, IAddressLockProvider? lockProvider, IStatusReporter? reporter)
        : base(store, DataArea.HoldingRegister, "保持寄存器", store.HoldingRegisterCount, 0x40000, lockProvider, reporter)
    {
    }

    /// <summary>读取当前页寄存器值刷新行（多读一个供浮点视图组合）。</summary>
    protected override void RefreshRows(FloatWordOrder order)
    {
        int readCount = Math.Min(Rows.Count + 1, AreaSize - StartIndex); // 多读一个供浮点视图用
        RefreshRegisterRows(Store.ReadHoldingRegisters(StartIndex, readCount), readCount, order);
    }
}
