using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// <see cref="LadderViewModel"/> 的梯级编辑部分：梯级表格重建、增删梯级、
/// 拖拽调序与元件跨格移动（含并联连线格平移），结构变更后统一重编号并刷新连线显示。
/// </summary>
public partial class LadderViewModel
{
    /// <summary>把当前选中集合的梯级模型加载进编辑表格。</summary>
    private void RebuildRungs()
    {
        Rungs.Clear();
        if (SelectedCollection is null)
        {
            return;
        }
        foreach (var rung in SelectedCollection.Model.Rungs)
        {
            Rungs.Add(new LadderRungViewModel(this, rung));
        }
        Renumber();
        RefreshWires();
        SelectedRung = Rungs.FirstOrDefault();
    }

    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void AddRung()
    {
        if (SelectedCollection is null)
        {
            _reporter.Report("请先新建或选中一个梯形图集合");
            return;
        }
        var rung = new LadderRungViewModel(this);
        SelectedCollection.Model.Rungs.Add(rung.Model);
        Rungs.Add(rung);
        SelectedRung = rung;
        Renumber();
        RefreshWires();
        RequestPersist();
    }

    /// <summary>拖拽过程中调序命令：只移动编辑表格与核心模型（序号保持不变），编号与落盘延迟到结束命令统一处理。</summary>
    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void MoveRung(RungMove move)
    {
        var (from, to) = move;
        if (from == to || from < 0 || to < 0 || from >= Rungs.Count || to >= Rungs.Count
            || SelectedCollection is null)
        {
            return;
        }
        var rung = Rungs[from];
        Rungs.Move(from, to);
        SelectedCollection.Model.Rungs.RemoveAt(from);
        SelectedCollection.Model.Rungs.Insert(to, rung.Model);
        SelectedRung = rung;
        RefreshWires();
    }

    /// <summary>拖拽结束命令：统一重排梯级编号并落盘。</summary>
    [RelayCommand]
    private void FinishRungReorder()
    {
        Renumber();
        RequestPersist();
    }

    /// <summary>拖拽移动元件：源格内容平移到空目标格（原格清空，不与已有元件交换），回写两行模型并标记未保存；
    /// 源为并联连线格时改走 <see cref="MoveWire"/>（连线格 Kind 为空，平移 Kind 无效）。
    /// 编辑过程不做连通性检查，违规路线由“启动/保存”前校验统一拦截。</summary>
    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void MoveCell(CellMove move)
    {
        var (src, dst) = move;
        if (src is null || dst is null || ReferenceEquals(src, dst)
            || src.IsOutput || dst.IsOutput || !dst.IsEmpty)
        {
            return;
        }
        if (src.IsWire)
        {
            MoveWire(src, dst);
            return;
        }
        dst.Kind = src.Kind;
        dst.Target = src.Target;
        dst.CmpOp = src.CmpOp;
        dst.CmpValue = src.CmpValue;
        dst.Operand = src.Operand;
        src.Kind = "";
        src.Target = "";
        src.Operand = "";
        src.CmpOp = "ge";
        src.CmpValue = 0;
        ApplyRung(src.Rung);
        ApplyRung(dst.Rung);
        RequestPersist();
    }

    /// <summary>拖拽移动并联连线格：把源列的连线形态平移到空目标格（源列清除）。
    /// 编辑过程不做连通性检查（竖链断开、落入断开区等由“启动/保存”前校验统一拦截）。</summary>
    private void MoveWire(LadderCellViewModel src, LadderCellViewModel dst)
    {
        WireKind kind = src.Rung.Model.Wires[src.Slot];
        src.Rung.Model.Wires[src.Slot] = WireKind.None;
        dst.Rung.Model.Wires[dst.Slot] = kind;
        ApplyRung(src.Rung);
        ApplyRung(dst.Rung);
        RefreshWires();
        RequestPersist();
    }

    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void DeleteRung()
    {
        if (SelectedRung is null || SelectedCollection is null)
        {
            _reporter.Report("请先选中要删除的梯级");
            return;
        }
        SelectedCollection.Model.Rungs.Remove(SelectedRung.Model);
        Rungs.Remove(SelectedRung);
        SelectedRung = Rungs.LastOrDefault();
        Renumber();
        RefreshWires();
        RequestPersist();
    }

    /// <summary>按模型重算全部连线格的显示角色（分支/接入/接入并向下），结构与连线变动后调用。</summary>
    private void RefreshWires()
    {
        for (int i = 0; i < Rungs.Count; i++)
        {
            LadderRungViewModel rung = Rungs[i];
            for (int s = 0; s < rung.Cells.Length; s++)
            {
                string role = LadderCellViewModel.RoleFromWire(rung.Model.Wires[s]);
                LadderCellViewModel cell = rung.Cells[s];
                if (cell.WireRole != role)
                {
                    cell.WireRole = role;
                }
            }
        }
    }

    private void Renumber()
    {
        for (int i = 0; i < Rungs.Count; i++)
        {
            Rungs[i].Number = i + 1;
        }
    }
}
