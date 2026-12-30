using Opc.Ua;
using Opc.Ua.Client;

// 演示有意使用参考栈的同步便捷 API（SelectEndpoint/Browse/Read/Write），抑制过时告警
#pragma warning disable CS0618

namespace OpcUaDemo;

/// <summary>
/// OPC UA 客户端演示工具：连接运行中的 PLCSimulator 服务器，验证四区地址空间的读写约定。
/// 用法（port 可省略，默认 4840）：
///   dotnet run --project OpcUaDemo -- check  [port]                 全自动验证（浏览/读/写/只读拒绝/类型不符/外部同步）
///   dotnet run --project OpcUaDemo -- browse [port]                 浏览全部点位当前值
///   dotnet run --project OpcUaDemo -- watch  [port]                 轮询监视点位变化（Ctrl+C 或任意键退出）
///   dotnet run --project OpcUaDemo -- read   [port] &lt;节点&gt;         读单点，如 HR00
///   dotnet run --project OpcUaDemo -- write  [port] &lt;节点&gt; &lt;值&gt;    写单点，布尔 true/false 或 0~65535
/// </summary>
internal static class Program
{
    /// <summary>与服务端 OpcUaAddressSpace.NamespaceUri 保持一致。</summary>
    private const string NamespaceUri = "http://plcsimulator.org/opcua";

    private static int _failures;

    /// <summary>Ctrl+C 置位，watch 等长循环据此优雅退出。</summary>
    private static volatile bool _exitRequested;

    private static async Task<int> Main(string[] args)
    {
        string command = args.Length > 0 ? args[0].ToLowerInvariant() : "check";
        int port = 4840;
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
                case "read": await ReadOneAsync(port, RequireNode(rest)); break;
                case "write": await WriteOneAsync(port, RequireNode(rest), ParseValue(RequireValue(rest))); break;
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
        Info($"连接 opc.tcp://127.0.0.1:{port}（匿名 + None 策略）...");
        using ISession session = await ConnectAsync(port);
        Ok($"会话已建立：{session.SessionName}，服务端 {session.Endpoint.EndpointUrl}");

        List<Point> points = ReadAllPoints(session);
        var areas = points.GroupBy(p => p.Area).ToList();
        Ok($"地址空间浏览成功：{points.Count} 个点位，区域 {string.Join("、", areas.Select(g => $"{g.Key}({g.Count()})"))}");

        var badReads = points.Where(p => p.Status != StatusCodes.Good).ToList();
        if (badReads.Count == 0) Ok("全部点位读取状态均为 Good");
        else Fail($"{badReads.Count} 个点位读取异常：{string.Join(", ", badReads.Select(p => $"{p.Name}={p.Status}"))}");

        // 可写位区（Y）：写反值 → 读回一致 → 还原
        Point? bit = points.FirstOrDefault(p => p.Writable && p.Value is bool);
        if (bit is null) Fail("未找到可写的布尔点位（Y 区）");
        else
        {
            bool original = (bool)bit.Value!;
            StatusCode code = WriteValue(session, bit.Id, !original);
            object? readBack = ReadValue(session, bit.Id);
            if (code == StatusCodes.Good && Equals(readBack, !original)) Ok($"写 {bit.Name}={!original} → Good，读回一致");
            else Fail($"写 {bit.Name} 失败：状态 {code}，读回 {Format(readBack)}");
            WriteValue(session, bit.Id, original); // 还原
        }

        // 可写寄存器区（HR）：写新值 → 读回一致 → 还原
        Point? reg = points.FirstOrDefault(p => p.Writable && p.Value is ushort);
        if (reg is null) Fail("未找到可写的 UInt16 点位（HR 区）");
        else
        {
            ushort original = (ushort)reg.Value!;
            ushort probe = (ushort)(original == 1234 ? 4321 : 1234);
            StatusCode code = WriteValue(session, reg.Id, probe);
            object? readBack = ReadValue(session, reg.Id);
            if (code == StatusCodes.Good && Equals(readBack, probe)) Ok($"写 {reg.Name}={probe} → Good，读回一致");
            else Fail($"写 {reg.Name} 失败：状态 {code}，读回 {Format(readBack)}");
            WriteValue(session, reg.Id, original); // 还原
        }

        // 只读点位（X/IR）写入 → BadNotWritable
        Point? ro = points.FirstOrDefault(p => !p.Writable);
        if (ro is null) Fail("未找到只读点位（X/IR 区）");
        else
        {
            object probeValue = ro.Value is bool ? true : (object)(ushort)1;
            StatusCode code = WriteValue(session, ro.Id, probeValue);
            if (code == StatusCodes.BadNotWritable) Ok($"写只读点 {ro.Name} → BadNotWritable（符合约定）");
            else Fail($"写只读点 {ro.Name} 返回 {code}，期望 BadNotWritable");
        }

        // 类型不符（UInt16 点写字符串）→ BadTypeMismatch
        if (reg is not null)
        {
            StatusCode code = WriteValue(session, reg.Id, "oops");
            if (code == StatusCodes.BadTypeMismatch) Ok($"向 {reg.Name} 写字符串 → BadTypeMismatch（符合约定）");
            else Fail($"向 {reg.Name} 写字符串返回 {code}，期望 BadTypeMismatch");
        }

        // 外部变更同步：提示用户在模拟器面板/其它通道改一个只读点位
        if (ro is not null)
        {
            Info($"外部同步检查：请在 10 秒内在模拟器面板（或 Modbus/MQTT）修改 {ro.Name} 的值...");
            object? before = ReadValue(session, ro.Id);
            object? after = before;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!_exitRequested && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
                after = ReadValue(session, ro.Id);
                if (!Equals(after, before)) break;
            }
            if (!Equals(after, before)) Ok($"检测到 {ro.Name} 外部变更：{Format(before)} → {Format(after)}（同步循环工作正常）");
            else Info($"10 秒内未检测到 {ro.Name} 变化，跳过该项（不算失败）");
        }

