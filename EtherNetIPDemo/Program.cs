using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using PLCSimulator.Core.Enip;

namespace EtherNetIPDemo;

/// <summary>
/// EtherNet/IP（CIP 显式消息）客户端演示工具：连接运行中的 PLCSimulator 通道，验证符号寻址的读写约定。
/// 四区端口名从 %AppData%\PLCSimulator\settings.json 的 Panel 节读取（与面板显示记法一致，如 B00），
/// 通道未重启导致自定义名解析不到时自动回退规范名探测。
/// 用法（port 可省略，默认 44818）：
///   dotnet run --project EtherNetIPDemo -- check    [port]                全自动验证（发现/会话/读/写回读/只读拒绝/错误码/身份/注销/外部同步）
///   dotnet run --project EtherNetIPDemo -- browse   [port]                浏览全部点位当前值
///   dotnet run --project EtherNetIPDemo -- watch    [port]                轮询监视点位变化（Ctrl+C 或任意键退出）
///   dotnet run --project EtherNetIPDemo -- discover [port]                UDP ListIdentity 发现
///   dotnet run --project EtherNetIPDemo -- read     [port] &lt;符号&gt;        读单点，如 AO00
///   dotnet run --project EtherNetIPDemo -- write    [port] &lt;符号&gt; &lt;值&gt;   写单点，位区 true/false，寄存器区 0~65535
/// </summary>
internal static class Program
{
    /// <summary>四区规范名，与 AreaPrefixes 顺序一一对应；仅当通道启动快照就是规范名（未自定义，
    /// 或改名后通道未重启）时可被服务端解析——自定义生效并重启后规范名回 0x16（2026-12-30 收紧）。</summary>
    private static readonly string[] CanonicalPrefixes = ["X", "Y", "IR", "HR"];

    /// <summary>四区端口名（settings.json Panel 节，缺失回退规范名）与可写性，browse 探测与显示用。</summary>
    private static readonly (string Prefix, bool Writable)[] AreaPrefixes = LoadAreaPrefixes();

