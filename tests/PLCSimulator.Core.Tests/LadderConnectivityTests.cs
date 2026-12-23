using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;
using Xunit;

namespace PLCSimulator.Core.Tests;

/// <summary>连通性校验（启动/保存前统一执行，编辑过程不检查）的规则测试。</summary>
public class LadderConnectivityTests
{
    private static TargetRef Di(int addr) => new(DataArea.DiscreteInput, addr);
    private static TargetRef Coil(int addr) => new(DataArea.Coil, addr);

    /// <summary>给梯级补一个接收线圈（末端接收检查要求携带能流的梯级必须有输出）。</summary>
    private static LadderRung WithOutput(LadderRung rung)
    {
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        return rung;
    }

    private static LadderRung SinkRung(int col, WireKind kind)
    {
        var rung = new LadderRung();
        rung.Wires[col] = kind;
        return rung;
    }

    [Fact]
    public void PlainRungs_NoErrors()
    {
        var program = new LadderProgram { Name = "主程序" };
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.No, Di(0));
        program.Rungs.Add(WithOutput(rung)); // 触点 + 线圈接收
        program.Rungs.Add(new LadderRung()); // 全空梯级直通
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void ValidWireChain_NoErrors()
    {
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        var mid = SinkRung(1, WireKind.SinkThru);
        var low = SinkRung(1, WireKind.Sink);
        program.Rungs.AddRange([src, WithOutput(mid), WithOutput(low)]);
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void ContactsWithoutOutput_ReportsNoReceiver()
    {
        // 红框场景：梯级有触点但末端线圈槽为空——能流走不通
        var program = new LadderProgram { Name = "集合" };
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.No, Di(0));
        program.Rungs.Add(rung);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Single(errors);
        Assert.Contains("末端没有线圈接收", errors[0]);
    }

