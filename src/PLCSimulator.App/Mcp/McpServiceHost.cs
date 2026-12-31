using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PLCSimulator.App.ViewModels;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.Mcp;

/// <summary>
/// MCP 服务主机：Streamable HTTP 传输（兼容旧版 HTTP+SSE），由 McpViewModel 驱动，
/// 随主服务启停与配置页“启用 MCP 服务”勾选联动开关；
/// 监听地址由“仅本机”勾选决定（127.0.0.1 / 0.0.0.0），端口固定 8765，端点形如 http://127.0.0.1:8765/mcp。
/// </summary>
public sealed class McpServiceHost
{
    /// <summary>固定监听端口（端点文案与 UseUrls 均由此拼装）。</summary>
    public const int Port = 8765;

    /// <summary>接入地址文本：仅本机时为 127.0.0.1，开放局域网时显示通配监听地址。</summary>
    public static string BuildEndpoint(bool listenLocalOnly)
        => $"http://{(listenLocalOnly ? "127.0.0.1" : "0.0.0.0")}:{Port}/mcp";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private WebApplication? _app;
    private McpLogService? _log;
    /// <summary>目标运行状态（gate 内读写）：Restart 仅在此为 true 时执行，避免主停止流程排队后服务复活。</summary>
    private bool _shouldRun;

    /// <summary>当前运行服务的启动快照（未运行时为 null，读取方式与 <see cref="IsRunning"/> 相同）。
    /// VM 展示文案据此取词，与服务实际寻址恒同源——含服务已在运行时重复启动的空转路径。</summary>
    public CommPointAreas? ActiveAreas => _activeAreas;
    private CommPointAreas? _activeAreas;

    /// <summary>优雅停止等待上限：超时强制断连，防止在途请求与 UI 线程互相等待拖长关窗。</summary>
    private const int StopTimeoutMs = 3000;

    /// <summary>是否已有运行中的宿主实例（即时读取，不参与 gate 排队，可能与排队中的启停请求短暂不一致）。</summary>
    public bool IsRunning => _app is not null;

    // 本类为服务组件，所有 await 一律 ConfigureAwait(false)：续延固定在线程池执行，
    // 使 finally 的 gate.Release 不依赖发起方同步上下文——否则 UI 线程发起的停止/重启
    // 持有 gate 期间关窗（ShutdownServices 同步等待）会形成无界死锁。

