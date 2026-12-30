namespace PLCSimulator.Core.Communication;

/// <summary>
/// <see cref="ICommChannel"/> 实现的生命周期公共护栏：统一"重复启动"守卫与
/// 停止时后台循环的收尾等待，各通道只保留协议特有的资源开合逻辑。
/// </summary>
internal static class ChannelLifecycle
{
    /// <summary>启动守卫：通道已在运行时抛 <see cref="InvalidOperationException"/>（消息含通道名）。</summary>
    public static void ThrowIfRunning(bool isRunning, string channelName)
    {
        if (isRunning)
        {
            throw new InvalidOperationException($"{channelName} 已在运行");
        }
    }

    /// <summary>等待后台循环退出（可为 null）；<see cref="OperationCanceledException"/> 视为正常停止。
    /// 契约：调用方循环任务须自行吞掉循环体内的运行异常（非取消异常将向上抛出并中断停止流程后续清理）。</summary>
    public static async Task AwaitLoopAsync(Task? loop)
    {
        if (loop is null)
        {
            return;
        }
        try
        {
            await loop;
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
    }

    /// <summary>等待后台循环退出（可为 null）并忽略一切异常（取消/套接字关闭等停止竞态统一静默），
    /// 供历史上采用 catch-all 收尾的通道保持原防御语义。</summary>
    public static async Task AwaitLoopQuietlyAsync(Task? loop)
    {
        if (loop is null)
        {
            return;
        }
        try
        {
            await loop;
        }
        catch
        {
            // 停止竞态（取消/套接字关闭）统一忽略
        }
    }
}