    /// <summary>读取 settings.json 的 Panel 四区端口名；文件缺失/解析失败按规范名并提示。</summary>
    private static (string Prefix, bool Writable)[] LoadAreaPrefixes()
    {
        string[] names = (string[])CanonicalPrefixes.Clone();
        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCSimulator", "settings.json");
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("Panel", out JsonElement panel))
            {
                string[] props = ["InputPrefix", "OutputPrefix", "IrPrefix", "HrPrefix"];
                for (int i = 0; i < props.Length; i++)
                {
                    if (panel.TryGetProperty(props[i], out JsonElement e)
                        && e.ValueKind == JsonValueKind.String
                        && e.GetString() is { Length: >= 1 and <= 4 } s
                        && s.All(char.IsAsciiLetter))
                    {
                        names[i] = s.ToUpperInvariant();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Info($"读取端口名配置失败（{ex.Message}），按规范名 X/Y/IR/HR 探测显示");
        }
        return [(names[0], false), (names[1], true), (names[2], false), (names[3], true)];
    }

    /// <summary>面板显示记法：端口名 + 两位补零下标（如 B00、AI07）。</summary>
    private static string FormatName(string prefix, int index) => prefix + index.ToString("D2");

    private static int _failures;

    /// <summary>Ctrl+C 置位，watch 等长循环据此优雅退出。</summary>
    private static volatile bool _exitRequested;

    private static async Task<int> Main(string[] args)
    {
        string command = args.Length > 0 ? args[0].ToLowerInvariant() : "check";
        int port = 44818;
        int argIndex = 1;
        if (argIndex < args.Length && int.TryParse(args[argIndex], out int parsedPort))
        {
            port = parsedPort;
            argIndex++;
        }
        string[] rest = args.Skip(argIndex).ToArray();

        Console.CancelKeyPress += (_, e) => { e.Cancel = true; _exitRequested = true; };
        try
        {
            switch (command)
            {
                case "check": await CheckAsync(port); break;
                case "browse": await BrowseAsync(port); break;
                case "watch": await WatchAsync(port); break;
                case "discover": await DiscoverAsync(port); break;
                case "read": await ReadOneAsync(port, RequireSymbol(rest)); break;
                case "write": await WriteOneAsync(port, RequireSymbol(rest), RequireValue(rest)); break;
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

    private static async Task CheckAsync(int port)
    {
        Info($"UDP ListIdentity 发现 127.0.0.1:{port} ...");
        EnipIdentityInfo? identity = await EnipClient.ListIdentityAsync(
            new IPEndPoint(IPAddress.Loopback, port), TimeSpan.FromSeconds(2));
        if (identity is null)
        {
            Fail("ListIdentity 无应答，请确认模拟器已启动且配置页勾选了 EtherNet/IP 通道");
            return;
        }
        Ok($"发现设备：{identity.Value.ProductName}（Vendor 0x{identity.Value.VendorId:X4} / 序列号 {identity.Value.SerialNumber} / state 0x{identity.Value.State:X2}）");

        Info($"连接 tcp://127.0.0.1:{port} 并注册会话 ...");
        using EnipClient client = await EnipClient.ConnectAsync(IPAddress.Loopback, port);
        Ok($"会话已建立：句柄 0x{client.SessionHandle:X8}");

        BrowseResult browse = await BrowseAllAsync(client);
        List<Point> points = browse.Points;
        var areas = points.GroupBy(p => p.Area).ToList();
        Ok($"符号寻址浏览成功：{points.Count} 个点位，区域 {string.Join("、", areas.Select(g => $"{g.Key}({g.Count()})"))}");

        var badReads = points.Where(p => p.Status != EnipProtocol.CipSuccess).ToList();
        if (badReads.Count == 0) Ok("全部点位读取状态均为 0x00（Success）");
        else Fail($"{badReads.Count} 个点位读取异常：{string.Join(", ", badReads.Select(p => $"{p.Name}=0x{p.Status:X2}"))}");

        // 可写位区（Y）：写反值 → 读回一致 → 还原
        Point? bit = points.FirstOrDefault(p => p.Writable && p.Value is bool);
        if (bit is null) Fail("未找到可写的位点位（Y 区）");
        else
        {
            bool original = (bool)bit.Value!;
            byte status = await client.WriteBitAsync(bit.Name, !original);
            (byte readStatus, object? readBack) = await client.ReadAsync(bit.Name);
            if (status == EnipProtocol.CipSuccess && readStatus == EnipProtocol.CipSuccess && Equals(readBack, !original))
                Ok($"写 {bit.Name}={!original} → Success，读回一致");
            else Fail($"写 {bit.Name} 失败：CIP 状态 0x{status:X2}，读回 {Format(readBack)}");
            await client.WriteBitAsync(bit.Name, original); // 还原
        }

        // 可写寄存器区（HR）：写新值 → 读回一致 → 还原
        Point? reg = points.FirstOrDefault(p => p.Writable && p.Value is ushort);
        if (reg is null) Fail("未找到可写的寄存器点位（HR 区）");
        else
        {
            ushort original = (ushort)reg.Value!;
            ushort probe = (ushort)(original == 1234 ? 4321 : 1234);
            byte status = await client.WriteWordAsync(reg.Name, probe);
            (byte readStatus, object? readBack) = await client.ReadAsync(reg.Name);
            if (status == EnipProtocol.CipSuccess && readStatus == EnipProtocol.CipSuccess && Equals(readBack, probe))
                Ok($"写 {reg.Name}={probe} → Success，读回一致");
            else Fail($"写 {reg.Name} 失败：CIP 状态 0x{status:X2}，读回 {Format(readBack)}");
            await client.WriteWordAsync(reg.Name, original); // 还原
        }

        // 只读区写入 → 0x08（Service not supported）
        Point? roBit = points.FirstOrDefault(p => !p.Writable && p.Value is bool);
        if (roBit is null) Info("X 区为空，跳过只读位拒绝检查");
        else
        {
            byte status = await client.WriteBitAsync(roBit.Name, true);
            if (status == EnipProtocol.CipServiceNotSupported) Ok($"写只读点 {roBit.Name} → 0x08（符合约定）");
            else Fail($"写只读点 {roBit.Name} 返回 0x{status:X2}，期望 0x08");
        }
        Point? roWord = points.FirstOrDefault(p => !p.Writable && p.Value is ushort);
        if (roWord is null) Info("IR 区为空，跳过只读寄存器拒绝检查");
        else
        {
            byte status = await client.WriteWordAsync(roWord.Name, 1);
            if (status == EnipProtocol.CipServiceNotSupported) Ok($"写只读点 {roWord.Name} → 0x08（符合约定）");
            else Fail($"写只读点 {roWord.Name} 返回 0x{status:X2}，期望 0x08");
        }

        // 错误码：未知符号 → 0x16；下标越界 → 0x05
        (byte unknownStatus, _) = await client.ReadAsync("FOO9");
        if (unknownStatus == EnipProtocol.CipObjectDoesNotExist) Ok("读未知符号 FOO9 → 0x16（符合约定）");
        else Fail($"读未知符号返回 0x{unknownStatus:X2}，期望 0x16");
        // 越界 = 输入区点位数量对应的下标（区名复用 browse 实际解析的前缀，发生回退时同样成立）
        string inputPrefix = browse.Prefixes[0];
        (byte overStatus, _) = await client.ReadAsync(FormatName(inputPrefix, points.Count(p => p.Area == inputPrefix)));
        if (overStatus == EnipProtocol.CipPathDestinationUnknown) Ok("读越界下标 → 0x05（符合约定）");
        else Fail($"读越界下标返回 0x{overStatus:X2}，期望 0x05");

        // Identity 对象：GetAttributeSingle 属性 7 = 产品名（CIP STRING：uint16 长度 + 字符）
        (byte idStatus, byte[] idData) = await client.GetIdentityAttributeAsync(7);
        string productName = idStatus == EnipProtocol.CipSuccess && idData.Length >= 2
            ? Encoding.ASCII.GetString(idData[2..(2 + BinaryPrimitives.ReadUInt16LittleEndian(idData))])
            : $"<状态 0x{idStatus:X2}>";
        if (productName == identity.Value.ProductName) Ok($"TCP 读 Identity 属性 7 = \"{productName}\"（与 ListIdentity 一致）");
        else Fail($"TCP 读 Identity 属性 7 得 \"{productName}\"，期望 \"{identity.Value.ProductName}\"");

        // 外部变更同步：提示用户在模拟器面板/其它通道改一个只读点位
        Point? ro = points.FirstOrDefault(p => !p.Writable);
        if (ro is not null)
        {
            Info($"外部同步检查：请在 10 秒内在模拟器面板（或 Modbus/MQTT/OPC UA）修改 {ro.Name} 的值...");
            (_, object? before) = await client.ReadAsync(ro.Name);
            object? after = before;
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (!_exitRequested && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
                (_, after) = await client.ReadAsync(ro.Name);
                if (!Equals(after, before)) break;
            }
            if (!Equals(after, before)) Ok($"检测到 {ro.Name} 外部变更：{Format(before)} → {Format(after)}（数据区共享正常）");
            else Info($"10 秒内未检测到 {ro.Name} 变化，跳过该项（不算失败）");
        }

        // 注销会话后旧句柄失效：再发 SendRRData → 封装状态 0x650（UnregisterSession 本身按规范不应答）
        await client.UnregisterAsync();
        (uint encapStatus, _) = await client.SendCipAsync(EnipClient.BuildReadRequest("X0"));
        if (encapStatus == EnipProtocol.StatusInvalidSession) Ok("注销后旧句柄回封装状态 0x650（符合规范）");
        else Fail($"注销后旧句柄返回封装状态 0x{encapStatus:X}，期望 0x650");

        Console.WriteLine();
        Console.WriteLine(_failures == 0 ? "===== 全部检查通过 =====" : $"===== {_failures} 项检查失败 =====");
    }

    // ---------- browse / watch / discover / read / write ----------

    private static async Task BrowseAsync(int port)
    {
        using EnipClient client = await EnipClient.ConnectAsync(IPAddress.Loopback, port);
        foreach (Point p in (await BrowseAllAsync(client)).Points)
            Console.WriteLine($"  {p.Name,-8} {(p.Writable ? "读写" : "只读"),-4} = {Format(p.Value)}  [0x{p.Status:X2}]");
    }

    private static async Task WatchAsync(int port)
    {
        using EnipClient client = await EnipClient.ConnectAsync(IPAddress.Loopback, port);
        List<Point> points = (await BrowseAllAsync(client)).Points;
        // stdin 重定向时 Console.KeyAvailable 抛异常，此时仅支持 Ctrl+C 退出
        bool interactive = !Console.IsInputRedirected;
        Info($"开始监视 {points.Count} 个点位（250ms 轮询），按 Ctrl+C 或任意键退出");
        var current = points.ToDictionary(p => p.Name, p => p.Value);
        while (!_exitRequested && (!interactive || !Console.KeyAvailable))
        {
            await Task.Delay(250);
            foreach (Point p in points)
            {
                (_, object? value) = await client.ReadAsync(p.Name);
                if (Equals(current[p.Name], value)) continue;
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {p.Name}: {Format(current[p.Name])} → {Format(value)}");
                current[p.Name] = value;
            }
        }
        if (interactive && Console.KeyAvailable)
        {
            Console.ReadKey(intercept: true);
        }
    }

    private static async Task DiscoverAsync(int port)
    {
        EnipIdentityInfo? id = await EnipClient.ListIdentityAsync(
            new IPEndPoint(IPAddress.Loopback, port), TimeSpan.FromSeconds(2));
        if (id is null)
        {
            Fail($"127.0.0.1:{port} 无 ListIdentity 应答");
            return;
        }
        EnipIdentityInfo v = id.Value;
        Console.WriteLine($"""
              产品名称   : {v.ProductName}
              厂商 ID    : 0x{v.VendorId:X4}
              设备类型   : {v.DeviceType}（14=可编程控制器）
              产品代码   : {v.ProductCode}
              版本       : {v.MajorRevision}.{v.MinorRevision}
              序列号     : {v.SerialNumber}
              状态       : 0x{v.State:X2}
            """);
    }

    private static async Task ReadOneAsync(int port, string symbol)
    {
        using EnipClient client = await EnipClient.ConnectAsync(IPAddress.Loopback, port);
        (byte status, object? value) = await client.ReadAsync(symbol);
        if (status != EnipProtocol.CipSuccess) Fail($"读 {symbol} 返回 CIP 状态 0x{status:X2}");
        else Console.WriteLine($"  {symbol} = {Format(value)}");
    }

    private static async Task WriteOneAsync(int port, string symbol, string valueText)
    {
        using EnipClient client = await EnipClient.ConnectAsync(IPAddress.Loopback, port);
        // 先读一次拿 CIP 类型头判定位/字（BOOL=位区、UINT=寄存器区），自定义端口名同样适用
        (byte readStatus, object? current) = await client.ReadAsync(symbol);
        if (readStatus != EnipProtocol.CipSuccess || current is null)
        {
            Fail($"读 {symbol} 返回 CIP 状态 0x{readStatus:X2}（符号不存在或下标越界，用 browse 查看点位）");
            return;
        }
        byte status = current switch
        {
            bool => await client.WriteBitAsync(symbol, ParseBool(valueText)),
            ushort => await client.WriteWordAsync(symbol, ParseWord(valueText)),
            _ => throw new Exception($"未知点位类型 {current.GetType().Name}"),
        };
        (_, object? readBack) = await client.ReadAsync(symbol);
        if (status == EnipProtocol.CipSuccess) Ok($"写 {symbol} 成功，读回 {Format(readBack)}");
        else Fail($"写 {symbol} 返回 CIP 状态 0x{status:X2}（0x08=只读区不支持写入）");
    }

    // ---------- 点位浏览 ----------

    private sealed record Point(string Area, string Name, bool Writable, byte Status, object? Value);

    /// <summary>browse 结果：点位列表 + 四区实际解析用的前缀（含回退后的规范名），供后续用例复用。</summary>
    private sealed record BrowseResult(List<Point> Points, string[] Prefixes);

    /// <summary>按端口名逐下标探测四区，直到某区首个点位回 0x05（越界）为止；
    /// 自定义名整区解析不到（0x16，多为改名后通道未重启）时回退规范名。</summary>
    private static async Task<BrowseResult> BrowseAllAsync(EnipClient client)
    {
        var result = new List<Point>();
        var prefixes = new string[AreaPrefixes.Length];
        for (int a = 0; a < AreaPrefixes.Length; a++)
        {
            (string prefix, bool writable) = AreaPrefixes[a];
            (byte probeStatus, _) = await client.ReadAsync(FormatName(prefix, 0));
            if (probeStatus == EnipProtocol.CipObjectDoesNotExist && prefix != CanonicalPrefixes[a])
            {
                Info($"{prefix}00 解析不到（端口名改后通道未重启？），该区回退规范名 {CanonicalPrefixes[a]} 探测");
                prefix = CanonicalPrefixes[a];
            }
            prefixes[a] = prefix;
            for (int i = 0; i < 512; i++)
            {
                string name = FormatName(prefix, i);
                (byte status, object? value) = await client.ReadAsync(name);
                if (status == EnipProtocol.CipPathDestinationUnknown) break; // 越界，该区结束
                if (status != EnipProtocol.CipSuccess)
                {
                    throw new Exception($"读 {name} 返回 CIP 状态 0x{status:X2}");
                }
                result.Add(new Point(prefix, name, writable, status, value));
            }
        }
        if (result.Count == 0) throw new Exception("未发现任何点位（面板点数为 0 或通道未启用）");
        return new BrowseResult(result, prefixes);
    }

    // ---------- 输入输出助手 ----------

    private static bool ParseBool(string text)
        => bool.TryParse(text, out bool b) ? b : throw new Exception($"位区写入值应为 true/false，收到 \"{text}\"");

    private static ushort ParseWord(string text)
        => ushort.TryParse(text, out ushort u) ? u : throw new Exception($"寄存器区写入值应为 0~65535，收到 \"{text}\"");

    private static string RequireSymbol(string[] rest)
        => rest.Length > 0 ? rest[0] : throw new Exception("缺少符号名（如 HR0）");

    private static string RequireValue(string[] rest)
        => rest.Length > 1 ? rest[1] : throw new Exception("缺少写入值（如 1234 或 true）");

    private static string Format(object? value) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        _ => value.ToString() ?? "?",
    };

    private static void Ok(string msg) => Write(" [通过] ", ConsoleColor.Green, msg);

    // 失败即计数，保证 check 汇总文案与进程退出码如实反映失败项
    private static void Fail(string msg) => WriteCounted(" [失败] ", ConsoleColor.Red, msg);
    private static void Info(string msg) => Write(" [信息] ", ConsoleColor.DarkGray, msg);

    private static void WriteCounted(string tag, ConsoleColor color, string msg)
    {
        _failures++;
        Write(tag, color, msg);
    }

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
            EtherNet/IP 演示客户端（连接运行中的 PLCSimulator，默认 tcp/udp://127.0.0.1:44818，仅显式消息）
              check    [port]                全自动验证：发现/会话/读/写回读/只读拒绝/错误码/身份/外部同步/注销
              browse   [port]                浏览全部点位当前值（按 settings.json Panel 端口名探测，解析不到时回退规范名）
              watch    [port]                轮询监视点位变化（Ctrl+C 或任意键退出）
              discover [port]                UDP ListIdentity 发现，显示 Identity 对象字段
              read     [port] <符号>         读单点，如 read AO00（端口名取 settings.json Panel 配置）
              write    [port] <符号> <值>    写单点，如 write AO00 1234 / write B01 true（类型按点位实际类型判定）
            """);
    }
}