    /// <summary>启动服务（areas 为调用方在 UI 线程捕获的面板端口名/点位数启动快照，
    /// 改名与点位调整在下次重启服务时生效，与 MQTT/OPC UA/EtherNet-IP 约定一致）；
    /// 端口占用等异常向上抛出，由调用方提示。</summary>
    public async Task StartAsync(PlcDataStore store, IPanelSnapshotProvider panel, LadderEngine engine, CommPointAreas areas, bool listenLocalOnly, McpLogService log)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _shouldRun = true;
            await StartCoreAsync(store, panel, engine, areas, listenLocalOnly, log).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>重启以切换监听地址；目标状态为停止时跳过（与主停止流程排队后不再复活）。</summary>
    public async Task RestartAsync(PlcDataStore store, IPanelSnapshotProvider panel, LadderEngine engine, CommPointAreas areas, bool listenLocalOnly, McpLogService log)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_shouldRun)
            {
                return;
            }
            await StopCoreAsync().ConfigureAwait(false);
            await StartCoreAsync(store, panel, engine, areas, listenLocalOnly, log).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>已持有 _gate 的启动实现；启动失败时释放已构建的 WebApplication，避免重试累积泄漏。</summary>
    private async Task StartCoreAsync(PlcDataStore store, IPanelSnapshotProvider panel, LadderEngine engine, CommPointAreas areas, bool listenLocalOnly, McpLogService log)
    {
        if (_app is not null)
        {
            return;
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(BuildEndpoint(listenLocalOnly).Replace("/mcp", ""));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(panel);
        builder.Services.AddSingleton(engine);
        builder.Services.AddSingleton(log);
        builder.Services.AddSingleton(typeof(CommPointAreas), areas);
        builder.Services.AddSingleton<PlcPanelTools>();
        builder.Services.AddMcpServer()
            .WithHttpTransport(o =>
            {
                // 启用旧版 HTTP+SSE 传输（GET /sse + POST /message），兼容先开 SSE 流的客户端；
                // 注意：EnableLegacySse 与 Stateless 互斥，开启 SSE 即回到会话模式（标准 Streamable HTTP 客户端走 /mcp 正常握手）
#pragma warning disable MCP9004 // 过时但有意保留：旧版 SSE 客户端兼容依赖此开关，本服务仅监听本机/受控局域网
                o.EnableLegacySse = true;
#pragma warning restore MCP9004
            })
            .WithTools<PlcPanelTools>();
        WebApplication app = builder.Build();
        // 连接日志：SSE/流式长连接建立与断开、Streamable HTTP 会话建立（响应带 Mcp-Session-Id）与关闭（DELETE）
        app.Use(async (ctx, next) =>
        {
            string path = ctx.Request.Path.Value ?? "";
            if (path is not ("/mcp" or "/" or "/sse" or "/message"))
            {
                await next();
                return;
            }
            string remote = ctx.Connection.RemoteIpAddress?.ToString() ?? "未知地址";
            string httpMethod = ctx.Request.Method;
            if (httpMethod == "GET" && path is "/mcp" or "/" or "/sse")
            {
                log.Log("连接", $"长连接建立 ← {remote}（{path}）");
                try
                {
                    await next();
                }
                finally
                {
                    log.Log("连接", $"长连接断开 → {remote}（{path}）");
                }
                return;
            }
            string? sessionBefore = ctx.Request.Headers["Mcp-Session-Id"].FirstOrDefault();
            await next();
            if (httpMethod == "POST" && sessionBefore is null)
            {
                string? sessionAfter = ctx.Response.Headers["Mcp-Session-Id"].FirstOrDefault();
                if (sessionAfter is not null)
                {
                    log.Log("连接", $"MCP 会话建立 ← {remote}（会话 {ShortSession(sessionAfter)}）");
                }
            }
            else if (httpMethod == "DELETE" && sessionBefore is not null)
            {
                log.Log("连接", $"MCP 会话关闭 → {remote}（会话 {ShortSession(sessionBefore)}）");
            }
        });
        // /mcp 为标准端点；根路径同时映射，兼容只填 host:port 的 MCP 客户端
        app.MapMcp("/mcp");
        app.MapMcp("/");
        try
        {
            await app.StartAsync().ConfigureAwait(false);
        }
        catch
        {
            // 端口占用等启动失败：已构建实例无其他持有者，确定性释放后再上抛
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        _app = app;
        _activeAreas = areas;
        _log = log;
        log.Log("服务", $"MCP 服务启动，监听 {BuildEndpoint(listenLocalOnly).Replace("/mcp", "")}");
    }

    private static string ShortSession(string session)
        => session.Length > 8 ? session[..8] : session;

    /// <summary>停止服务并置目标状态为停止：排队中的重启随后自动跳过，不会复活。</summary>
    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _shouldRun = false;
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>已持有 _gate 的停止实现；优雅等待上限 3 秒，超时强制断连（关窗路径 UI 线程同步等待，不能拖满默认 30 秒）。</summary>
    private async Task StopCoreAsync()
    {
        if (_app is not { } app)
        {
            return;
        }
        _app = null;
        _activeAreas = null;
        try
        {
            using var cts = new CancellationTokenSource(StopTimeoutMs);
            await app.StopAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _log?.Log("服务", "MCP 优雅停止超时，已强制断开在途连接");
        }
        finally
        {
            // 非 OCE 异常也会执行：WebApplication 确定性释放（与启动失败路径对称），异常继续上抛
            await app.DisposeAsync().ConfigureAwait(false);
        }
        _log?.Log("服务", "MCP 服务已停止");
    }
}
