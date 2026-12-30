using System.Text.Json;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Mqtt;

/// <summary>
/// MQTT 固定约定 topic 与 JSON 载荷编解码（无网络依赖，可单元测试）。
/// 约定（prefix 为配置的前缀，区名取启动快照 <see cref="CommPointAreas"/> 的端口名小写形式，
/// 未自定义时即规范名 x/y/ir/hr）：
/// 发布 {prefix}/telemetry —— 四区点位 JSON：{"seq":1,"ts":"12:00:00.123","x":[bool…],"y":[bool…],"ir":[int…],"hr":[int…]}；
/// 订阅 {prefix}/write/{y区名} 与 {prefix}/write/{hr区名} —— 写入指令：{"addr":0,"value":…} 或 {"addr":0,"values":[…]}。
/// </summary>
public static class MqttPayload
{
    /// <summary>组装一条遥测 JSON（四区从 <see cref="PlcDataStore"/> 读取副本）。</summary>
    public static string BuildTelemetry(PlcDataStore store, CommPointAreas areas, long seq, DateTime now)
    {
        bool[] x = areas.InputCount > 0 ? store.ReadDiscreteInputs(0, areas.InputCount) : [];
        bool[] y = areas.OutputCount > 0 ? store.ReadCoils(0, areas.OutputCount) : [];
        ushort[] ir = areas.IrCount > 0 ? store.ReadInputRegisters(0, areas.IrCount) : [];
        ushort[] hr = areas.HrCount > 0 ? store.ReadHoldingRegisters(0, areas.HrCount) : [];

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("seq", seq);
            w.WriteString("ts", now.ToString("HH:mm:ss.fff"));
            w.WriteStartArray(areas.LowerNameFor(DataArea.DiscreteInput));
            foreach (bool b in x)
            {
                w.WriteBooleanValue(b);
            }
            w.WriteEndArray();
            w.WriteStartArray(areas.LowerNameFor(DataArea.Coil));
            foreach (bool b in y)
            {
                w.WriteBooleanValue(b);
            }
            w.WriteEndArray();
            w.WriteStartArray(areas.LowerNameFor(DataArea.InputRegister));
            foreach (ushort v in ir)
            {
                w.WriteNumberValue(v);
            }
            w.WriteEndArray();
            w.WriteStartArray(areas.LowerNameFor(DataArea.HoldingRegister));
            foreach (ushort v in hr)
            {
                w.WriteNumberValue(v);
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// 解析写入指令载荷：addr 必须为非负整数且 addr+数量 不越出目标区；
    /// value/values 二选一（values 逐项校验），位区要求布尔、寄存器区要求 0~65535 整数。
    /// 失败返回 false 并给出错误文本（不抛异常）。
    /// </summary>
    public static bool TryParseWrite(string payload, bool isBits, int areaCount, out int addr, out bool[] bits, out ushort[] words, out string error)
    {
        addr = 0;
        bits = [];
        words = [];
        error = "";
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            error = "载荷不是合法 JSON";
            return false;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "载荷必须是 JSON 对象";
                return false;
            }
            if (!doc.RootElement.TryGetProperty("addr", out JsonElement addrEl) ||
                addrEl.ValueKind != JsonValueKind.Number || !addrEl.TryGetInt32(out int a) || a < 0)
            {
                error = "addr 缺失或非负整数";
                return false;
            }
            bool hasValue = doc.RootElement.TryGetProperty("value", out JsonElement valueEl);
            bool hasValues = doc.RootElement.TryGetProperty("values", out JsonElement valuesEl);
            if (hasValue == hasValues)
            {
                error = "value 与 values 必须二选一";
                return false;
            }
            if (isBits)
            {
                if (!TryReadBits(hasValue ? valueEl : valuesEl, hasValue, out bool[] parsed, out error))
                {
                    return false;
                }
                if (a + parsed.Length > areaCount)
                {
                    error = $"地址越界：addr={a}，数量={parsed.Length}，区大小={areaCount}";
                    return false;
                }
                addr = a;
                bits = parsed;
                return true;
            }
            if (!TryReadWords(hasValue ? valueEl : valuesEl, hasValue, out ushort[] parsedWords, out error))
            {
                return false;
            }
            if (a + parsedWords.Length > areaCount)
            {
                error = $"地址越界：addr={a}，数量={parsedWords.Length}，区大小={areaCount}";
                return false;
            }
            addr = a;
            words = parsedWords;
            return true;
        }
    }

