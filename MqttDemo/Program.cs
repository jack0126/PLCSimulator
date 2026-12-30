using System.Text;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using MQTTnet.Server;
using PLCSimulator.Core.Mqtt;

namespace MqttDemo;

/// <summary>
/// MQTT 演示客户端：连接模拟器 MQTT 通道所用的同一 broker，验证遥测发布与写入指令约定
/// （{前缀}/telemetry 发布、{前缀}/write/{y区名|hr区名} 订阅，见 Core 的 MqttTopics/MqttPayload）。
/// broker 地址、topic 前缀与区名从 %AppData%\PLCSimulator\settings.json 的 Mqtt/Panel 节读取；
/// 写入 topic 的区名以首条遥测 JSON 的实际键名为准（改名后通道未重启时同样成立）。
/// 本机没有 broker 时可先 `broker` 命令启动内置 MQTT broker，并在模拟器配置页把 MQTT 通道指向它。
/// 用法：
///   dotnet run --project MqttDemo -- check [port]             全自动验证（连接/遥测/写回读/批量/错误载荷/越界/只读区）
///   dotnet run --project MqttDemo -- read [port]              收一条遥测并打印全部点位
///   dotnet run --project MqttDemo -- watch [port]             持续监视遥测点位变化（Ctrl+C 退出）
///   dotnet run --project MqttDemo -- write y|hr &lt;addr&gt; &lt;值…&gt;  发布写入指令（多值走 values 数组）
///   dotnet run --project MqttDemo -- broker [port] [--lan]   启动内置 MQTT broker（默认取 settings 端口、仅本机；--lan 放开局域网）
/// </summary>
internal static class Program
{
    private static int _failures;

    /// <summary>Ctrl+C 置位，watch/broker 等长循环据此优雅退出。</summary>
    private static volatile bool _exitRequested;

    /// <summary>最近一条已解析遥测（broker 事件线程写入，主循环轮询读取）。</summary>
    private static volatile Snapshot? _latest;

    /// <summary>一条遥测快照；XKey/YKey/IrKey/HrKey 为 JSON 实际键名（通道启动快照的小写端口名）。</summary>
    private sealed record Snapshot(long Seq, string Ts, bool[] X, bool[] Y, ushort[] Ir, ushort[] Hr, string XKey, string YKey, string IrKey, string HrKey);

    /// <summary>settings.json 中与本演示相关的配置（缺失节按 Core 默认值）。</summary>
    private sealed record Config(
        string Host, int Port, string Prefix, string? Username, string? Password,
        string InputName, string OutputName, string IrName, string HrName, int OutputCount, int HrCount);

