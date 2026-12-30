using System.Text.Json;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Mqtt;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class MqttPayloadTests
{
    private readonly PlcDataStore _store = new();

    // ---------- BuildTelemetry ----------

    [Fact]
    public void BuildTelemetry_ContainsAllAreasWithPanelCounts()
    {
        _store.WriteCoils(0, [true, false, true]);
        _store.WriteDiscreteInputs(0, [false, true]);
        _store.WriteInputRegisters(0, [11, 22]);
        _store.WriteRegisters(0, [33, 44, 55]);
        var areas = new Core.Communication.CommPointAreas(2, 3, 2, 3);

        string json = MqttPayload.BuildTelemetry(_store, areas, 7, new DateTime(2026, 12, 30, 12, 0, 0, 123));

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        Assert.Equal(7, root.GetProperty("seq").GetInt64());
        Assert.Equal("12:00:00.123", root.GetProperty("ts").GetString());
        Assert.Equal([false, true], root.GetProperty("x").EnumerateArray().Select(e => e.GetBoolean()).ToArray());
        Assert.Equal([true, false, true], root.GetProperty("y").EnumerateArray().Select(e => e.GetBoolean()).ToArray());
        Assert.Equal([11, 22], root.GetProperty("ir").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        Assert.Equal([33, 44, 55], root.GetProperty("hr").EnumerateArray().Select(e => e.GetInt32()).ToArray());
    }

    [Fact]
    public void BuildTelemetry_ZeroCounts_EmitsEmptyArrays()
    {
        string json = MqttPayload.BuildTelemetry(_store, new Core.Communication.CommPointAreas(0, 0, 0, 0), 1, DateTime.Now);

        using JsonDocument doc = JsonDocument.Parse(json);
        foreach (string key in new[] { "x", "y", "ir", "hr" })
        {
            Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty(key).ValueKind);
            Assert.Equal(0, doc.RootElement.GetProperty(key).GetArrayLength());
        }
    }

    [Fact]
    public void BuildTelemetry_CustomPortNames_KeysUseLowercasedNames()
    {
        _store.WriteCoils(0, [true]);
        var areas = new Core.Communication.CommPointAreas(1, 1, 1, 1)
        {
            InputName = "DI", OutputName = "DO", IrName = "A", HrName = "H",
        };

        string json = MqttPayload.BuildTelemetry(_store, areas, 1, DateTime.Now);

        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("di", out _));
        Assert.True(doc.RootElement.GetProperty("do").EnumerateArray().First().GetBoolean());
        Assert.True(doc.RootElement.TryGetProperty("a", out _));
        Assert.True(doc.RootElement.TryGetProperty("h", out _));
        Assert.False(doc.RootElement.TryGetProperty("x", out _));
    }

    // ---------- TryParseWrite：位区 ----------

    [Fact]
    public void TryParseWrite_Bits_SingleValue_Ok()
    {
        Assert.True(MqttPayload.TryParseWrite("""{"addr":2,"value":true}""", isBits: true, areaCount: 4,
            out int addr, out bool[] bits, out _, out _));
        Assert.Equal(2, addr);
        Assert.Equal([true], bits);
    }

    [Fact]
    public void TryParseWrite_Bits_ValuesArray_Ok()
    {
        Assert.True(MqttPayload.TryParseWrite("""{"addr":1,"values":[true,false,true]}""", isBits: true, areaCount: 4,
            out int addr, out bool[] bits, out _, out _));
        Assert.Equal(1, addr);
        Assert.Equal([true, false, true], bits);
    }

    [Fact]
    public void TryParseWrite_Bits_ValueNotBool_Rejected()
    {
        Assert.False(MqttPayload.TryParseWrite("""{"addr":0,"value":1}""", isBits: true, areaCount: 4,
            out _, out _, out _, out string error));
        Assert.Contains("布尔", error);
    }

    [Fact]
    public void TryParseWrite_AddressBeyondArea_Rejected()
    {
        Assert.False(MqttPayload.TryParseWrite("""{"addr":3,"values":[true,true]}""", isBits: true, areaCount: 4,
            out _, out _, out _, out string error));
        Assert.Contains("越界", error);
    }

    // ---------- TryParseWrite：寄存器区 ----------

    [Fact]
    public void TryParseWrite_Words_SingleAndArray_Ok()
    {
        Assert.True(MqttPayload.TryParseWrite("""{"addr":0,"value":65535}""", isBits: false, areaCount: 2,
            out _, out _, out ushort[] words, out _));
        Assert.Equal([ushort.MaxValue], words);

        Assert.True(MqttPayload.TryParseWrite("""{"addr":1,"values":[7,8]}""", isBits: false, areaCount: 3,
            out _, out _, out words, out _));
        Assert.Equal([(ushort)7, (ushort)8], words);
    }

    [Fact]
    public void TryParseWrite_WordOutOfRange_Rejected()
    {
        Assert.False(MqttPayload.TryParseWrite("""{"addr":0,"value":65536}""", isBits: false, areaCount: 2,
            out _, out _, out _, out string error));
        Assert.Contains("0~65535", error);

        Assert.False(MqttPayload.TryParseWrite("""{"addr":0,"value":-1}""", isBits: false, areaCount: 2,
            out _, out _, out _, out _));
    }

    // ---------- TryParseWrite：通用非法输入 ----------

    [Theory]
    [InlineData("not json")]                      // 非法 JSON
    [InlineData("[1,2]")]                         // 根不是对象
    [InlineData("""{"value":true}""")]            // 缺 addr
    [InlineData("""{"addr":-1,"value":true}""")]  // addr 负数
    [InlineData("""{"addr":0,"value":true,"values":[false]}""")] // value/values 同时给
    [InlineData("""{"addr":0}""")]                // 两者都缺
    [InlineData("""{"addr":0,"values":[]}""")]    // values 空数组
    public void TryParseWrite_InvalidInputs_Rejected(string payload)
    {
        Assert.False(MqttPayload.TryParseWrite(payload, isBits: true, areaCount: 4,
            out _, out _, out _, out string error));
        Assert.NotEmpty(error);
    }

    // ---------- MqttTopics ----------

    [Fact]
    public void Topics_FixedConventionLayout()
    {
        Assert.Equal("plcsim/telemetry", MqttTopics.Telemetry("plcsim"));
        Assert.Equal("plcsim/write/y", MqttTopics.WriteY("plcsim", "Y"));
        Assert.Equal("plcsim/write/hr", MqttTopics.WriteHr("plcsim", "HR"));
        // 自定义端口名：topic 段取小写
        Assert.Equal("plcsim/write/do", MqttTopics.WriteY("plcsim", "DO"));
        Assert.Equal("plcsim/write/h", MqttTopics.WriteHr("plcsim", "H"));
    }

    [Theory]
    [InlineData("plcsim", true)]
    [InlineData("a/b", true)]
    [InlineData("line1_line2", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("a+b", false)]
    [InlineData("a#b", false)]
    [InlineData("/a", false)]
    [InlineData("a/", false)]
    public void IsValidPrefix_MatchesMqttWildcardRules(string prefix, bool expected)
    {
        Assert.Equal(expected, MqttTopics.IsValidPrefix(prefix));
    }
}
