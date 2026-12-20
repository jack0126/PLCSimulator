using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>输入寄存器区表格视图模型（3x 寄存器区，对应 InputRegistersView）。</summary>
public sealed class InputRegistersViewModel : RegisterAreaViewModel
{
    /// <summary>固定输入寄存器区（3x）、标题「输入寄存器」、显示基地址 0x30000（16 进制 3xxxx 记法）。</summary>
    public InputRegistersViewModel(PlcDataStore store, IAddressLockProvider? lockProvider, IStatusReporter? reporter)
        : base(store, DataArea.InputRegister, "输入寄存器", store.InputRegisterCount, 0x30000, lockProvider, reporter)
    {
    }

    /// <summary>读取当前页寄存器值刷新行（多读一个供浮点视图组合）。</summary>
    protected override void RefreshRows(FloatWordOrder order)
    {
        int readCount = Math.Min(Rows.Count + 1, AreaSize - StartIndex); // 多读一个供浮点视图用
        RefreshRegisterRows(Store.ReadInputRegisters(StartIndex, readCount), readCount, order);
    }
}