    /// <summary>位区取值：value 为单个布尔；values 为布尔数组（至少 1 项，逐项须为布尔）。</summary>
    private static bool TryReadBits(JsonElement el, bool single, out bool[] values, out string error)
    {
        error = "";
        if (single)
        {
            if (el.ValueKind != JsonValueKind.True && el.ValueKind != JsonValueKind.False)
            {
                error = "位区 value 必须是布尔";
                values = [];
                return false;
            }
            values = [el.GetBoolean()];
            return true;
        }
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() == 0)
        {
            error = "values 必须是非空数组";
            values = [];
            return false;
        }
        var list = new List<bool>(el.GetArrayLength());
        foreach (JsonElement item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.True && item.ValueKind != JsonValueKind.False)
            {
                error = "values 含非布尔项";
                values = [];
                return false;
            }
            list.Add(item.GetBoolean());
        }
        values = [.. list];
        return true;
    }

    /// <summary>寄存器区取值：value 为单个 0~65535 整数；values 为同约束数组（至少 1 项）。</summary>
    private static bool TryReadWords(JsonElement el, bool single, out ushort[] values, out string error)
    {
        error = "";
        if (single)
        {
            if (!TryU16(el, out ushort v))
            {
                error = "寄存器区 value 必须是 0~65535 整数";
                values = [];
                return false;
            }
            values = [v];
            return true;
        }
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() == 0)
        {
            error = "values 必须是非空数组";
            values = [];
            return false;
        }
        var list = new List<ushort>(el.GetArrayLength());
        foreach (JsonElement item in el.EnumerateArray())
        {
            if (!TryU16(item, out ushort v))
            {
                error = "values 含越界或非整数项";
                values = [];
                return false;
            }
            list.Add(v);
        }
        values = [.. list];
        return true;
    }

    private static bool TryU16(JsonElement el, out ushort value)
    {
        value = 0;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int n) || n is < 0 or > 65535)
        {
            return false;
        }
        value = (ushort)n;
        return true;
    }
}

/// <summary>MQTT 固定约定 topic 名（前缀校验与拼装）。</summary>
public static class MqttTopics
{
    /// <summary>遥测发布 topic。</summary>
    public static string Telemetry(string prefix) => prefix + "/telemetry";

    /// <summary>线圈区写入指令订阅 topic（区名取自定义端口名小写，未自定义即 y）。</summary>
    public static string WriteY(string prefix, string outputName) => prefix + "/write/" + outputName.ToLowerInvariant();

    /// <summary>保持寄存器区写入指令订阅 topic（区名取自定义端口名小写，未自定义即 hr）。</summary>
    public static string WriteHr(string prefix, string holdingName) => prefix + "/write/" + holdingName.ToLowerInvariant();

    /// <summary>前缀合法性：非空、不含空白与通配符（+/#）、不以 / 开头或结尾。</summary>
    public static bool IsValidPrefix(string? prefix)
    {
        if (string.IsNullOrEmpty(prefix) || char.IsWhiteSpace(prefix[0]) || char.IsWhiteSpace(prefix[^1]))
        {
            return false;
        }
        if (prefix.StartsWith('/') || prefix.EndsWith('/'))
        {
            return false;
        }
        foreach (char c in prefix)
        {
            if (char.IsWhiteSpace(c) || c is '+' or '#')
            {
                return false;
            }
        }
        return true;
    }
}
