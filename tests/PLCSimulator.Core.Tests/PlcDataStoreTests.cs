using PLCSimulator.Core.Data;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class PlcDataStoreTests
{
    [Fact]
    public void WriteAndReadCoils()
    {
        var store = new PlcDataStore();

        store.WriteCoil(0, true);
        store.WriteCoil(65535, true);

        Assert.Equal([true, false, false, false], store.ReadCoils(0, 4));
        Assert.Equal([true], store.ReadCoils(65535, 1));
    }

    [Fact]
    public void WriteAndReadCoils_Bulk()
    {
        var store = new PlcDataStore();
        bool[] values = [true, false, true, true];

        store.WriteCoils(10, values);

        Assert.Equal(values, store.ReadCoils(10, 4));
        Assert.False(store.ReadCoils(9, 1)[0]);
        Assert.False(store.ReadCoils(14, 1)[0]);
    }

    [Fact]
    public void WriteAndReadHoldingRegisters()
    {
        var store = new PlcDataStore();

        store.WriteRegister(40000, 0xABCD);
        store.WriteRegisters(100, [1, 2, 3]);

        Assert.Equal(0xABCD, store.ReadHoldingRegisters(40000, 1)[0]);
        Assert.Equal([1, 2, 3], store.ReadHoldingRegisters(100, 3));
    }

    [Fact]
    public void AreasAreIndependent()
    {
        var store = new PlcDataStore();

        store.WriteRegister(5, 123);

        Assert.Equal(123, store.ReadHoldingRegisters(5, 1)[0]);
        Assert.Equal((ushort)0, store.ReadInputRegisters(5, 1)[0]);
    }

    [Fact]
    public void WriteDiscreteInputAndInputRegister()
    {
        var store = new PlcDataStore();

        store.WriteDiscreteInput(3, true);
        store.WriteInputRegister(7, 999);

        Assert.Equal([true], store.ReadDiscreteInputs(3, 1));
        Assert.Equal([999], store.ReadInputRegisters(7, 1));
        // 与线圈/保持寄存器区互不影响
        Assert.Equal([false], store.ReadCoils(3, 1));
        Assert.Equal((ushort)0, store.ReadHoldingRegisters(7, 1)[0]);
    }

    [Fact]
    public void InvalidRange_Throws()
    {
        var store = new PlcDataStore(coilCount: 16);

        Assert.Throws<ArgumentOutOfRangeException>(() => store.ReadCoils(8, 16));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.ReadCoils(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.ReadCoils(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.WriteCoils(15, [true, true]));
    }

    [Fact]
    public void ResetAll_ClearsAllAreas()
    {
        var store = new PlcDataStore();

        store.WriteCoil(0, true);
        store.WriteCoil(65535, true);
        store.WriteDiscreteInput(3, true);
        store.WriteInputRegister(7, 999);
        store.WriteRegister(40000, 0xABCD);
        store.WriteRegisters(100, [1, 2, 3]);

        store.ResetAll();

        Assert.False(store.ReadCoils(0, 1)[0]);
        Assert.False(store.ReadCoils(65535, 1)[0]);
        Assert.False(store.ReadDiscreteInputs(3, 1)[0]);
        Assert.Equal((ushort)0, store.ReadInputRegisters(7, 1)[0]);
        Assert.Equal((ushort)0, store.ReadHoldingRegisters(40000, 1)[0]);
        Assert.Equal([(ushort)0, (ushort)0, (ushort)0], store.ReadHoldingRegisters(100, 3));
    }
}
