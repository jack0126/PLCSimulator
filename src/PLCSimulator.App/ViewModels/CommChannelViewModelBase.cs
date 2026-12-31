using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// 通讯通道视图模型基类（<see cref="ICommChannelViewModel"/> 的公共实现骨架）：
/// 统一承载 Enabled/IsRunning 可观察属性、状态上报与"接管服务实例 → 停止 → 异常上报"的停止模板，
/// 子类只需提供 DisplayName、StatusLabel、TryStartAsync 与自身配置属性。
/// </summary>
public abstract partial class CommChannelViewModelBase : ObservableObject, ICommChannelViewModel
{
    /// <summary>状态上报器（停止异常经状态栏上报而非上抛）。</summary>
    protected readonly IStatusReporter _reporter;

    /// <summary>注入状态上报（服务启停编排由主 VM 负责）。</summary>
    protected CommChannelViewModelBase(IStatusReporter reporter)
    {
        _reporter = reporter;
    }

    /// <inheritdoc/>
    public abstract string DisplayName { get; }

    /// <inheritdoc/>
    public abstract string StatusLabel { get; }

    /// <summary>是否启用该通道（配置页勾选；启用后随主"启动/停止"同步开关）。</summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>通道服务是否运行中（变化经 PropertyChanged 通知主 VM 刷新运行态）。</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <inheritdoc/>
    public abstract Task<string?> TryStartAsync();

    /// <inheritdoc/>
    public abstract Task StopAsync();

    /// <summary>
    /// 停止服务的统一模板：原子接管服务实例（字段置空，重复停止幂等）、置 IsRunning=false，
    /// 再执行指定停止动作；停止异常经状态栏上报为 "{errorPrefix} 停止异常：…"，不上抛。
    /// </summary>
    protected Task StopServiceAsync<TService>(ref TService? service, string errorPrefix, Func<TService, Task> stopAsync)
        where TService : class
    {
        TService? current = Interlocked.Exchange(ref service, null);
        if (current is null)
        {
            return Task.CompletedTask;
        }
        IsRunning = false;
        return StopAndReportAsync(current);

        async Task StopAndReportAsync(TService service)
        {
            try
            {
                await stopAsync(service);
            }
            catch (Exception ex)
            {
                _reporter.Report($"{errorPrefix} 停止异常：{ex.Message}");
            }
        }
    }

    /// <summary>解析端口文本：Trim 后为有效端口（1~65535）返回 true 并输出端口号。</summary>
    protected static bool TryParsePort(string? text, out int port) =>
        int.TryParse((text ?? "").Trim(), out port) && port is >= 1 and <= 65535;

    /// <summary>端口文本规范化：Trim 并剥前导 + 号后为有效端口则采用规范值，否则回退指定默认值。</summary>
    public static string NormalizePortText(string? raw, string fallback)
    {
        string trimmed = (raw ?? "").Trim().TrimStart('+');
        return int.TryParse(trimmed, out int port) && port is >= 1 and <= 65535 ? port.ToString() : fallback;
    }

    /// <summary>捕获面板四区配置为通讯区定义快照（MQTT/OPC UA/EtherNet-IP/MCP 共用约定；须在 UI 线程调用）。</summary>
    public static CommPointAreas CapturePanelAreas(IPanelSnapshotProvider panel)
    {
        SettingsStore.PanelConfig p = panel.CaptureConfig();
        return new CommPointAreas(p.InputCount, p.OutputCount, p.IrCount, p.HrCount)
        {
            InputName = Notation.Input,
            OutputName = Notation.Output,
            IrName = Notation.InputRegister,
            HrName = Notation.HoldingRegister,
        };
    }
}