    [Fact]
    public void SinkMemberWithoutOutput_ReportsNoReceiver()
    {
        // 接入梯级从竖线取电但末端无线圈：同样走不通
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        program.Rungs.AddRange([src, SinkRung(1, WireKind.Sink)]);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("梯级2") && e.Contains("末端没有线圈接收"));
    }

    [Fact]
    public void DisabledRungWithoutOutput_NoError()
    {
        var program = new LadderProgram { Name = "集合" };
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.No, Di(0));
        rung.Enabled = false;
        program.Rungs.Add(rung);
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void BranchOnlyRungWithoutOutput_NoError()
    {
        // 仅承载竖线的梯级（触点/线圈全空的分支列）无自身能流去向，不受末端检查限制
        //（分支向下线头由下方接入梯级接收，竖链末端不悬空）
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        program.Rungs.AddRange([src, WithOutput(SinkRung(1, WireKind.Sink))]);
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void ContactLeftOfSink_ReportsDisconnectedZone()
    {
        // 接入列左侧断开区放元件：编辑不再拦截，校验报"连不通"
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[2] = WireKind.Branch;
        var rung = SinkRung(2, WireKind.Sink);
        rung.Contacts[0] = new LadderContact(ContactKind.No, Di(0));
        program.Rungs.AddRange([src, WithOutput(rung)]);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Single(errors);
        Assert.Contains("断开区", errors[0]);
        Assert.Contains("第 1 列", errors[0]);
        Assert.Contains("第 3 列", errors[0]);
    }

    [Fact]
    public void DisabledRung_SkipsDisconnectedZoneCheck()
    {
        // 停用梯级不参与扫描：断开区元件不阻断启动/保存
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[2] = WireKind.Branch;
        var rung = SinkRung(2, WireKind.Sink);
        rung.Contacts[0] = new LadderContact(ContactKind.No, Di(0));
        rung.Enabled = false;
        program.Rungs.AddRange([src, rung]);
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void BranchLeftOfSink_ReportsDisconnectedZone()
    {
        var program = new LadderProgram { Name = "集合" };
        var rung = SinkRung(3, WireKind.Sink);
        rung.Wires[1] = WireKind.Branch; // 断开区内的分支：永不得电
        program.Rungs.Add(rung);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("分支连线位于") && e.Contains("断开区"));
    }

    [Fact]
    public void ThruLeftOfSink_Allowed()
    {
        // 直通竖线独立于本梯级串联路径，落在接入列左侧合法（上方供电即可）
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[0] = WireKind.Branch;
        src.Wires[2] = WireKind.Branch;
        var rung = SinkRung(2, WireKind.Sink);
        rung.Wires[0] = WireKind.Thru;
        program.Rungs.AddRange([src, WithOutput(rung), WithOutput(SinkRung(0, WireKind.Sink))]);
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void ContactRightOfThru_ReportsDisconnectedZone()
    {
        // 直通列断开左右路径：其右侧元件与左母线不连通，永不得电
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[0] = WireKind.Branch;
        var rung = SinkRung(0, WireKind.Thru);
        rung.Contacts[1] = new LadderContact(ContactKind.No, Di(0));
        program.Rungs.AddRange([src, WithOutput(rung)]);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("直通连线右侧") && e.Contains("第 2 列"));
    }

    [Fact]
    public void ContactBetweenThruAndSink_ReportsDisconnectedZone()
    {
        // 直通列与下一接入列之间仍是断开区：其中的分支永不得电
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[0] = WireKind.Branch;
        src.Wires[3] = WireKind.Branch;
        var rung = SinkRung(0, WireKind.Thru);
        rung.Wires[3] = WireKind.Sink;
        rung.Wires[1] = WireKind.Branch; // 直通右侧、接入左侧：断开区
        program.Rungs.AddRange([src, WithOutput(rung)]);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("分支连线位于第 1 列直通连线右侧"));
    }

    [Fact]
    public void ContactRightOfSinkAfterThru_Allowed()
    {
        // 接入列从上方重新供电：直通右侧、接入右侧的元件合法
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[0] = WireKind.Branch;
        src.Wires[3] = WireKind.Branch;
        var rung = SinkRung(0, WireKind.Thru);
        rung.Wires[3] = WireKind.Sink;
        rung.Contacts[4] = new LadderContact(ContactKind.No, Di(0));
        program.Rungs.AddRange([src, WithOutput(rung), WithOutput(SinkRung(0, WireKind.Sink))]);
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void CoilRightOfThru_ReportsDisconnectedZone()
    {
        // 截图场景：接入列取电向右，但直通列断开左右路径，末端线圈永不得电，必须报出
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        src.Wires[3] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var mid = SinkRung(1, WireKind.Thru);
        mid.Wires[3] = WireKind.Thru; // 仅承载竖线的中间梯级
        var low = SinkRung(1, WireKind.Sink);
        low.Wires[3] = WireKind.Thru; // 直通列在第 4 列
        low.Output = new LadderCoil(CoilKind.Coil, Coil(1)); // 线圈在其右侧：走不通
        var end = WithOutput(SinkRung(3, WireKind.Sink)); // 第 4 列竖链在下方梯级落地接收
        program.Rungs.AddRange([src, mid, low, end]);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("梯级3") && e.Contains("末端线圈位于第 4 列直通连线右侧"));
    }

    [Fact]
    public void SinkPowerOverwrittenByNextSink_ReportsNoOutput()
    {
        // 截图场景：同一梯级第 2 列接入取电后中间无元件，能流被第 4 列接入覆盖，
        // 第 2 列竖链末端实际没有接输出点，必须报出
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        src.Wires[3] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var mid = SinkRung(1, WireKind.Thru);
        mid.Wires[3] = WireKind.Thru;
        var low = SinkRung(1, WireKind.Sink);
        low.Wires[3] = WireKind.Sink; // 第 2 列接入的能流在此被覆盖
        low.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.AddRange([src, mid, low]);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("梯级3") && e.Contains("第 2 列接入线的能流未接向末端线圈")
            && e.Contains("被第 4 列接入连线覆盖"));
    }

    [Fact]
    public void SinkPowerCutByThru_ReportsNoOutput()
    {
        // 接入列取电后先撞上直通列（左右断开）且中间无元件：该列能流末端没有接输出点
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        src.Wires[3] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var rung = SinkRung(1, WireKind.Sink);
        rung.Wires[3] = WireKind.Thru; // 第 4 列直通断开第 2 列接入的水平能流
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.AddRange([src, rung, WithOutput(SinkRung(3, WireKind.Sink))]); // 直通竖链在下方落地
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("梯级2") && e.Contains("第 2 列接入线的能流未接向末端线圈")
            && e.Contains("被第 4 列直通连线断开"));
    }

    [Fact]
    public void SinkDrivingContact_NoError()
    {
        // 接入列右侧有触点驱动：能流接向线圈，合法
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var rung = SinkRung(1, WireKind.Sink);
        rung.Contacts[2] = new LadderContact(ContactKind.No, Di(0));
        program.Rungs.AddRange([src, WithOutput(rung)]);
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void ContactBeforeCutSink_NotDriven_NoErrorOnContactButSinkChainDead()
    {
        // 截图场景：第 2 列接入 → 触点 X12 → 第 4 列接入覆盖——触点被驱动但其结果作废，
        // 第 2 列竖链未接向末端线圈且无分支落地，必须报出
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        src.Wires[3] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var rung = SinkRung(1, WireKind.Sink);
        rung.Wires[3] = WireKind.Sink;
        rung.Contacts[2] = new LadderContact(ContactKind.No, Di(2)); // X12：结果被第 4 列覆盖
        program.Rungs.AddRange([src, WithOutput(rung)]);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("梯级2") && e.Contains("第 2 列接入线的能流未接向末端线圈")
            && e.Contains("其间无分支向下取能"));
        Assert.Contains(errors, e => e.Contains("梯级2") && e.Contains("第 3 列元件的结果无法到达输出点")
            && e.Contains("被第 4 列接入连线覆盖"));
    }

    [Fact]
    public void ContactCutByThru_ReportsNoOutput()
    {
        // 元件串入的结果被右侧直通列切断，走不到末端线圈：必须报出
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.No, Di(0)); // 左母线侧可得电，但结果止于直通列
        rung.Wires[1] = WireKind.Thru;
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.AddRange([src, rung, WithOutput(SinkRung(1, WireKind.Sink))]); // 直通竖链下方落地
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("梯级2") && e.Contains("第 1 列元件的结果无法到达输出点")
            && e.Contains("被第 2 列直通连线切断"));
    }

    [Fact]
    public void OrRightOfThru_Allowed()
    {
        // 或/取反触点不依赖上游能流即可自行注能：不受直通右侧断开区限制（与引擎求值一致）
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[1] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var rung = SinkRung(1, WireKind.Thru);
        rung.Contacts[2] = new LadderContact(ContactKind.Or, Di(0));
        rung.Contacts[3] = new LadderContact(ContactKind.Inv, null);
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.AddRange([src, rung, WithOutput(SinkRung(1, WireKind.Sink))]);
        Assert.Empty(LadderConnectivity.Validate(program));
    }

    [Fact]
    public void DanglingChainEnd_ReportsNoReceiver()
    {
        // 竖链末端悬空：分支/直通/接入并向下的向下线头没有下一梯级同列接收连线，必须报出
        var program = new LadderProgram { Name = "集合" };
        var src = new LadderRung();
        src.Wires[0] = WireKind.Branch; // 末端分支：下方无任何连线
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var thru = SinkRung(3, WireKind.Thru); // 悬空直通（上方无供电，同时末端悬空）
        var sinkthru = SinkRung(3, WireKind.SinkThru); // 接入并向下的线头落在最后一行
        program.Rungs.AddRange([src, thru, sinkthru]);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("梯级1") && e.Contains("第 1 列连线向下悬空"));
        Assert.Contains(errors, e => e.Contains("梯级3") && e.Contains("第 4 列连线向下悬空"));
    }

    [Fact]
    public void ContactOnWireColumn_ReportsMustBeEmpty()
    {
        var program = new LadderProgram { Name = "集合" };
        var rung = SinkRung(1, WireKind.Sink);
        rung.Contacts[1] = new LadderContact(ContactKind.No, Di(0));
        program.Rungs.Add(rung);
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("必须为空槽"));
    }

    [Fact]
    public void ErrorText_IncludesProgramAndRungNumber()
    {
        var program = new LadderProgram { Name = "闪烁报警灯" };
        program.Rungs.Add(new LadderRung());
        program.Rungs.Add(SinkRung(1, WireKind.Sink)); // 第 2 梯级上方无供电
        List<string> errors = LadderConnectivity.Validate(program);
        Assert.Contains(errors, e => e.Contains("集合「闪烁报警灯」") && e.Contains("梯级2"));
    }
}
