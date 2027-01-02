namespace PLCSimulator.App.ViewModels;

/// <summary>确认对话框图标类型（VM 层定义，View 映射到 MessageBoxImage）。</summary>
public enum ConfirmKind { Question, Warning }

/// <summary>
/// 对话框服务：ViewModel 层访问系统/窗口对话框的唯一出口，实现位于 Views 层并经构造注入，
/// 使 VM 层保持零 WPF 依赖。消息文案、标题与文件筛选器一律由 VM 构造，View 只做展示与图标映射。
/// </summary>
public interface IDialogService
{
    /// <summary>是否/否确认框：返回 true 表示用户确认。</summary>
    bool Confirm(string message, string title, ConfirmKind kind);

    /// <summary>仅含"确定"按钮的提示框：kind 决定图标（Warning 警告，否则信息）。</summary>
    void Alert(string message, string title, ConfirmKind kind);

    /// <summary>单行文本输入对话框（如集合重命名）：返回确认后去除首尾空白的输入文本（取消返回 null）。</summary>
    string? Prompt(string title, string message, string initialValue);

    /// <summary>保存文件对话框：输入筛选器、默认文件名、初始目录（空串表示不指定），返回所选完整路径（取消返回 null）。</summary>
    string? PickSavePath(string filter, string fileName, string initialDir);

    /// <summary>打开文件对话框：输入筛选器、初始目录（空串表示不指定），返回所选完整路径（取消返回 null）。</summary>
    string? PickOpenPath(string filter, string initialDir);

    /// <summary>梯形图单元格编辑对话框：返回编辑结果（取消返回 null）。</summary>
    LadderCellEditModel? ShowLadderCellEdit(LadderCellEditModel current);

    /// <summary>面板寄存器编辑对话框（ushort 值重载）：返回新值与端口说明（取消返回 null）；canEditLabel 为 false 时端口说明输入锁定。</summary>
    (ushort Value, string Label)? ShowPointEdit(string tag, ushort currentValue, string currentLabel, bool canEditLabel);

    /// <summary>X/Y 点位编辑对话框（bool 通断值重载）：返回新通断值与端口说明（取消返回 null）；canEditLabel 为 false 时端口说明输入锁定。</summary>
    (bool Value, string Label)? ShowPointEdit(string tag, bool currentValue, string currentLabel, bool canEditLabel);

    /// <summary>配置窗口（模态）：主窗口视图模型作为其数据上下文（绑定 Tcp.*/Rtu.*/Mcp.* 等主 VM 路径，签名收紧保证编译期检查）。</summary>
    void ShowSettings(MainWindowViewModel viewModel);
}
