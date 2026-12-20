namespace PLCSimulator.App.ViewModels;

/// <summary>
/// 状态提示服务：子视图模型向上汇报操作提示（状态栏文案）的唯一出口，
/// 实现为主窗口视图模型（写入 HintText），替代原先各处注入的 <c>Action&lt;string&gt;</c> 回调。
/// </summary>
public interface IStatusReporter
{
    /// <summary>汇报一条状态栏提示。</summary>
    void Report(string message);
}
