using System.Text;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Logging;

namespace PLCSimulator.Core.Mqtt;

/// <summary>
/// MQTT 通道（<see cref="ICommChannel"/> 实现）：作为 MQTT 客户端连接外部 broker，
/// 周期发布面板点位遥测（{前缀}/telemetry），订阅写入指令（{前缀}/write/y、{前缀}/write/hr）
/// 落到 <see cref="PlcDataStore"/>；topic 与载荷约定见 <see cref="MqttPayload"/>。
/// 首次连接失败抛异常（启动失败语义）；运行中断线由后台循环按 3s 间隔重连，每次连上自动重新订阅。
/// </summary>
public sealed class MqttChannel : ICommChannel
{
    /// <summary>断线后的重连间隔。</summary>
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(3);

    private readonly PlcDataStore _store;
    private readonly MqttChannelOptions _options;
    private readonly TrafficLog _log;
    private readonly MqttFactory _factory = new();
    private IMqttClient? _client;
    private MqttClientOptions? _clientOptions;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private long _seq;
    private int _writeErrorCount;

    /// <summary>注入数据区、通道参数与通讯日志（省略时自建独立日志）。</summary>
    public MqttChannel(PlcDataStore store, MqttChannelOptions options, TrafficLog? log = null)
    {
        _store = store;
        _options = options;
        _log = log ?? new TrafficLog();
    }

    /// <summary>通道已启动（含断线重连窗口期）。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>当前是否与 broker 处于连接状态。</summary>
    public bool IsConnected => _client?.IsConnected == true;

    /// <summary>启动以来累计发布遥测条数。</summary>
    public long PublishedCount => Interlocked.Read(ref _seq);

    /// <summary>启动以来写入指令解析/越界失败次数。</summary>
    public int WriteErrorCount => Volatile.Read(ref _writeErrorCount);

    /// <summary>通讯日志（环形缓冲）。</summary>
    public TrafficLog Log => _log;

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("MqttChannel 已在运行");
        }
        if (!MqttTopics.IsValidPrefix(_options.TopicPrefix))
        {
            throw new InvalidOperationException($"topic 前缀非法：\"{_options.TopicPrefix}\"（不能为空、含空白或通配符 +/#）");
        }

        MqttClientOptionsBuilder builder = new MqttClientOptionsBuilder()
            .WithTcpServer(_options.BrokerHost, _options.BrokerPort)
            .WithClientId(_options.ClientId)
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30));
        if (!string.IsNullOrEmpty(_options.Username))
        {
            builder = builder.WithCredentials(_options.Username, _options.Password ?? "");
        }
        _clientOptions = builder.Build();

        IMqttClient client = _factory.CreateMqttClient();
        client.ConnectedAsync += _ => SubscribeAsync();
        client.ApplicationMessageReceivedAsync += OnMessageAsync;
        _client = client;

        // 首次连接快速失败：超时/拒绝即启动失败，运行后的断线交给后台循环重连
        using var timeout = new CancellationTokenSource(_options.ConnectTimeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            await client.ConnectAsync(_clientOptions, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await CleanupClientAsync(client);
            throw new InvalidOperationException($"连接 broker 超时（{_options.BrokerHost}:{_options.BrokerPort}）");
        }
        catch
        {
            await CleanupClientAsync(client);
            throw;
        }

        IsRunning = true;
        // 后台重连循环链接外部 ct：调用方取消即终止循环，与 ICommChannel 契约一致
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _loop = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }
        IsRunning = false;
        _cts!.Cancel();
        try
        {
            if (_loop is not null)
            {
                await _loop;
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        _cts.Dispose();
        _cts = null;
        _loop = null;
        await CleanupClientAsync(_client);
        _client = null;
    }

    /// <summary>发布与重连共用后台循环：断线按 <see cref="ReconnectDelay"/> 重试，连上后按周期发布遥测。</summary>
    private async Task RunLoopAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(50, _options.PublishIntervalMs));
        DateTime nextPublish = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            IMqttClient client = _client!;
            if (!client.IsConnected)
            {
                try
                {
                    await client.ConnectAsync(_clientOptions!, ct); // ConnectedAsync 内重新订阅
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    try
                    {
                        await Task.Delay(ReconnectDelay, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
                continue;
            }

            if (DateTime.UtcNow >= nextPublish)
            {
                nextPublish = DateTime.UtcNow + interval;
                await PublishOnceAsync(client, ct);
            }
            else
            {
                // 轮询到下次发布点，上限 1s 以便及时感知断线
                TimeSpan remaining = nextPublish - DateTime.UtcNow;
                await Task.Delay(remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1), ct);
            }
        }
    }

    private async Task PublishOnceAsync(IMqttClient client, CancellationToken ct)
    {
        long seq = Interlocked.Increment(ref _seq);
        string json = MqttPayload.BuildTelemetry(_store, _options.Areas, seq, DateTime.Now);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        MqttApplicationMessage message = new MqttApplicationMessageBuilder()
            .WithTopic(MqttTopics.Telemetry(_options.TopicPrefix))
            .WithPayload(bytes)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();
        try
        {
            await client.PublishAsync(message, ct);
            _log.Add(TrafficDirection.Tx, bytes, $"MQTT TX {MqttTopics.Telemetry(_options.TopicPrefix)} {json}");
        }
        catch (Exception)
        {
            // 断线窗口内发布失败：本轮作废（seq 已计数，仅作序号用），重连后继续
        }
    }

    /// <summary>每次（重）连接成功后重新订阅两个写入指令 topic（CleanSession 下订阅不持久）。</summary>
    private async Task SubscribeAsync()
    {
        IMqttClient client = _client!;
        await client.SubscribeAsync(
            MqttTopics.WriteY(_options.TopicPrefix, _options.Areas.OutputName), MqttQualityOfServiceLevel.AtLeastOnce);
        await client.SubscribeAsync(
            MqttTopics.WriteHr(_options.TopicPrefix, _options.Areas.HrName), MqttQualityOfServiceLevel.AtLeastOnce);
    }

    private Task OnMessageAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        string topic = e.ApplicationMessage.Topic;
        bool isBits = topic == MqttTopics.WriteY(_options.TopicPrefix, _options.Areas.OutputName);
        if (!isBits && topic != MqttTopics.WriteHr(_options.TopicPrefix, _options.Areas.HrName))
        {
            return Task.CompletedTask; // 约定外 topic 不处理（订阅过滤器之外的防御）
        }

        ArraySegment<byte> payloadSegment = e.ApplicationMessage.PayloadSegment;
        byte[] payload = payloadSegment.ToArray();
        string payloadText = Encoding.UTF8.GetString(payloadSegment);
        _log.Add(TrafficDirection.Rx, payload, $"MQTT RX {topic} {payloadText}");
        int areaCount = isBits ? _options.Areas.OutputCount : _options.Areas.HrCount;
        if (!MqttPayload.TryParseWrite(payloadText, isBits, areaCount, out int addr, out bool[] bits, out ushort[] words, out string parseError))
        {
            Interlocked.Increment(ref _writeErrorCount);
            return Task.CompletedTask;
        }

        if (isBits)
        {
            _store.WriteCoils(addr, bits);
        }
        else
        {
            _store.WriteRegisters(addr, words);
        }
        return Task.CompletedTask;
    }

    private static async Task CleanupClientAsync(IMqttClient? client)
    {
        if (client is null)
        {
            return;
        }
        try
        {
            await client.DisconnectAsync();
        }
        catch (Exception)
        {
            // broker 不可达时断开失败不影响释放
        }
        client.Dispose();
    }
}
