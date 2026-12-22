using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class LadderEngineTests
{
    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var start = DateTime.UtcNow;
        while ((DateTime.UtcNow - start).TotalMilliseconds < timeoutMs)
        {
            if (condition())
            {
                return;
            }
            await Task.Delay(20);
        }
        Assert.Fail("等待条件超时");
    }

    private static LadderRung Rung(params (ContactKind kind, TargetRef target)[] contacts)
    {
        var rung = new LadderRung();
        for (int i = 0; i < contacts.Length; i++)
        {
            rung.Contacts[i] = new LadderContact(contacts[i].kind, contacts[i].target);
        }
        return rung;
    }

    private static TargetRef Coil(int addr) => new(DataArea.Coil, addr);
    private static TargetRef Di(int addr) => new(DataArea.DiscreteInput, addr);

    /// <summary>镜像梯级：X00 → Y09。用 Y09 确定性等待引擎在某次扫描中观察到 X00 的新电平，
    /// 避免用固定延时赌扫描时序。</summary>
    private static LadderRung MirrorRung()
    {
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        return rung;
    }

    [Fact]
    public async Task SeriesContacts_EnergizeCoilOnlyWhenAllPass()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)), (ContactKind.Nc, Coil(1)));
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        engine.Start();
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        // 常闭被 Y01 阻断 → 输出断开
        store.WriteCoil(1, true);
        await WaitForAsync(() => !store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public async Task SetReset_LatchesAcrossScans()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var setRung = Rung((ContactKind.No, Di(0)));
        setRung.Output = new LadderCoil(CoilKind.Set, Coil(0));
        var rstRung = Rung((ContactKind.No, Di(1)));
        rstRung.Output = new LadderCoil(CoilKind.Reset, Coil(0));
        program.Rungs.AddRange([setRung, rstRung]);
        var engine = new LadderEngine(store, program);

        engine.Start();
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        // 置位条件消失后保持
        store.WriteDiscreteInput(0, false);
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.True(store.ReadCoils(0, 1)[0]);
        // 复位梯级生效
        store.WriteDiscreteInput(1, true);
        await WaitForAsync(() => !store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task DisabledRung_DoesNotExecute()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        rung.Enabled = false;
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        engine.Start();
        store.WriteDiscreteInput(0, true);
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.False(store.ReadCoils(0, 1)[0]);
        Assert.False(engine.IsLocked(DataArea.Coil, 0)); // 停用梯级不锁地址
        rung.Enabled = true;
        await WaitForAsync(() => engine.IsLocked(DataArea.Coil, 0));
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task ScanResult_ExposesPerSlotEnergization()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)), (ContactKind.No, Di(1)));
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        engine.Start();
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() =>
        {
            var results = engine.SnapshotResults();
            return results.Length == 1 && results[0].Length == 1
                && results[0][0].SlotLit[0] && !results[0][0].SlotLit[1];
        });
        Assert.False(engine.SnapshotResults()[0][0].OutputLit);
        await engine.StopAsync();
    }

    [Fact]
    public void LadderXml_RoundTrip_OmitsEmptySlots()
    {
        var program = new LadderProgram();
        var rung = Rung((ContactKind.Nc, Di(3))); // 槽 0；槽 3 再放一个，中间空槽不序列化
        rung.Contacts[3] = new LadderContact(ContactKind.No, Coil(7));
        rung.Output = new LadderCoil(CoilKind.Reset, Coil(0));
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        // 空槽不再写出 <Contact Type="" /> 占位；保存使用 X/Y 记法
        Assert.DoesNotContain("Type=\"\"", xml);
        Assert.Contains("Target=\"X03\"", xml);
        Assert.Contains("Target=\"Y07\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Single(parsed.Rungs);
        // 引擎中空槽直通，载入后触点按序紧凑排列，电路逻辑不变
        Assert.Equal(ContactKind.Nc, parsed.Rungs[0].Contacts[0]!.Value.Kind);
        Assert.Equal(ContactKind.No, parsed.Rungs[0].Contacts[1]!.Value.Kind);
        Assert.Null(parsed.Rungs[0].Contacts[2]);
        Assert.Equal(CoilKind.Reset, parsed.Rungs[0].Output!.Value.Kind);
    }

    [Fact]
    public void LadderXml_Parse_ToleratesLegacyEmptySlotPlaceholders()
    {
        // 旧版本文件以 <Contact Type="" /> 保留空槽占位，解析仍需按原槽位兼容
        string xml = """
            <LadderProgram Name="旧文件">
              <Rung>
                <Contact Type="no" Target="X00" />
                <Contact Type="" />
                <Contact Type="no" Target="X01" />
              </Rung>
            </LadderProgram>
            """;
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(ContactKind.No, parsed.Rungs[0].Contacts[0]!.Value.Kind);
        Assert.Null(parsed.Rungs[0].Contacts[1]);
        Assert.Equal(ContactKind.No, parsed.Rungs[0].Contacts[2]!.Value.Kind);
    }

    [Fact]
    public void LadderXml_RoundTrip_PreservesRungComment()
    {
        var program = new LadderProgram();
        var commented = Rung((ContactKind.No, Di(0)));
        commented.Comment = "照明灯控制";
        var blank = new LadderRung();
        program.Rungs.AddRange([commented, blank]);

        string xml = LadderXml.Save(program);
        // 有说明写出 Comment 属性；空说明省略属性
        Assert.Contains("Comment=\"照明灯控制\"", xml);
        Assert.DoesNotContain("Comment=\"\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal("照明灯控制", parsed.Rungs[0].Comment);
        Assert.Equal("", parsed.Rungs[1].Comment);
    }

    [Fact]
    public void LadderXml_ParsesPanelNotation()
    {
        Assert.True(LadderXml.TryParseTarget("x0", out var x) && x.Area == DataArea.DiscreteInput && x.Address == 0);
        Assert.True(LadderXml.TryParseTarget("Y05", out var y) && y.Area == DataArea.Coil && y.Address == 5);
        Assert.True(LadderXml.TryParseTarget("Y123", out var y2) && y2.Area == DataArea.Coil && y2.Address == 123);
        // 冒号记法已不再识别
        Assert.False(LadderXml.TryParseTarget("coil:9", out _));
        Assert.False(LadderXml.TryParseTarget("hr:0", out _));
        Assert.False(LadderXml.TryParseTarget("abc", out _));
        Assert.False(LadderXml.TryParseTarget("X", out _));
        Assert.False(LadderXml.TryParseTarget("Y12abc", out _));
        // HR 可解析但被位区校验拒绝
        Assert.False(LadderXml.TryValidateBitTarget("HR00", out _, out _));
        Assert.True(LadderXml.TryParseTarget("ir0", out var ir) && ir.Area == DataArea.InputRegister && ir.Address == 0);
        Assert.True(LadderXml.TryParseTarget("HR12", out var hr) && hr.Area == DataArea.HoldingRegister && hr.Address == 12);
        Assert.True(LadderXml.TryValidateWordTarget("HR00", out var hr0, out _) && hr0.Area == DataArea.HoldingRegister);
        Assert.Equal("X00", LadderXml.FormatBitAddress(Di(0)));
        Assert.Equal("Y05", LadderXml.FormatBitAddress(Coil(5)));
    }

    [Fact]
    public async Task CmpContact_GatesCoilByRegisterValue()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.Cmp, new TargetRef(DataArea.HoldingRegister, 0), CmpOp.Ge, 100);
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        engine.Start();
        store.WriteRegister(0, 50);
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.False(store.ReadCoils(0, 1)[0]);
        store.WriteRegister(0, 150);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        store.WriteRegister(0, 99);
        await WaitForAsync(() => !store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public void LadderXml_CmpRoundTrip()
    {
        var program = new LadderProgram();
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.Cmp, new TargetRef(DataArea.InputRegister, 100), CmpOp.Le, 500);
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"cmp\"", xml);
        Assert.Contains("Op=\"le\"", xml);
        Assert.Contains("Target=\"IR100\"", xml);
        Assert.Contains("Value=\"500\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        var contact = parsed.Rungs[0].Contacts[0]!.Value;
        Assert.Equal(ContactKind.Cmp, contact.Kind);
        Assert.Equal(CmpOp.Le, contact.Op);
        Assert.Equal(500, contact.CompareValue);
        Assert.Equal(DataArea.InputRegister, contact.Target!.Value.Area);
        Assert.Equal(100, contact.Target!.Value.Address);
    }

    [Fact]
    public void LadderXml_RejectsCmpWithWrongAreaOrOp()
    {
        // 比较元件用位区操作数 → 拒绝
        var (_, errors1) = LadderXml.Parse("""
        <LadderProgram><Rung><Contact Type="cmp" Target="X00" Op="ge" Value="1"/></Rung></LadderProgram>
        """);
        Assert.Contains(errors1, e => e.Contains("寄存器区"));
        // 非法运算符 → 拒绝
        var (_, errors2) = LadderXml.Parse("""
        <LadderProgram><Rung><Contact Type="cmp" Target="HR00" Op="~=" Value="1"/></Rung></LadderProgram>
        """);
        Assert.Contains(errors2, e => e.Contains("运算符"));
        // 常量越界 → 拒绝
        var (_, errors3) = LadderXml.Parse("""
        <LadderProgram><Rung><Contact Type="cmp" Target="HR00" Op="ge" Value="70000"/></Rung></LadderProgram>
        """);
        Assert.Contains(errors3, e => e.Contains("范围"));
    }

    [Fact]
    public async Task ArithCoil_AddsConstantOnlyWhilePowered()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Output = new LadderCoil(CoilKind.Add, new TargetRef(DataArea.HoldingRegister, 0), 5);
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        engine.Start();
        // 能流为假：不执行
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.Equal((ushort)0, store.ReadHoldingRegisters(0, 1)[0]);
        // 能流为真：每扫描周期累加
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadHoldingRegisters(0, 1)[0] >= 5);
        store.WriteDiscreteInput(0, false);
        await Task.Delay(LadderEngine.TickMs * 2);
        ushort frozen = store.ReadHoldingRegisters(0, 1)[0];
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.Equal(frozen, store.ReadHoldingRegisters(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task ArithCoil_RegisterOperandAndDivByZero()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var hr0 = new TargetRef(DataArea.HoldingRegister, 0);
        var hr1 = new TargetRef(DataArea.HoldingRegister, 1);
        var addRung = new LadderRung();
        addRung.Output = new LadderCoil(CoilKind.Add, hr0, 0, hr1); // 无条件梯级：HR00 += HR01
        var divRung = new LadderRung();
        divRung.Output = new LadderCoil(CoilKind.Div, hr1, 0); // HR01 ÷= 0 → 跳过
        program.Rungs.AddRange([addRung, divRung]);
        var engine = new LadderEngine(store, program);

        store.WriteRegister(1, 7);
        engine.Start();
        await WaitForAsync(() => store.ReadHoldingRegisters(0, 1)[0] >= 7);
        // HR01 ÷= 0 → 跳过，保持 7
        Assert.Equal((ushort)7, store.ReadHoldingRegisters(1, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task MovCoil_CopiesOperandOnlyWhilePowered()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        // X00 闭合时 IR00 = HR00（对应 MOV 元件 IN=HR00 / OUT=IR00）
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Output = new LadderCoil(CoilKind.Mov, new TargetRef(DataArea.InputRegister, 0), 0, new TargetRef(DataArea.HoldingRegister, 0));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        store.WriteRegister(0, 123);
        engine.Start();
        // 能流为假：不赋值
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.Equal((ushort)0, store.ReadInputRegisters(0, 1)[0]);
        // 能流为真：目标 = 源
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadInputRegisters(0, 1)[0] == 123);
        // 源变化即时跟随（非累加）
        store.WriteRegister(0, 456);
        await WaitForAsync(() => store.ReadInputRegisters(0, 1)[0] == 456);
        await engine.StopAsync();
    }

    [Fact]
    public void LadderXml_MovRoundTrip()
    {
        var program = new LadderProgram();
        var rung = new LadderRung();
        rung.Output = new LadderCoil(CoilKind.Mov, new TargetRef(DataArea.InputRegister, 0), 0, new TargetRef(DataArea.HoldingRegister, 0));
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"mov\"", xml);
        Assert.Contains("Target=\"IR00\"", xml);
        Assert.Contains("Operand=\"HR00\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(CoilKind.Mov, parsed.Rungs[0].Output!.Value.Kind);
        Assert.Equal(new TargetRef(DataArea.HoldingRegister, 0), parsed.Rungs[0].Output!.Value.RegisterOperand);

        // mov 目标必须是寄存器区
        var (_, bitErrors) = LadderXml.Parse("""
        <LadderProgram><Rung><Output Type="mov" Target="Y00" Operand="HR00"/></Rung></LadderProgram>
        """);
        Assert.Contains(bitErrors, e => e.Contains("寄存器区"));
    }

    [Fact]
    public async Task ArithCoil_SubUnderflow_WrapsTo16Bit()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        // 触点：X00 闭合 且 HR00 < 60000 时执行 HR00 -= 5；回绕到 65534 后条件不再成立，结果稳定可断言
        var hr0 = new TargetRef(DataArea.HoldingRegister, 0);
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.No, Di(0));
        rung.Contacts[1] = new LadderContact(ContactKind.Cmp, hr0, CmpOp.Lt, 60000);
        rung.Output = new LadderCoil(CoilKind.Sub, hr0, 5);
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        store.WriteRegister(0, 3);
        engine.Start();
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadHoldingRegisters(0, 1)[0] == 65534);
        await Task.Delay(LadderEngine.TickMs * 3);
        Assert.Equal((ushort)65534, store.ReadHoldingRegisters(0, 1)[0]); // 回绕后梯级自锁，不再继续减
        await engine.StopAsync();
    }

    [Fact]
    public async Task InvContact_InvertsRungPower()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Contacts[1] = new LadderContact(ContactKind.Inv, null);
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(5));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        engine.Start();
        // X00=0 → 常闭断 → 取反后导通
        await WaitForAsync(() => store.ReadCoils(5, 1)[0]);
        // X00=1 → 常开通 → 取反后断开
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => !store.ReadCoils(5, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task Engine_TracksScanTimingStats()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        program.Rungs.Add(MirrorRung());
        var engine = new LadderEngine(store, program);

        Assert.Equal(0, engine.ScanCount);
        engine.Start();
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(9, 1)[0]);
        Assert.True(engine.ScanCount >= 1);
        // 首轮扫描含数组分配，实测耗时应为正（恒真的 >= 0 断言无回归价值）
        Assert.True(engine.LastScanMs > 0);
        Assert.True(engine.AvgScanMs > 0);
        // 多跑几个周期，累计次数应增长
        int seen = engine.ScanCount;
        await Task.Delay(LadderEngine.TickMs * 3);
        Assert.True(engine.ScanCount > seen);
        await engine.StopAsync();
    }

    [Fact]
    public void LadderXml_InvContactRoundTrip()
    {
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Contacts[1] = new LadderContact(ContactKind.Inv, null);
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"inv\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(ContactKind.Inv, parsed.Rungs[0].Contacts[1]!.Value.Kind);
    }

    [Fact]
    public async Task OrContact_LogicalOrWithUpstreamPower()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Contacts[1] = new LadderContact(ContactKind.Or, Di(1));
        rung.Output = new LadderCoil(CoilKind.Coil, Coil(5));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        engine.Start();
        // X00=0 X01=0 → 或两侧均假 → 断开
        await Task.Delay(LadderEngine.TickMs * 3);
        Assert.False(store.ReadCoils(5, 1)[0]);
        // X01=1 → 或支路单独导通
        store.WriteDiscreteInput(1, true);
        await WaitForAsync(() => store.ReadCoils(5, 1)[0]);
        // X01 回 0 → 断开，确认此前确由或支路驱动
        store.WriteDiscreteInput(1, false);
        await WaitForAsync(() => !store.ReadCoils(5, 1)[0]);
        // X00=1 → 上游能流单独导通
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(5, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public void LadderXml_OrContactRoundTrip()
    {
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Contacts[1] = new LadderContact(ContactKind.Or, Di(1));
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"or\"", xml);
        Assert.Contains("Target=\"X01\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(ContactKind.Or, parsed.Rungs[0].Contacts[1]!.Value.Kind);
        Assert.Equal(Di(1), parsed.Rungs[0].Contacts[1]!.Value.Target);
    }

    [Fact]
    public void LadderXml_ArithRoundTripAndValidation()
    {
        var program = new LadderProgram();
        var rung = new LadderRung();
        rung.Output = new LadderCoil(CoilKind.Mod, new TargetRef(DataArea.HoldingRegister, 3), 10);
        var rung2 = new LadderRung();
        rung2.Output = new LadderCoil(CoilKind.Mul, new TargetRef(DataArea.InputRegister, 2), 0, new TargetRef(DataArea.HoldingRegister, 5));
        program.Rungs.AddRange([rung, rung2]);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"mod\"", xml);
        Assert.Contains("Target=\"HR03\"", xml);
        Assert.Contains("Operand=\"HR05\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(CoilKind.Mod, parsed.Rungs[0].Output!.Value.Kind);
        Assert.Equal(10, parsed.Rungs[0].Output!.Value.ConstOperand);
        Assert.Equal(CoilKind.Mul, parsed.Rungs[1].Output!.Value.Kind);
        Assert.Equal(new TargetRef(DataArea.HoldingRegister, 5), parsed.Rungs[1].Output!.Value.RegisterOperand);

        // 寄存器操作线圈目标必须是寄存器区
        var (_, bitErrors) = LadderXml.Parse("""
        <LadderProgram><Rung><Output Type="add" Target="X00" Value="1"/></Rung></LadderProgram>
        """);
        Assert.Contains(bitErrors, e => e.Contains("寄存器区"));
    }

    [Fact]
    public async Task RisingEdgeContact_FiresOncePerTransition()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var setRung = Rung((ContactKind.Re, Di(0)));
        setRung.Output = new LadderCoil(CoilKind.Set, Coil(0));
        var rstRung = Rung((ContactKind.No, Di(1)));
        rstRung.Output = new LadderCoil(CoilKind.Reset, Coil(0));
        program.Rungs.AddRange([setRung, rstRung, MirrorRung()]);
        var engine = new LadderEngine(store, program);

        engine.Start();
        // 等首个扫描完成（X00=false 基线已建立）再制造上升沿：
        // 若先写高电平，首扫描会直接以高电平建基线，不构成跳变
        await WaitForAsync(() => engine.SnapshotResults() is { Length: > 0 } r && r[0].Length == 3);
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        // 复位后 X00 仍为高电平 → 边沿不再触发
        store.WriteDiscreteInput(1, true);
        await WaitForAsync(() => !store.ReadCoils(0, 1)[0]);
        store.WriteDiscreteInput(1, false);
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.False(store.ReadCoils(0, 1)[0]);
        // 再次 0→1 跳变 → 重新触发（先确认扫描已观察到低电平，再拉高）
        store.WriteDiscreteInput(0, false);
        await WaitForAsync(() => !store.ReadCoils(9, 1)[0]);
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task FallingEdgeContact_FiresOnHighToLowOnly()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var setRung = Rung((ContactKind.Fe, Di(0)));
        setRung.Output = new LadderCoil(CoilKind.Set, Coil(0));
        var rstRung = Rung((ContactKind.No, Di(1)));
        rstRung.Output = new LadderCoil(CoilKind.Reset, Coil(0));
        program.Rungs.AddRange([setRung, rstRung]);
        var engine = new LadderEngine(store, program);

        // 启动时已为高电平：不构成下降沿
        store.WriteDiscreteInput(0, true);
        engine.Start();
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.False(store.ReadCoils(0, 1)[0]);
        // 1→0 跳变 → 触发
        store.WriteDiscreteInput(0, false);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        // 复位后 X00 保持低电平 → 不再触发
        store.WriteDiscreteInput(1, true);
        await WaitForAsync(() => !store.ReadCoils(0, 1)[0]);
        store.WriteDiscreteInput(1, false);
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.False(store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task RisingEdgeContact_WithoutTarget_FiresOnPowerFlowRising()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        // 上游能流 = X00（常开触点），边沿触点无地址：X00 使能流 0→1 时触发一个扫描周期
        var setRung = new LadderRung();
        setRung.Contacts[0] = new LadderContact(ContactKind.No, Di(0));
        setRung.Contacts[1] = new LadderContact(ContactKind.Re, null);
        setRung.Output = new LadderCoil(CoilKind.Set, Coil(0));
        var rstRung = Rung((ContactKind.No, Di(1)));
        rstRung.Output = new LadderCoil(CoilKind.Reset, Coil(0));
        program.Rungs.AddRange([setRung, rstRung, MirrorRung()]);
        var engine = new LadderEngine(store, program);

        engine.Start();
        await WaitForAsync(() => engine.SnapshotResults() is { Length: > 0 } r && r[0].Length == 3);
        store.WriteDiscreteInput(0, true); // 能流 0→1 上升沿 → 置位
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        // 能流保持为真（X00 仍为高）→ 不再触发
        store.WriteDiscreteInput(1, true);
        await WaitForAsync(() => !store.ReadCoils(0, 1)[0]);
        store.WriteDiscreteInput(1, false);
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.False(store.ReadCoils(0, 1)[0]);
        // 能流 1→0 后再次 0→1 → 重新触发
        store.WriteDiscreteInput(0, false);
        await WaitForAsync(() => !store.ReadCoils(9, 1)[0]);
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task FallingEdgeContact_WithoutTarget_FiresOnPowerFlowFalling()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var setRung = new LadderRung();
        setRung.Contacts[0] = new LadderContact(ContactKind.No, Di(0));
        setRung.Contacts[1] = new LadderContact(ContactKind.Fe, null);
        setRung.Output = new LadderCoil(CoilKind.Set, Coil(0));
        program.Rungs.AddRange([setRung, MirrorRung()]);
        var engine = new LadderEngine(store, program);

        // 启动时能流已为真：不构成下降沿
        store.WriteDiscreteInput(0, true);
        engine.Start();
        await WaitForAsync(() => store.ReadCoils(9, 1)[0]); // 确认扫描已观察到高电平
        Assert.False(store.ReadCoils(0, 1)[0]);
        // 能流 1→0 跳变 → 触发
        store.WriteDiscreteInput(0, false);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task RisingEdgeContact_HighAtStartup_NoSpuriousEdgeUntilNewTransition()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var setRung = Rung((ContactKind.Re, Di(0)));
        setRung.Output = new LadderCoil(CoilKind.Set, Coil(0));
        program.Rungs.AddRange([setRung, MirrorRung()]);
        var engine = new LadderEngine(store, program);

        // 启动时 X00 已为高电平：首周期只建立基线，不产生伪上升沿
        store.WriteDiscreteInput(0, true);
        engine.Start();
        await WaitForAsync(() => store.ReadCoils(9, 1)[0]); // 确认扫描已观察到高电平
        Assert.False(store.ReadCoils(0, 1)[0]);
        // 真实 0→1 跳变仍能触发
        store.WriteDiscreteInput(0, false);
        await WaitForAsync(() => !store.ReadCoils(9, 1)[0]);
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task EdgeContact_SignalChangesWhileRungDisabled_NoSpuriousEdgeOnReEnable()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var setRung = Rung((ContactKind.Re, Di(0)));
        setRung.Output = new LadderCoil(CoilKind.Set, Coil(0));
        setRung.Enabled = false;
        program.Rungs.AddRange([setRung, MirrorRung()]);
        var engine = new LadderEngine(store, program);

        engine.Start();
        // 停用期间发生 0→1 跳变：不可见，不应记为待触发边沿
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(9, 1)[0]); // 确认停用期间扫描观察到高电平
        setRung.Enabled = true;
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.False(store.ReadCoils(0, 1)[0]); // 再启用首周期只重建基线
        // 新的真实跳变正常触发
        store.WriteDiscreteInput(0, false);
        await WaitForAsync(() => !store.ReadCoils(9, 1)[0]);
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public void LadderXml_EdgeContactRoundTrip()
    {
        var program = new LadderProgram();
        var rung = Rung((ContactKind.Re, Di(1)));
        rung.Contacts[1] = new LadderContact(ContactKind.Fe, Coil(2));
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"re\"", xml);
        Assert.Contains("Type=\"fe\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(ContactKind.Re, parsed.Rungs[0].Contacts[0]!.Value.Kind);
        Assert.Equal(ContactKind.Fe, parsed.Rungs[0].Contacts[1]!.Value.Kind);
    }

    [Fact]
    public void LadderXml_EdgeContactWithoutTarget_RoundTrip()
    {
        var program = new LadderProgram();
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.Re, null);
        rung.Contacts[1] = new LadderContact(ContactKind.Fe, null);
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"re\"", xml);
        Assert.Contains("Type=\"fe\"", xml);
        Assert.DoesNotContain("Target=", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(ContactKind.Re, parsed.Rungs[0].Contacts[0]!.Value.Kind);
        Assert.Null(parsed.Rungs[0].Contacts[0]!.Value.Target);
        Assert.Equal(ContactKind.Fe, parsed.Rungs[0].Contacts[1]!.Value.Kind);
        Assert.Null(parsed.Rungs[0].Contacts[1]!.Value.Target);
    }

    [Fact]
    public void LadderXml_Save_UnknownContactKind_ThrowsInsteadOfSilentDowngrade()
    {
        var program = new LadderProgram();
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact((ContactKind)99, Di(0));
        program.Rungs.Add(rung);
        // 新增触点类型若漏配保存映射，应显式报错而非静默降级成 "no" 损坏工程文件
        Assert.Throws<InvalidOperationException>(() => LadderXml.Save(program));
    }

    [Fact]
    public void LadderXml_Save_UnknownCoilKind_ThrowsInsteadOfSilentDowngrade()
    {
        var program = new LadderProgram();
        var rung = new LadderRung();
        rung.Output = new LadderCoil((CoilKind)99, Coil(0));
        program.Rungs.Add(rung);
        // 与触点保存同理：未知线圈类型应显式报错而非静默降级成 "coil"
        Assert.Throws<InvalidOperationException>(() => LadderXml.Save(program));
    }

    [Fact]
    public void LadderXml_RejectsEdgeWithRegisterTarget()
    {
        var (_, errors) = LadderXml.Parse("""
        <LadderProgram><Rung><Contact Type="re" Target="HR00"/></Rung></LadderProgram>
        """);
        Assert.Contains(errors, e => e.Contains("位区"));
    }

    [Fact]
    public void LadderXml_RejectsNonBitTarget_WithTextError()
    {
        const string xml = """
        <LadderProgram><Rung><Contact Type="no" Target="HR00"/></Rung></LadderProgram>
        """;
        var (program, errors) = LadderXml.Parse(xml);
        Assert.Empty(program.Rungs);
        Assert.Single(errors);
        Assert.Contains("位区", errors[0]);
    }

    [Fact]
    public void LadderXml_RejectsInvalidAttributesAndXml_WithTextError()
    {
        // Enabled 非布尔 → 报错，梯级按默认启用载入
        var (p1, errors1) = LadderXml.Parse("""
        <LadderProgram><Rung Enabled="yes"><Contact Type="no" Target="X00"/></Rung></LadderProgram>
        """);
        Assert.Contains(errors1, e => e.Contains("Enabled 属性无效"));
        Assert.Single(p1.Rungs);
        Assert.True(p1.Rungs[0].Enabled);
        // 触点 Value 非整数 → 报错，该槽置空保留布局
        var (p2, errors2) = LadderXml.Parse("""
        <LadderProgram><Rung><Contact Type="cmp" Target="HR00" Op="ge" Value="abc"/></Rung></LadderProgram>
        """);
        Assert.Contains(errors2, e => e.Contains("Value 属性无效"));
        Assert.Single(p2.Rungs);
        Assert.Null(p2.Rungs[0].Contacts[0]);
        // 线圈 Value 非整数 → 报错，线圈跳过
        var (p3, errors3) = LadderXml.Parse("""
        <LadderProgram><Rung><Output Type="add" Target="HR00" Value="x1"/></Rung></LadderProgram>
        """);
        Assert.Contains(errors3, e => e.Contains("线圈 Value 属性无效"));
        Assert.Single(p3.Rungs);
        Assert.Null(p3.Rungs[0].Output);
        // 根元素不符 → 拒绝
        var (_, errors4) = LadderXml.Parse("<LadderCollections><LadderProgram/></LadderCollections>");
        Assert.Contains(errors4, e => e.Contains("根元素应为"));
        // 空文档 / 非法 XML → 报"XML 解析失败"，不抛异常
        var (_, errors5) = LadderXml.Parse("");
        Assert.Contains(errors5, e => e.Contains("XML 解析失败"));
        var (_, errors6) = LadderXml.Parse("<LadderProgram><Rung>");
        Assert.Contains(errors6, e => e.Contains("XML 解析失败"));
    }

    [Fact]
    public async Task MultiplePrograms_AllScannedAndLocked()
    {
        var store = new PlcDataStore();
        var p1 = new LadderProgram { Name = "集合一" };
        var r1 = Rung((ContactKind.No, Di(0)));
        r1.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        p1.Rungs.Add(r1);
        var p2 = new LadderProgram { Name = "集合二" };
        var r2 = Rung((ContactKind.No, Di(0)));
        r2.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        p2.Rungs.Add(r2);
        var engine = new LadderEngine(store, new[] { p1, p2 });

        Assert.False(engine.IsLocked(DataArea.Coil, 1));
        engine.Start();
        // 未运行时不锁定；运行后两个集合的输出地址都锁定
        await WaitForAsync(() => engine.IsLocked(DataArea.Coil, 0) && engine.IsLocked(DataArea.Coil, 1));
        store.WriteDiscreteInput(0, true);
        // 两个集合的梯级在同一扫描周期内都要生效
        await WaitForAsync(() => store.ReadCoils(0, 1)[0] && store.ReadCoils(1, 1)[0]);
        var results = engine.SnapshotResults();
        Assert.Equal(2, results.Length);
        Assert.True(results[0][0].OutputLit);
        Assert.True(results[1][0].OutputLit);
        await engine.StopAsync();
        Assert.Empty(engine.SnapshotResults());
    }
}
