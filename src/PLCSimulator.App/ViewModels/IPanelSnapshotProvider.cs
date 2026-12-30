namespace PLCSimulator.App.ViewModels;

/// <summary>
/// 面板配置快照提供者（PanelViewModel 实现）：MCP 服务与工具层经此读取点位数量与端口说明，
/// 不依赖具体视图模型类型。集合在 UI 线程增删，跨线程调用方需自行切回 UI 线程读取。
/// </summary>
public interface IPanelSnapshotProvider
{
    /// <summary>捕获当前面板配置（点位数量与 X/Y 标签）。</summary>
    SettingsStore.PanelConfig CaptureConfig();
}
