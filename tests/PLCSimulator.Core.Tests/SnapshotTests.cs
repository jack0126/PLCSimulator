using PLCSimulator.Core.Data;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class SnapshotTests
{
    [Fact]
    public void CaptureRestore_Roundtrip_Values()
    {
        var source = new PlcDataStore();
        source.WriteCoil(3, true);
        source.WriteCoil(100, true);
        source.WriteDiscreteInput(7, true);
        source.WriteInputRegister(50, 1234);
        source.WriteRegisters(10, [0x1111, 0x2222]);

        string json = SnapshotService.Capture(source);

        var target = new PlcDataStore();
        List<string> errors = SnapshotService.Apply(target, json);

        Assert.Empty(errors);
        Assert.True(target.ReadCoils(3, 1)[0]);
        Assert.True(target.ReadCoils(100, 1)[0]);
        Assert.False(target.ReadCoils(4, 1)[0]);
        Assert.True(target.ReadDiscreteInputs(7, 1)[0]);
        Assert.Equal(1234, target.ReadInputRegisters(50, 1)[0]);
        Assert.Equal([0x1111, 0x2222], target.ReadHoldingRegisters(10, 2));
    }

    [Fact]
    public void Restore_EmptySnapshot_ClearsAllAreas()
    {
        var store = new PlcDataStore();
        store.WriteRegister(0, 42);
        store.WriteCoil(5, true);

        string json = SnapshotService.Capture(new PlcDataStore()); // 全零快照

        List<string> errors = SnapshotService.Apply(store, json);

        Assert.Empty(errors);
        // 载入前先将四区全部清零（全量还原语义），快照未覆盖的地址恢复为 0
        Assert.Equal(0, store.ReadHoldingRegisters(0, 1)[0]);
        Assert.False(store.ReadCoils(5, 1)[0]);
    }

    [Fact]
    public void Restore_InvalidJson_ReturnsErrorText()
    {
        var store = new PlcDataStore();

        List<string> errors = SnapshotService.Apply(store, "{ not json");

        Assert.Single(errors);
        Assert.Contains("解析失败", errors[0]);
    }

    [Fact]
    public void Restore_EntryBeyondArea_IsSkipped()
    {
        const string json = """
            {
              "coils": [],
              "discreteInputs": [],
              "inputRegisters": [[999999, 1]],
              "holdingRegisters": []
            }
            """;
        var store = new PlcDataStore();

        List<string> errors = SnapshotService.Apply(store, json);

        Assert.Empty(errors);
    }

    [Fact]
    public void Restore_MalformedEntries_AreSkippedWithoutThrow()
    {
        const string json = """
            {
              "coils": [[1], [0, 1], [2, 0]],
              "discreteInputs": [],
              "inputRegisters": [[3, 70000]],
              "holdingRegisters": []
            }
            """;
        var store = new PlcDataStore();

        List<string> errors = SnapshotService.Apply(store, json);

        Assert.Empty(errors);
        Assert.True(store.ReadCoils(0, 1)[0]);
        Assert.False(store.ReadCoils(2, 1)[0]);
        // 字区值超出 ushort 范围时被钳制到 65535
        Assert.Equal(65535, store.ReadInputRegisters(3, 1)[0]);
    }

    [Fact]
    public void Restore_NullEntry_ReturnsParseErrorInsteadOfThrowing()
    {
        const string json = """{ "coils": [[null, 1]] }""";
        var store = new PlcDataStore();

        List<string> errors = SnapshotService.Apply(store, json);

        Assert.Single(errors);
        Assert.Contains("解析失败", errors[0]);
    }
}
