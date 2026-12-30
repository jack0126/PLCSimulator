namespace PLCSimulator.App.ViewModels;

/// <summary>梯级拖拽调序命令参数（From→To 均为当前集合内索引）。</summary>
public sealed record RungMove(int From, int To);

/// <summary>元件拖拽移动命令参数：源格内容平移到目标格（目标格必须为空，不交换）。</summary>
public sealed record CellMove(LadderCellViewModel Source, LadderCellViewModel Target);
