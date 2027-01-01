namespace PLCSimulator.Core.Scripting;

/// <summary>一个 Lua 脚本：名称 + 源码 + 启用标记。脚本列表增删仅在引擎停止时编辑（UI 层锁定）；
/// 启用标记运行期可切换（volatile 跨线程可见），由脚本执行线程与写入者线程的事件处理直接读取。</summary>
public sealed class LuaScript
{
    /// <summary>脚本名（日志与故障提示用）。</summary>
    public string Name { get; set; } = "";

    /// <summary>Lua 源码。</summary>
    public string Code { get; set; } = "";

    private volatile bool _enabled = true;

    /// <summary>是否参与执行；运行期脚本故障时引擎自动置 false。
    /// UI 线程写、写入者线程读（端口事件按此过滤订阅），volatile 保证跨线程可见。</summary>
    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }
}
