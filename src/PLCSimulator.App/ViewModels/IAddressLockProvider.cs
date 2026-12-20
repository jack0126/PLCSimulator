using PLCSimulator.Core.Data;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// 地址锁定查询：梯形图引擎运行期间被梯级驱动的地址视为锁定，手动编辑应提示并忽略。
/// 实现为主窗口视图模型（转发 <see cref="PLCSimulator.Core.Ladder.LadderEngine.IsLocked"/>），
/// 替代原先各处注入的 <c>Func&lt;DataArea, int, bool&gt;</c> 查询委托。
/// </summary>
public interface IAddressLockProvider
{
    /// <summary>指定数据区地址当前是否被梯形图驱动锁定。</summary>
    bool IsLocked(DataArea area, int index);
}