        session.Close();
        Console.WriteLine();
        Console.WriteLine(_failures == 0 ? "===== 全部检查通过 =====" : $"===== {_failures} 项检查失败 =====");
    }

    // ---------- browse / watch / read / write ----------

    private static async Task BrowseAsync(int port)
    {
        using ISession session = await ConnectAsync(port);
        foreach (Point p in ReadAllPoints(session))
            Console.WriteLine($"  {p.Name,-8} {(p.Writable ? "读写" : "只读"),-4} = {Format(p.Value)}  [{p.Status}]");
        session.Close();
    }

    private static async Task WatchAsync(int port)
    {
        using ISession session = await ConnectAsync(port);
        List<Point> points = ReadAllPoints(session);
        // stdin 重定向时 Console.KeyAvailable 抛异常，此时仅支持 Ctrl+C 退出
        bool interactive = !Console.IsInputRedirected;
        Info($"开始监视 {points.Count} 个点位（250ms 轮询），按 Ctrl+C 或任意键退出");
        var current = points.ToDictionary(p => p.Id, p => p.Value);
        while (!_exitRequested && (!interactive || !Console.KeyAvailable))
        {
            await Task.Delay(250);
            foreach (Point p in ReadAllPoints(session))
            {
                if (Equals(current[p.Id], p.Value)) continue;
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {p.Name}: {Format(current[p.Id])} → {Format(p.Value)}");
                current[p.Id] = p.Value;
            }
        }
        if (interactive && Console.KeyAvailable)
        {
            Console.ReadKey(intercept: true);
        }
        session.Close();
    }

    private static async Task ReadOneAsync(int port, string nodeText)
    {
        using ISession session = await ConnectAsync(port);
        Point p = FindPoint(session, nodeText);
        object? value = ReadValue(session, p.Id);
        Console.WriteLine($"  {p.Name} = {Format(value)}  （{(p.Writable ? "可写" : "只读")}）");
        session.Close();
    }

    private static async Task WriteOneAsync(int port, string nodeText, object value)
    {
        using ISession session = await ConnectAsync(port);
        Point p = FindPoint(session, nodeText);
        StatusCode code = WriteValue(session, p.Id, value);
        if (code == StatusCodes.Good) Ok($"写 {p.Name} = {Format(value)} 成功，读回 {Format(ReadValue(session, p.Id))}");
        else Fail($"写 {p.Name} 返回 {code}");
        session.Close();
    }

    // ---------- 地址空间浏览 ----------

    private sealed record Point(string Area, string Name, NodeId Id, bool Writable, object? Value, StatusCode Status);

    /// <summary>浏览 Objects/PLCSimulator 下各区域文件夹，读取每个变量节点的 Value 与 AccessLevel。</summary>
    private static List<Point> ReadAllPoints(ISession session)
    {
        // GetIndex 未命中返回 -1（0 为标准命名空间保留位），须按 int 判断后再用
        if (session.NamespaceUris.GetIndex(NamespaceUri) <= 0)
        {
            throw new Exception($"服务端未注册命名空间 {NamespaceUri}，请确认 OPC UA 通道已启动");
        }
        NodeId root = FindChild(session, ObjectIds.ObjectsFolder, "PLCSimulator");
        var result = new List<Point>();
        foreach (ReferenceDescription folder in BrowseChildren(session, root, (uint)NodeClass.Object))
        {
            NodeId folderId = Resolve(session, folder);
            foreach (ReferenceDescription variable in BrowseChildren(session, folderId, (uint)NodeClass.Variable))
            {
                NodeId id = Resolve(session, variable);
                session.Read(null, 0, TimestampsToReturn.Neither,
                    new ReadValueIdCollection
                    {
                        new ReadValueId { NodeId = id, AttributeId = Attributes.Value },
                        new ReadValueId { NodeId = id, AttributeId = Attributes.AccessLevel },
                    },
                    out DataValueCollection values, out _);
                bool writable = values.Count > 1 && values[1].Value is byte accessLevel
                    && (accessLevel & AccessLevels.CurrentWrite) != 0;
                result.Add(new Point(folder.DisplayName.Text, variable.DisplayName.Text, id,
                    writable, values[0].Value, values[0].StatusCode));
            }
        }
        if (result.Count == 0) throw new Exception("PLCSimulator 节点下未发现任何点位");
        return result;
    }

    private static NodeId FindChild(ISession session, NodeId parent, string name)
    {
        foreach (ReferenceDescription child in BrowseChildren(session, parent, 0))
            if (child.DisplayName.Text == name || child.BrowseName.Name == name)
                return Resolve(session, child);
        throw new Exception($"浏览未找到子节点 \"{name}\"");
    }

    private static List<ReferenceDescription> BrowseChildren(ISession session, NodeId parent, uint nodeClassMask)
    {
        var browser = new Browser(session)
        {
            BrowseDirection = BrowseDirection.Forward,
            ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
            IncludeSubtypes = true,
            NodeClassMask = nodeClassMask,
        };
        return browser.Browse(parent).ToList();
    }

    private static NodeId Resolve(ISession session, ReferenceDescription reference)
        => ExpandedNodeId.ToNodeId(reference.NodeId, session.NamespaceUris)!;

    private static Point FindPoint(ISession session, string nodeText)
    {
        Point? p = ReadAllPoints(session)
            .FirstOrDefault(x => x.Name.Equals(nodeText, StringComparison.OrdinalIgnoreCase));
        return p ?? throw new Exception($"点位 \"{nodeText}\" 不存在（用 browse 命令查看全部点位）");
    }

    // ---------- 客户端连接与底层读写 ----------

    private static async Task<ISession> ConnectAsync(int port)
    {
        string pki = Path.Combine(Path.GetTempPath(), "plcsimulator-ua-demo");
        var config = new ApplicationConfiguration
        {
            ApplicationName = "plcsimulator-opcua-demo",
            ApplicationType = ApplicationType.Client,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "own"),
                    SubjectName = "CN=PLCSimulatorOpcUaDemo",
                },
                TrustedPeerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "trusted"),
                },
                TrustedIssuerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "issuer"),
                },
            },
            TransportConfigurations = new TransportConfigurationCollection(),
            TransportQuotas = new TransportQuotas { OperationTimeout = 10000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 60000 },
        };
        await config.ValidateAsync(ApplicationType.Client);
        config.CertificateValidator.CertificateValidation += (_, e) => e.Accept = true;

        EndpointDescription endpoint = CoreClientUtils.SelectEndpoint(
            config, $"opc.tcp://127.0.0.1:{port}", useSecurity: false);
        var endpointConfiguration = EndpointConfiguration.Create(config);
        return await Session.Create(
            config, new ConfiguredEndpoint(null, endpoint, endpointConfiguration),
            updateBeforeConnect: false, checkDomain: false,
            sessionName: "plcsimulator-demo", sessionTimeout: 60000,
            identity: new UserIdentity(new AnonymousIdentityToken()), preferredLocales: null);
    }

    /// <summary>读节点 Value 属性（原始 Read 服务，避开版本间便捷方法差异）。</summary>
    private static object? ReadValue(ISession session, NodeId nodeId)
    {
        session.Read(null, 0, TimestampsToReturn.Neither,
            new ReadValueIdCollection { new ReadValueId { NodeId = nodeId, AttributeId = Attributes.Value } },
            out DataValueCollection values, out _);
        return values[0].Value;
    }

    /// <summary>写节点 Value 属性，返回首个操作状态码。</summary>
    private static StatusCode WriteValue(ISession session, NodeId nodeId, object value)
    {
        session.Write(null, new WriteValueCollection
        {
            new WriteValue { NodeId = nodeId, AttributeId = Attributes.Value, Value = new DataValue(new Variant(value)) },
        }, out StatusCodeCollection results, out _);
        return results[0];
    }

    // ---------- 输入输出助手 ----------

    private static object ParseValue(string text)
    {
        // 布尔仅接受字面量，避免把 0/1 误映射为 bool 写进 UInt16 点位
        if (bool.TryParse(text, out bool b)) return b;
        if (ushort.TryParse(text, out ushort u)) return u;
        throw new Exception($"无法解析写入值 \"{text}\"（位区用 true/false，寄存器区用 0~65535）");
    }

    private static string RequireNode(string[] rest)
        => rest.Length > 0 ? rest[0] : throw new Exception("缺少节点名（如 HR00）");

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
            OPC UA 演示客户端（连接运行中的 PLCSimulator，默认 opc.tcp://127.0.0.1:4840）
              check  [port]                全自动验证：浏览/读/写回读/只读拒绝/类型不符/外部同步
              browse [port]                浏览全部点位当前值
              watch  [port]                轮询监视点位变化（Ctrl+C 或任意键退出）
              read   [port] <节点>         读单点，如 read HR00
              write  [port] <节点> <值>    写单点，如 write HR00 1234 / write Y01 true
            """);
    }
}