    private static async Task<int> Main(string[] args)
    {
        string command = args.Length > 0 ? args[0].ToLowerInvariant() : "check";
        // 可选端口覆盖（第二个参数为纯数字时），便于连内置 broker 等非默认端口
        int? portOverride = args.Length > 1 && int.TryParse(args[1], out int op) ? op : null;
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; _exitRequested = true; };
        try
        {
            switch (command)
            {
                case "check": await CheckAsync(portOverride); break;
                case "read": await ReadAsync(portOverride); break;
                case "watch": await WatchAsync(portOverride); break;
                case "write": await WriteAsync(args[1..]); break;
                case "broker": await BrokerAsync(args); break;
                default: PrintUsage(); break;
            }
        }
        catch (Exception ex)
        {
            Fail($"发生错误：{ex.Message}"); // Fail 内部已计入 _failures
        }
        return _failures == 0 ? 0 : 1;
    }

    // ---------- check：全自动验证 ----------

    private static async Task CheckAsync(int? portOverride)
    {
        Config cfg = LoadConfig(portOverride);
        Info($"连接 broker {cfg.Host}:{cfg.Port}（topic 前缀 \"{cfg.Prefix}\"）...");
        using IMqttClient client = await ConnectAsync(cfg);
        Ok("已连接 broker");

        SubscribeTelemetry(client, cfg);

        Snapshot? first = await WaitForAsync(_ => true, 6);
        if (first is null)
        {
            Fail("6 秒内未收到遥测：请确认模拟器已启动、配置页勾选了 MQTT 通道且 broker 地址一致（本机无 broker 可先运行 broker 命令）");
            return;
        }
        Ok($"收到遥测 seq={first.Seq} ts={first.Ts}：{first.XKey}={first.X.Length} {first.YKey}={first.Y.Length} {first.IrKey}={first.Ir.Length} {first.HrKey}={first.Hr.Length}");
        if (first.Y.Length != cfg.OutputCount || first.Hr.Length != cfg.HrCount)
            Info($"遥测数量与当前 Panel 设置不一致（Y {first.Y.Length}/{cfg.OutputCount}，HR {first.Hr.Length}/{cfg.HrCount}），多为改数量后通道未重启，不算失败");

        // seq 单调递增（发布周期内应出现更新的一条）
        Snapshot? next = await WaitForAsync(s => s.Seq > first.Seq, 6);
        if (next is not null) Ok($"遥测持续发布：seq {first.Seq} → {next.Seq}");
        else Fail("未观察到 seq 递增，遥测可能已停发");

        string writeYTopic = MqttTopics.WriteY(cfg.Prefix, first.YKey);
        string writeHrTopic = MqttTopics.WriteHr(cfg.Prefix, first.HrKey);

        // 单值写线圈 → 遥测回读一致 → 还原
        if (first.Y.Length > 0)
        {
            bool original = first.Y[0];
            if (await WriteVerifyAsync(client, writeYTopic, 0, !original))
                Ok($"写 {writeYTopic} {{\"addr\":0,\"value\":{Fmt(!original)}}} → 遥测 {first.YKey}[0]={Fmt(!original)}（回读一致）");
            await WriteVerifyAsync(client, writeYTopic, 0, original, countFailure: false); // 还原，不计失败
        }
        else Info($"{first.YKey} 区为空，跳过线圈写入检查");

        // 单值写保持寄存器 → 遥测回读一致 → 还原
        if (first.Hr.Length > 0)
        {
            ushort original = first.Hr[0];
            ushort probe = (ushort)(original == 1234 ? 4321 : 1234);
            if (await WriteVerifyAsync(client, writeHrTopic, 0, probe))
                Ok($"写 {writeHrTopic} {{\"addr\":0,\"value\":{probe}}} → 遥测 {first.HrKey}[0]={probe}（回读一致）");
            await WriteVerifyAsync(client, writeHrTopic, 0, original, countFailure: false); // 还原，不计失败
        }
        else Info($"{first.HrKey} 区为空，跳过寄存器写入检查");

        // 批量 values 写线圈（前两点取反）→ 回读一致 → 还原
        if (first.Y.Length >= 2)
        {
            bool[] orig = [first.Y[0], first.Y[1]];
            bool[] flipped = [!orig[0], !orig[1]];
            string json = $$"""{"addr":0,"values":[{{Fmt(flipped[0])}},{{Fmt(flipped[1])}}]}""";
            long baseline = Latest()!.Seq;
            await PublishAsync(client, writeYTopic, json);
            Snapshot? hit = await WaitForAsync(s => s.Seq > baseline && s.Y.Length >= 2 && s.Y[0] == flipped[0] && s.Y[1] == flipped[1], 6);
            if (hit is not null) Ok($"批量写 {json} → 遥测 {first.YKey}[0..1] 同步为 [{Fmt(flipped[0])}, {Fmt(flipped[1])}]");
            else Fail($"批量写 {json} 后 6 秒内遥测未同步");
            // 还原必须等遥测同步后再继续，否则后续"不应变化"断言会被迟到的还原误判
            long restoreBaseline = Latest()!.Seq;
            await PublishAsync(client, writeYTopic, $$"""{"addr":0,"values":[{{Fmt(orig[0])}},{{Fmt(orig[1])}}]}""");
            if (await WaitForAsync(s => s.Seq > restoreBaseline && s.Y.Length >= 2 && s.Y[0] == orig[0] && s.Y[1] == orig[1], 6) is null)
                Info("批量写还原 6 秒内未同步，后续检查可能受影响");
        }

        // 错误载荷：位区 value 非布尔 → 服务端拒绝，点位不变
        if (first.Y.Length > 0)
        {
            bool before = Latest()!.Y[0];
            await PublishAsync(client, writeYTopic, """{"addr":0,"value":"abc"}""");
            if (await StaysAsync(s => s.Y.Length > 0 && s.Y[0] == before, 2.5))
                Ok($"非法载荷（位区 value=\"abc\"）被拒绝，{first.YKey}[0] 保持 {Fmt(before)}");
            else Fail($"非法载荷竟改变了 {first.YKey}[0]");
        }

        // 越界：addr=区大小 → 无变化
        if (first.Hr.Length > 0)
        {
            ushort before = Latest()!.Hr[0];
            await PublishAsync(client, writeHrTopic, $$"""{"addr":{{cfg.HrCount}},"value":1}""");
            if (await StaysAsync(s => s.Hr.Length > 0 && s.Hr[0] == before, 2.5))
                Ok($"越界写入（addr={cfg.HrCount}）被拒绝，{first.HrKey}[0] 保持 {before}");
            else Fail($"越界写入竟改变了 {first.HrKey}[0]");
        }

        // 只读区 topic：通道未订阅 write/{x区名}，发布后 X 区不受影响
        if (first.X.Length > 0)
        {
            bool before = Latest()!.X[0];
            await PublishAsync(client, $"{cfg.Prefix}/write/{first.XKey}", """{"addr":0,"value":true}""");
            if (await StaysAsync(s => s.X.Length > 0 && s.X[0] == before, 2.5))
                Ok($"写只读区 topic write/{first.XKey} 无效（通道未订阅），{first.XKey}[0] 保持 {Fmt(before)}");
            else Fail($"写 write/{first.XKey} 竟改变了 {first.XKey}[0]");
        }

        Console.WriteLine();
        Console.WriteLine(_failures == 0 ? "===== 全部检查通过 =====" : $"===== {_failures} 项检查失败 =====");
    }

    /// <summary>发布单值写入指令并等待遥测同步为该值；返回是否成功。countFailure=false（还原写入）时超时仅提示，不计入检查失败。</summary>
    private static async Task<bool> WriteVerifyAsync(IMqttClient client, string topic, int addr, object value, bool countFailure = true)
    {
        bool isBits = value is bool;
        string valueText = value is bool b ? Fmt(b) : value.ToString()!;
        long baseline = Latest()!.Seq;
        await PublishAsync(client, topic, $$"""{"addr":{{addr}},"value":{{valueText}}}""");
        Snapshot? hit = await WaitForAsync(s => s.Seq > baseline && ValueMatches(s, isBits, addr, value), 6);
        if (hit is null)
        {
            string msg = $"写 {topic} {{\"addr\":{addr},\"value\":{valueText}}} 后 6 秒内遥测未同步";
            if (countFailure) Fail(msg);
            else Info(msg + "（还原写入，不计失败）");
        }
        return hit is not null;
    }

    private static bool ValueMatches(Snapshot s, bool isBits, int addr, object value)
        => isBits
            ? s.Y.Length > addr && s.Y[addr] == (bool)value
            : s.Hr.Length > addr && s.Hr[addr] == (ushort)value;

    // ---------- read / watch / write ----------

    private static async Task ReadAsync(int? portOverride)
    {
        Config cfg = LoadConfig(portOverride);
        using IMqttClient client = await ConnectAsync(cfg);
        SubscribeTelemetry(client, cfg);
        Snapshot? s = await WaitForAsync(_ => true, 6) ?? throw new Exception("6 秒内未收到遥测，请确认模拟器已启动且勾选 MQTT 通道");
        WarnKeyMismatch(cfg, s);
        PrintSnapshot(s, cfg);
    }

    private static async Task WatchAsync(int? portOverride)
    {
        Config cfg = LoadConfig(portOverride);
        using IMqttClient client = await ConnectAsync(cfg);
        SubscribeTelemetry(client, cfg);
        Snapshot? s = await WaitForAsync(_ => true, 6) ?? throw new Exception("6 秒内未收到遥测，请确认模拟器已启动且勾选 MQTT 通道");
        WarnKeyMismatch(cfg, s);
        PrintSnapshot(s, cfg);
        Info("开始监视遥测变化，按 Ctrl+C 退出");
        Snapshot prev = s;
        long lastSeq = s.Seq;
        while (!_exitRequested)
        {
            await Task.Delay(100);
            Snapshot? cur = _latest;
            if (cur is null || cur.Seq == lastSeq) continue;
            lastSeq = cur.Seq;
            DiffAndPrint(prev, cur, cfg);
            prev = cur;
        }
    }

    private static async Task WriteAsync(string[] rest)
    {
        if (rest.Length < 3) throw new Exception("用法：write y|hr <addr> <值…>，如 write y 0 true / write hr 2 1234 5678");
        string area = rest[0].ToLowerInvariant();
        bool isBits = area is "y" or "hr" ? area == "y" : throw new Exception($"区名应为 y 或 hr，收到 \"{rest[0]}\"");
        if (!int.TryParse(rest[1], out int addr) || addr < 0) throw new Exception($"addr 应为非负整数，收到 \"{rest[1]}\"");
        string[] valTexts = rest[2..];

        Config cfg = LoadConfig();
        // 发布前按 Core 约定自检载荷，错误文本直接返回（不抛异常）
        string json = valTexts.Length == 1
            ? $$"""{"addr":{{addr}},"value":{{valTexts[0]}}}"""
            : $$"""{"addr":{{addr}},"values":[{{string.Join(",", valTexts)}}]}""";
        int areaCount = isBits ? cfg.OutputCount : cfg.HrCount;
        if (!MqttPayload.TryParseWrite(json, isBits, areaCount, out _, out _, out _, out string parseError))
        {
            Fail($"载荷校验失败：{parseError}（{json}）");
            return;
        }

        string topic = isBits ? MqttTopics.WriteY(cfg.Prefix, cfg.OutputName) : MqttTopics.WriteHr(cfg.Prefix, cfg.HrName);
        using IMqttClient client = await ConnectAsync(cfg);
        await PublishAsync(client, topic, json);
        Ok($"已发布 {topic} {json}（区名取 settings Panel 配置；改名后通道未重启时以 read 显示的键名为准）");
    }

    // ---------- broker：内置 MQTT broker ----------

    private static async Task BrokerAsync(string[] args)
    {
        // 可选端口覆盖与 --lan 开关（默认仅监听 127.0.0.1，与主程序内置 broker 同约定）
        int? portOverride = null;
        bool lan = false;
        List<string> unknown = new();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i].Equals("--lan", StringComparison.OrdinalIgnoreCase)) lan = true;
            else if (portOverride is null && int.TryParse(args[i], out int p)) portOverride = p;
            else unknown.Add(args[i]);
        }
        if (unknown.Count > 0) Info($"忽略未识别参数：{string.Join(" ", unknown)}（用法：broker [port] [--lan]）");
        Config cfg = LoadConfig(portOverride);
        if (cfg.Port is < 1 or > 65535) throw new Exception($"端口无效：{cfg.Port}（1~65535）");
        using EmbeddedMqttBroker broker = new();
        broker.ClientConnectedAsync += e => { Info($"客户端接入：{e.ClientId}"); return Task.CompletedTask; };
        broker.ClientDisconnectedAsync += e => { Info($"客户端断开：{e.ClientId}"); return Task.CompletedTask; };
        broker.InterceptingPublishAsync += e =>
        {
            string payload = Encoding.UTF8.GetString(e.ApplicationMessage.PayloadSegment);
            if (payload.Length > 120) payload = payload[..120] + "…";
            Console.WriteLine($"[pub] {e.ClientId} → {e.ApplicationMessage.Topic} {payload}");
            return Task.CompletedTask;
        };
        try
        {
            // 复用 Core 的内置 broker 组件：settings 填了用户名时 broker 端同样校验接入凭据
            await broker.StartAsync(cfg.Port, listenLocalOnly: !lan, cfg.Username, cfg.Password);
        }
        catch (Exception ex)
        {
            Fail($"内置 broker 无法监听端口 {cfg.Port}（{ex.Message}）");
            return;
        }
        Info($"内置 broker 已启动 tcp://={(lan ? "0.0.0.0" : "127.0.0.1")}:{cfg.Port}，Ctrl+C 退出{(lan ? "" : "（仅本机可连，加 --lan 放开局域网）")}");
        Info(cfg.Username is null
            ? "接入认证：未（settings 未填用户名，任意客户端可连）"
            : $"接入认证：已按 settings 启用凭据校验，用户名 \"{cfg.Username}\"——第三方工具（如 MQTTX）连接需携带相同用户名/密码，否则被拒");
        Info("模拟器配置页：勾选 MQTT 通道，broker 填 127.0.0.1:" + cfg.Port + "，启动后本窗口可见遥测发布与写入指令");
        while (!_exitRequested) await Task.Delay(200);
        await broker.StopAsync();
        Ok("内置 broker 已停止");
    }

    // ---------- 连接与遥测接收 ----------

    private static async Task<IMqttClient> ConnectAsync(Config cfg)
    {
        IMqttClient client = new MqttFactory().CreateMqttClient();
        MqttClientOptionsBuilder builder = new MqttClientOptionsBuilder()
            .WithTcpServer(cfg.Host, cfg.Port)
            .WithClientId($"mqtt-demo-{Guid.NewGuid():N}"[..24])
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30));
        if (!string.IsNullOrEmpty(cfg.Username))
        {
            builder = builder.WithCredentials(cfg.Username, cfg.Password ?? "");
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await client.ConnectAsync(builder.Build(), timeout.Token);
        }
        catch (Exception ex)
        {
            client.Dispose();
            throw new Exception($"连接 broker {cfg.Host}:{cfg.Port} 失败（{ex.Message}）——本机无 broker 可运行：dotnet run --project MqttDemo -- broker");
        }
        return client;
    }

    /// <summary>订阅遥测 topic，收到即解析并更新 <see cref="_latest"/>（解析失败的报文静默忽略）。</summary>
    private static void SubscribeTelemetry(IMqttClient client, Config cfg)
    {
        client.ApplicationMessageReceivedAsync += e =>
        {
            if (e.ApplicationMessage.Topic != MqttTopics.Telemetry(cfg.Prefix)) return Task.CompletedTask;
            try
            {
                Snapshot s = ParseTelemetry(Encoding.UTF8.GetString(e.ApplicationMessage.PayloadSegment), cfg);
                _latest = s;
            }
            catch (Exception)
            {
                // 约定外载荷（理论上通道不会发出）不影响监视
            }
            return Task.CompletedTask;
        };
        client.SubscribeAsync(MqttTopics.Telemetry(cfg.Prefix), MqttQualityOfServiceLevel.AtLeastOnce)
            .GetAwaiter().GetResult();
    }

    /// <summary>解析遥测 JSON；区键优先取 settings 配置的小写名，缺失时回退规范名（改名后通道未重启的场景）。</summary>
    private static Snapshot ParseTelemetry(string json, Config cfg)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        long seq = root.GetProperty("seq").GetInt64();
        string ts = root.TryGetProperty("ts", out JsonElement t) ? t.GetString() ?? "" : "";

        string xKey = PickKey(root, Lower(cfg.InputName), "x");
        string yKey = PickKey(root, Lower(cfg.OutputName), "y");
        string irKey = PickKey(root, Lower(cfg.IrName), "ir");
        string hrKey = PickKey(root, Lower(cfg.HrName), "hr");

        return new Snapshot(
            seq, ts,
            ReadBits(root, xKey), ReadBits(root, yKey),
            ReadWords(root, irKey), ReadWords(root, hrKey),
            xKey, yKey, irKey, hrKey);
    }

    /// <summary>取实际存在的区键：优先配置名，回退规范名，都没有则返回配置名（数组按空处理）。</summary>
    private static string PickKey(JsonElement root, string preferred, string canonical)
        => root.TryGetProperty(preferred, out _) ? preferred
         : root.TryGetProperty(canonical, out _) ? canonical : preferred;

    private static bool[] ReadBits(JsonElement root, string key)
        => root.TryGetProperty(key, out JsonElement e) && e.ValueKind == JsonValueKind.Array
            ? [.. e.EnumerateArray().Select(i => i.GetBoolean())] : [];

    private static ushort[] ReadWords(JsonElement root, string key)
        => root.TryGetProperty(key, out JsonElement e) && e.ValueKind == JsonValueKind.Array
            ? [.. e.EnumerateArray().Select(i => (ushort)i.GetInt32())] : [];

    private static Snapshot? Latest() => _latest;

    /// <summary>轮询等待出现满足条件的遥测快照；超时返回 null。</summary>
    private static async Task<Snapshot?> WaitForAsync(Func<Snapshot, bool> predicate, double timeoutSeconds)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!_exitRequested && DateTime.UtcNow < deadline)
        {
            Snapshot? s = _latest;
            if (s is not null && predicate(s)) return s;
            await Task.Delay(100);
        }
        return null;
    }

    /// <summary>在观察窗口内断言条件始终成立（用于“错误指令不应改变点位”类检查）。</summary>
    private static async Task<bool> StaysAsync(Func<Snapshot, bool> invariant, double seconds)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!_exitRequested && DateTime.UtcNow < deadline)
        {
            Snapshot? s = _latest;
            if (s is not null && !invariant(s)) return false;
            await Task.Delay(100);
        }
        return true;
    }

    private static async Task PublishAsync(IMqttClient client, string topic, string json)
    {
        MqttApplicationMessage message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(Encoding.UTF8.GetBytes(json))
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();
        await client.PublishAsync(message);
    }

    // ---------- 显示 ----------

    /// <summary>打印点位名用面板当前端口名（settings Panel 节），与主界面显示一致；遥测键仅用于解析与写入 topic。</summary>
    private static void PrintSnapshot(Snapshot s, Config cfg)
    {
        Console.WriteLine($"  seq={s.Seq} ts={s.Ts}");
        for (int i = 0; i < s.X.Length; i++) Console.WriteLine($"  {FmtName(cfg.InputName, i),-8} 只读   = {Fmt(s.X[i])}");
        for (int i = 0; i < s.Y.Length; i++) Console.WriteLine($"  {FmtName(cfg.OutputName, i),-8} 读写   = {Fmt(s.Y[i])}");
        for (int i = 0; i < s.Ir.Length; i++) Console.WriteLine($"  {FmtName(cfg.IrName, i),-8} 只读   = {s.Ir[i]}");
        for (int i = 0; i < s.Hr.Length; i++) Console.WriteLine($"  {FmtName(cfg.HrName, i),-8} 读写   = {s.Hr[i]}");
    }

    /// <summary>逐下标对比两条快照，打印变化点（点位名同 PrintSnapshot，取面板当前端口名）。</summary>
    private static void DiffAndPrint(Snapshot prev, Snapshot cur, Config cfg)
    {
        for (int i = 0; i < Math.Min(prev.X.Length, cur.X.Length); i++)
            if (prev.X[i] != cur.X[i]) Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {FmtName(cfg.InputName, i)}: {Fmt(prev.X[i])} → {Fmt(cur.X[i])}");
        for (int i = 0; i < Math.Min(prev.Y.Length, cur.Y.Length); i++)
            if (prev.Y[i] != cur.Y[i]) Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {FmtName(cfg.OutputName, i)}: {Fmt(prev.Y[i])} → {Fmt(cur.Y[i])}");
        for (int i = 0; i < Math.Min(prev.Ir.Length, cur.Ir.Length); i++)
            if (prev.Ir[i] != cur.Ir[i]) Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {FmtName(cfg.IrName, i)}: {prev.Ir[i]} → {cur.Ir[i]}");
        for (int i = 0; i < Math.Min(prev.Hr.Length, cur.Hr.Length); i++)
            if (prev.Hr[i] != cur.Hr[i]) Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {FmtName(cfg.HrName, i)}: {prev.Hr[i]} → {cur.Hr[i]}");
    }

    /// <summary>遥测键与面板当前端口名不一致时提示（改名后通道未重启），写入 topic 仍以遥测键为准。</summary>
    private static void WarnKeyMismatch(Config cfg, Snapshot s)
    {
        (string Panel, string Key)[] pairs =
        [
            (cfg.InputName, s.XKey), (cfg.OutputName, s.YKey),
            (cfg.IrName, s.IrKey), (cfg.HrName, s.HrKey),
        ];
        foreach ((string panel, string key) in pairs)
        {
            if (!string.Equals(Lower(panel), key, StringComparison.OrdinalIgnoreCase))
                Info($"面板端口名 {panel} 与遥测键 \"{key}\" 不一致（改名后通道未重启），写入 topic 按遥测键 {cfg.Prefix}/write/{key}");
        }
    }

    private static string FmtName(string prefix, int index) => prefix.ToUpperInvariant() + index.ToString("D2");

    private static string Fmt(bool b) => b ? "true" : "false";

    private static string Lower(string s) => s.ToLowerInvariant();

    // ---------- 配置读取 ----------

    /// <summary>读取 settings.json 的 Mqtt/Panel 节；文件或节缺失按 Core 默认值并提示；portOverride 覆盖 broker 端口。</summary>
    private static Config LoadConfig(int? portOverride = null)
    {
        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCSimulator", "settings.json");
        string host = "127.0.0.1", prefix = "plcsim", inputName = "X", outputName = "Y", irName = "IR", hrName = "HR";
        int port = 1883, outputCount = 12, hrCount = 8;
        string? username = null, password = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("Mqtt", out JsonElement mqtt))
            {
                host = GetStr(mqtt, "BrokerHost") ?? host;
                if (int.TryParse(GetStr(mqtt, "BrokerPortText"), out int mp)) port = mp;
                prefix = GetStr(mqtt, "TopicPrefix") ?? prefix;
                username = GetStr(mqtt, "Username")?.Trim(); // 与 App 侧 Username.Trim() 规范化一致
                password = GetStr(mqtt, "Password");
            }
            if (doc.RootElement.TryGetProperty("Panel", out JsonElement panel))
            {
                inputName = GetStr(panel, "InputPrefix") ?? inputName;
                outputName = GetStr(panel, "OutputPrefix") ?? outputName;
                irName = GetStr(panel, "IrPrefix") ?? irName;
                hrName = GetStr(panel, "HrPrefix") ?? hrName;
                outputCount = panel.TryGetProperty("OutputCount", out JsonElement oc) && oc.TryGetInt32(out int on) ? on : outputCount;
                hrCount = panel.TryGetProperty("HrCount", out JsonElement hc) && hc.TryGetInt32(out int hn) ? hn : hrCount;
            }
        }
        catch (Exception ex)
        {
            Info($"读取 settings.json 失败（{ex.Message}），按默认 127.0.0.1:1883 / 前缀 plcsim / 区名 X/Y/IR/HR");
        }
        return new Config(host, portOverride ?? port, prefix, string.IsNullOrEmpty(username) ? null : username, password,
            inputName, outputName, irName, hrName, outputCount, hrCount);
    }

    private static string? GetStr(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    // ---------- 输入输出助手 ----------

    private static void Ok(string msg) => Write(" [通过] ", ConsoleColor.Green, msg);

    // 失败即计数，保证 check 汇总文案与进程退出码如实反映失败项
    private static void Fail(string msg)
    {
        _failures++;
        Write(" [失败] ", ConsoleColor.Red, msg);
    }

    private static void Info(string msg) => Write(" [信息] ", ConsoleColor.DarkGray, msg);

    private static void Write(string tag, ConsoleColor color, string msg)
    {
        ConsoleColor saved = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.WriteLine(tag + msg);
        Console.ForegroundColor = saved;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            MQTT 演示客户端（连接模拟器 MQTT 通道所用的同一 broker，参数取 %AppData%\PLCSimulator\settings.json）
              check [port]              全自动验证：连接/遥测/单值与批量写回读/错误载荷/越界/只读区 topic（port 覆盖 settings 端口）
              read [port]               收一条遥测并打印全部点位
              watch [port]              持续监视遥测点位变化（Ctrl+C 退出）
              write y|hr <addr> <值…>   发布写入指令，如 write y 0 true / write hr 2 1234 5678（多值走 values）
              broker [port] [--lan]     启动内置 MQTT broker（默认 settings 端口、仅本机，--lan 放开局域网），供无外部 broker 时联调
            """);
    }
}
