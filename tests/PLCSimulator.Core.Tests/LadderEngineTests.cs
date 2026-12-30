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
        // X00 闭合时 HR01 = HR00（对应 MOV 元件 IN=HR00 / OUT=HR01）
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Output = new LadderCoil(CoilKind.Mov, new TargetRef(DataArea.HoldingRegister, 1), 0, new TargetRef(DataArea.HoldingRegister, 0));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        store.WriteRegister(0, 123);
        engine.Start();
        // 能流为假：不赋值
        await Task.Delay(LadderEngine.TickMs * 4);
        Assert.Equal((ushort)0, store.ReadHoldingRegisters(1, 1)[0]);
        // 能流为真：目标 = 源
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadHoldingRegisters(1, 1)[0] == 123);
        // 源变化即时跟随（非累加）
        store.WriteRegister(0, 456);
        await WaitForAsync(() => store.ReadHoldingRegisters(1, 1)[0] == 456);
        await engine.StopAsync();
    }

    [Fact]
    public void LadderXml_MovRoundTrip()
    {
        var program = new LadderProgram();
        var rung = new LadderRung();
        rung.Output = new LadderCoil(CoilKind.Mov, new TargetRef(DataArea.HoldingRegister, 1), 0, new TargetRef(DataArea.HoldingRegister, 0));
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"mov\"", xml);
        Assert.Contains("Target=\"HR01\"", xml);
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

        // mov 目标只能是保持寄存器区：IR 目标整梯级报错丢弃
        var (hrParsed, hrErrors) = LadderXml.Parse("""
        <LadderProgram><Rung><Output Type="mov" Target="IR00" Operand="HR00"/></Rung></LadderProgram>
        """);
        Assert.Contains(hrErrors, e => e.Contains("保持寄存器区"));
        Assert.Empty(hrParsed.Rungs);
    }

    [Fact]
    public async Task BitOpsCoils_AndOr_ExecuteWhenPowered()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var hr0 = new TargetRef(DataArea.HoldingRegister, 0);
        // X00 闭合 → HR00 &= 0x00FF；X01 闭合 → HR00 |= 0x1000（幂等，重复扫描结果稳定）
        var andRung = Rung((ContactKind.No, Di(0)));
        andRung.Output = new LadderCoil(CoilKind.And, hr0, 0x00FF);
        var orRung = Rung((ContactKind.No, Di(1)));
        orRung.Output = new LadderCoil(CoilKind.Or, hr0, 0x1000);
        program.Rungs.AddRange([andRung, orRung]);
        var engine = new LadderEngine(store, program);

        store.WriteRegister(0, 0xF0F0);
        engine.Start();
        await Task.Delay(LadderEngine.TickMs * 4); // 能流为假：不执行
        Assert.Equal((ushort)0xF0F0, store.ReadHoldingRegisters(0, 1)[0]);
        store.WriteDiscreteInput(0, true); // 0xF0F0 & 0x00FF = 0x00F0
        await WaitForAsync(() => store.ReadHoldingRegisters(0, 1)[0] == 0x00F0);
        store.WriteDiscreteInput(1, true); // 0x00F0 | 0x1000 = 0x10F0
        await WaitForAsync(() => store.ReadHoldingRegisters(0, 1)[0] == 0x10F0);
        await engine.StopAsync();
    }

    [Fact]
    public async Task BitOpsCoils_Xor_FireOncePerEdge()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var hr0 = new TargetRef(DataArea.HoldingRegister, 0);
        // 异或每周期重复执行会翻转，配上升沿触点仅脉冲一次，结果稳定可断言
        var xorRung = Rung((ContactKind.Re, Di(0)));
        xorRung.Output = new LadderCoil(CoilKind.Xor, hr0, 0x000F);
        program.Rungs.Add(xorRung);
        var engine = new LadderEngine(store, program);

        store.WriteRegister(0, 0x1234);
        engine.Start();
        // 先等基线建立（首次观察只记录不导通），期间值不变
        await WaitForAsync(() => engine.SnapshotResults() is [[_]]);
        await Task.Delay(LadderEngine.TickMs * 2);
        Assert.Equal((ushort)0x1234, store.ReadHoldingRegisters(0, 1)[0]);
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadHoldingRegisters(0, 1)[0] == 0x123B);
        await Task.Delay(LadderEngine.TickMs * 4); // 无新边沿：不再重复执行
        Assert.Equal((ushort)0x123B, store.ReadHoldingRegisters(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public void LadderXml_BitOpsCoilRoundTrip()
    {
        var program = new LadderProgram();
        var hr0 = new TargetRef(DataArea.HoldingRegister, 0);
        var hr1 = new TargetRef(DataArea.HoldingRegister, 1);
        var andRung = new LadderRung();
        andRung.Output = new LadderCoil(CoilKind.And, hr0, 0, hr1); // 寄存器操作数
        var orRung = new LadderRung();
        orRung.Output = new LadderCoil(CoilKind.Or, hr0, 0x0F0F); // 常量操作数
        var xorRung = new LadderRung();
        xorRung.Output = new LadderCoil(CoilKind.Xor, hr0, 0xFF00);
        program.Rungs.AddRange([andRung, orRung, xorRung]);

        string xml = LadderXml.Save(program);
        Assert.Contains("<Output Type=\"and\" Target=\"HR00\" Operand=\"HR01\" />", xml);
        Assert.Contains("<Output Type=\"or\" Target=\"HR00\" Value=\"3855\" />", xml);
        Assert.Contains("<Output Type=\"xor\" Target=\"HR00\" Value=\"65280\" />", xml);

        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(3, parsed.Rungs.Count);
        Assert.Equal(CoilKind.And, parsed.Rungs[0].Output!.Value.Kind);
        Assert.Equal(hr1, parsed.Rungs[0].Output!.Value.RegisterOperand);
        Assert.Equal(CoilKind.Or, parsed.Rungs[1].Output!.Value.Kind);
        Assert.Equal(0x0F0F, parsed.Rungs[1].Output!.Value.ConstOperand);
        Assert.Equal(CoilKind.Xor, parsed.Rungs[2].Output!.Value.Kind);
    }

    [Fact]
    public void LadderXml_BitOpsCoil_RejectsInvalidTargets()
    {
        // 位与目标只能是保持寄存器区
        var (p1, e1) = LadderXml.Parse("""
        <LadderProgram><Rung><Output Type="and" Target="IR00" Value="15"/></Rung></LadderProgram>
        """);
        Assert.Contains(e1, e => e.Contains("保持寄存器区"));
        Assert.Empty(p1.Rungs);
        // 位或目标为位区 → 拒绝
        var (p2, e2) = LadderXml.Parse("""
        <LadderProgram><Rung><Output Type="or" Target="Y00" Value="15"/></Rung></LadderProgram>
        """);
        Assert.Contains(e2, e => e.Contains("寄存器区"));
        Assert.Empty(p2.Rungs);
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
        rung2.Output = new LadderCoil(CoilKind.Mul, new TargetRef(DataArea.HoldingRegister, 2), 0, new TargetRef(DataArea.HoldingRegister, 5));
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
    public void LadderXml_BitCoilTargetMustBeCoilArea()
    {
        // 线圈/置位/复位输出只允许 Y 区地址：X 目标整梯级报错丢弃，Y 目标正常
        var (parsed, errors) = LadderXml.Parse("""
        <LadderProgram>
          <Rung><Contact Type="no" Target="X00"/><Output Type="coil" Target="X01"/></Rung>
          <Rung><Contact Type="no" Target="X00"/><Output Type="set" Target="X02"/></Rung>
          <Rung><Contact Type="no" Target="X00"/><Output Type="rst" Target="Y03"/></Rung>
        </LadderProgram>
        """);
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Contains("线圈区", e));
        Assert.Single(parsed.Rungs);
        Assert.Equal(CoilKind.Reset, parsed.Rungs[0].Output!.Value.Kind);
    }

    [Fact]
    public void LadderXml_BitCoilRejectsXVariable()
    {
        // 位线圈引用 X 类型变量同样拒绝（只接受 Y 类型变量）
        var (_, errors) = LadderXml.Parse("""
        <LadderProgram>
          <Variable Name="flag" Area="X" />
          <Rung><Contact Type="no" Target="X00"/><Output Type="coil" Target="$flag"/></Rung>
        </LadderProgram>
        """);
        Assert.Contains(errors, e => e.Contains("线圈区（Y）"));
    }

    [Fact]
    public async Task BitCoilWritingToDiscreteInput_FaultsRung()
    {
        // 引擎防御：绕过校验直接构造 X 目标的位线圈模型，扫描时抛异常自动停用该梯级
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Output = new LadderCoil(CoilKind.Coil, Di(1));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);
        bool faulted = false;
        engine.RungFaulted += (_, _, _) => faulted = true;

        store.WriteDiscreteInput(0, true);
        engine.Start();
        await WaitForAsync(() => faulted);
        Assert.False(program.Rungs[0].Enabled);
        await engine.StopAsync();
    }

    [Fact]
    public async Task WordCoilWritingToInputRegister_FaultsRung()
    {
        // 引擎防御：绕过校验直接构造 IR 目标的寄存器操作线圈模型，扫描时抛异常自动停用该梯级
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var rung = Rung((ContactKind.No, Di(0)));
        rung.Output = new LadderCoil(CoilKind.Add, new TargetRef(DataArea.InputRegister, 3), 1);
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);
        bool faulted = false;
        engine.RungFaulted += (_, _, _) => faulted = true;

        store.WriteDiscreteInput(0, true);
        engine.Start();
        await WaitForAsync(() => faulted);
        Assert.False(program.Rungs[0].Enabled);
        await engine.StopAsync();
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

    [Fact]
    public async Task Wire_MemberRungsShareSourcePowerFlow()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        // 源梯级：X00 → Y00，并在第 2 列取能流向下并联
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        // 两个接入梯级：能流从竖线注入，等效 X00 与各自触点串联（与逐行重复 X00 触点结果一致）
        var m1 = WireRung(1, WireKind.SinkThru);
        m1.Contacts[2] = new LadderContact(ContactKind.No, Di(1));
        m1.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        var m2 = WireRung(1, WireKind.Sink);
        m2.Contacts[2] = new LadderContact(ContactKind.No, Di(2));
        m2.Output = new LadderCoil(CoilKind.Coil, Coil(2));
        program.Rungs.AddRange([src, m1, m2]);
        var engine = new LadderEngine(store, program);

        Assert.Empty(engine.Start());
        // X00=0：成员梯级即使自身触点闭合也不得电
        store.WriteDiscreteInput(1, true);
        store.WriteDiscreteInput(2, true);
        await WaitForAsync(() => engine.ScanCount >= 3);
        Assert.False(store.ReadCoils(1, 1)[0]);
        Assert.False(store.ReadCoils(2, 1)[0]);
        // X00=1：竖线带电，两个并联支路同时导通
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(1, 1)[0] && store.ReadCoils(2, 1)[0]);
        // 断开一个支路触点：另一支路不受影响
        store.WriteDiscreteInput(1, false);
        await WaitForAsync(() => !store.ReadCoils(1, 1)[0]);
        Assert.True(store.ReadCoils(2, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public void Wire_MemberLeftOfWire_StartCancelsAsDisconnected()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[2] = WireKind.Branch;
        program.Rungs.Add(src);
        // 接入梯级连线槽左侧的触点（X03）落在断开区：编辑不再拦截，启动连通性校验取消启动
        var member = WireRung(2, WireKind.Sink);
        member.Contacts[0] = new LadderContact(ContactKind.No, Di(3));
        member.Contacts[3] = new LadderContact(ContactKind.No, Di(1));
        member.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.Add(member);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("断开区"));
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public async Task Wire_DisabledSource_LeavesMembersDead()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        src.Enabled = false;
        program.Rungs.Add(src);
        var member = WireRung(1, WireKind.Sink);
        member.Contacts[2] = new LadderContact(ContactKind.No, Di(1));
        member.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.Add(member);
        var engine = new LadderEngine(store, program);

        Assert.Empty(engine.Start()); // 停用是合法结构，不报错
        store.WriteDiscreteInput(0, true);
        store.WriteDiscreteInput(1, true);
        await WaitForAsync(() => engine.ScanCount >= 3);
        // 源梯级停用：竖线失电，成员梯级不得导通
        Assert.False(store.ReadCoils(1, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public void Wire_MemberWithoutWireAbove_StartCancelsAndReports()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var member = WireRung(1, WireKind.Sink);
        member.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.Add(member);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("上方没有供电连线"));
        Assert.False(engine.IsRunning); // 取消启动：不修改任何梯级状态
        Assert.True(member.Enabled);
        Assert.True(member.HasWire);
    }

    [Fact]
    public void Wire_BrokenChainByMiddleRung_StartCancelsAndReports()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        var plain = new LadderRung(); // 中间梯级无连线：竖线链在此断开
        var member = WireRung(1, WireKind.Sink);
        program.Rungs.AddRange([src, plain, member]);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("上方没有供电连线"));
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public void Wire_SinkEndsChain_BelowSinkInvalid()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        var sink = WireRung(1, WireKind.Sink);
        var dangling = WireRung(1, WireKind.Sink); // ┗ 无向下线头，链已终止
        program.Rungs.AddRange([src, sink, dangling]);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("上方没有供电连线"));
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public void LadderXml_LegacyWireSourceFormat_StillParses()
    {
        // 早期格式（WireSource 布尔属性）兼容载入：源→branch，成员→sinkthru
        var (parsed, errors) = LadderXml.Parse("""
        <LadderProgram>
          <Rung Wire="1" WireSource="true"><Contact Type="no" Target="X00"/></Rung>
          <Rung Wire="1"/>
        </LadderProgram>
        """);
        Assert.Empty(errors);
        Assert.Equal(WireKind.Branch, parsed.Rungs[0].Wires[1]);
        Assert.Equal(WireKind.SinkThru, parsed.Rungs[1].Wires[1]);
    }

    [Fact]
    public void LadderXml_LegacyCompactWiring_ContactsRepositionedAroundWire()
    {
        // 旧紧凑布局（无空槽占位）+ 连线：接入型触点重排到连线槽右侧，避免撞上连线槽或落入断开区
        var (parsed, errors) = LadderXml.Parse("""
        <LadderProgram>
          <Rung Wire="1" WireKind="sinkthru"><Contact Type="nc" Target="X01"/><Contact Type="cmp" Target="HR00" Op="lt" Value="500"/></Rung>
          <Rung Wire="1" WireKind="branch"><Contact Type="no" Target="X00"/><Contact Type="no" Target="X02"/></Rung>
        </LadderProgram>
        """);
        Assert.Empty(errors);
        var sink = parsed.Rungs[0];
        Assert.Null(sink.Contacts[0]);
        Assert.Null(sink.Contacts[1]);
        Assert.Equal(ContactKind.Nc, sink.Contacts[2]!.Value.Kind);
        Assert.Equal(ContactKind.Cmp, sink.Contacts[3]!.Value.Kind);
        var branch = parsed.Rungs[1];
        Assert.Equal(ContactKind.No, branch.Contacts[0]!.Value.Kind);
        Assert.Null(branch.Contacts[1]); // 跳过连线槽
        Assert.Equal(ContactKind.No, branch.Contacts[2]!.Value.Kind);
    }

    [Fact]
    public void LadderXml_WireRoundTrip_PreservesSlotPositions()
    {
        // 带连线的梯级保存时写空槽占位保留列位，载入后触点仍在原列
        var program = new LadderProgram();
        var member = WireRung(1, WireKind.SinkThru);
        member.Contacts[2] = new LadderContact(ContactKind.Nc, Di(1));
        member.Contacts[3] = new LadderContact(ContactKind.Cmp, new TargetRef(DataArea.HoldingRegister, 0), CmpOp.Lt, 500);
        program.Rungs.Add(member);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(WireKind.SinkThru, parsed.Rungs[0].Wires[1]);
        Assert.Null(parsed.Rungs[0].Contacts[0]);
        Assert.Null(parsed.Rungs[0].Contacts[1]);
        Assert.Equal(ContactKind.Nc, parsed.Rungs[0].Contacts[2]!.Value.Kind);
        Assert.Equal(ContactKind.Cmp, parsed.Rungs[0].Contacts[3]!.Value.Kind);
    }

    [Fact]
    public void LadderXml_WireRoundTrip()
    {
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        var member = WireRung(1, WireKind.Sink);
        var both = WireRung(3, WireKind.SinkThru);
        program.Rungs.AddRange([src, member, both]);

        string xml = LadderXml.Save(program);
        Assert.Contains("<Wire Col=\"1\" Kind=\"branch\"", xml);
        Assert.Contains("<Wire Col=\"1\" Kind=\"sink\"", xml);
        Assert.Contains("<Wire Col=\"3\" Kind=\"sinkthru\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(WireKind.Branch, parsed.Rungs[0].Wires[1]);
        Assert.Equal(WireKind.Sink, parsed.Rungs[1].Wires[1]);
        Assert.Equal(WireKind.SinkThru, parsed.Rungs[2].Wires[3]);
    }

    [Fact]
    public void LadderXml_WireValidation_RejectsBadColumnAndContactConflict()
    {
        // 列序号越界 → 报错并忽略连线
        var (p1, errors1) = LadderXml.Parse("""
        <LadderProgram><Rung Wire="9"><Contact Type="no" Target="X00"/></Rung></LadderProgram>
        """);
        Assert.Contains(errors1, e => e.Contains("Wire 属性无效"));
        Assert.False(p1.Rungs[0].HasWire);
        // 新 <Wire> 子元素格式按列位直读：连线列上仍写了触点 → 互斥报错；
        // 旧 Wire 属性格式的紧凑布局会先自动重排避让（残留占位也剥离后重排，见重排用例）
        var (p2, errors2) = LadderXml.Parse("""
        <LadderProgram><Rung><Wire Col="0" Kind="sink"/><Contact Type="no" Target="X00"/><Contact Type=""/></Rung></LadderProgram>
        """);
        Assert.Contains(errors2, e => e.Contains("互斥"));
        Assert.Empty(p2.Rungs);
    }

    [Fact]
    public void LadderXml_MultiWireRoundTrip()
    {
        // 同一梯级多列连线（接入 + 分支并存）：<Wire> 子元素逐个写出并往返一致
        var program = new LadderProgram();
        var rung = WireRung(1, WireKind.Sink);
        rung.Wires[3] = WireKind.Branch;
        rung.Contacts[2] = new LadderContact(ContactKind.No, Di(1));
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("<Wire Col=\"1\" Kind=\"sink\"", xml);
        Assert.Contains("<Wire Col=\"3\" Kind=\"branch\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(WireKind.Sink, parsed.Rungs[0].Wires[1]);
        Assert.Equal(WireKind.Branch, parsed.Rungs[0].Wires[3]);
        Assert.Equal(ContactKind.No, parsed.Rungs[0].Contacts[2]!.Value.Kind);
    }

    [Fact]
    public async Task Wire_MultiColumns_SinkAndBranchOnSameRung()
    {
        // 红框场景：梯级 #2 第 2 列「接入」，穿过自身触点后在第 4 列再「分支」向下给梯级 #3
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(3));
        var mid = WireRung(1, WireKind.Sink);
        mid.Wires[3] = WireKind.Branch;
        mid.Contacts[2] = new LadderContact(ContactKind.No, Di(1));
        mid.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        var low = WireRung(3, WireKind.Sink);
        low.Contacts[4] = new LadderContact(ContactKind.No, Di(2));
        low.Output = new LadderCoil(CoilKind.Coil, Coil(2));
        program.Rungs.AddRange([src, mid, low]);
        var engine = new LadderEngine(store, program);

        Assert.Empty(engine.Start());
        // X00=1、X02=1，但 X01=0：中间梯级串联路径断开，第 4 列分支无电，#3 不得电
        store.WriteDiscreteInput(0, true);
        store.WriteDiscreteInput(2, true);
        await WaitForAsync(() => engine.ScanCount >= 3);
        Assert.False(store.ReadCoils(0, 1)[0]);
        Assert.False(store.ReadCoils(2, 1)[0]);
        // X01=1：#2 导通，分支携带 X01 之后的能流使 #3 也导通
        store.WriteDiscreteInput(1, true);
        await WaitForAsync(() => store.ReadCoils(2, 1)[0]);
        Assert.True(store.ReadCoils(0, 1)[0]);
        // X00=0：整条竖链失电
        store.WriteDiscreteInput(0, false);
        await WaitForAsync(() => !store.ReadCoils(2, 1)[0] && !store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public void Wire_InvalidColumn_StartCancelsAndReportsCascade()
    {
        // 梯级某列连线无效（分支列撞上触点）：取消启动并报错，其向下供电视为终止，下方同列接入随之悬挂一并报出
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        var bad = WireRung(1, WireKind.Sink);
        bad.Wires[3] = WireKind.Branch;
        bad.Contacts[3] = new LadderContact(ContactKind.No, Di(1));
        var below = WireRung(3, WireKind.Sink);
        program.Rungs.AddRange([src, bad, below]);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("必须为空槽"));
        Assert.Contains(errors, e => e.Contains("上方没有供电连线"));
        Assert.False(engine.IsRunning);
        Assert.True(bad.Enabled); // 取消启动不修改梯级状态
        Assert.True(bad.HasWire);
    }

    [Fact]
    public void Wire_InvalidRung_ClearsChain_LowerSameColumnMemberReported()
    {
        // 梯级因某列连线违规被判定无效时，其本身合法列的向下供电链也必须视为终止：
        // 下方同列接入梯级不得凭残留链通过校验（否则启动后静默失电且无错误提示）
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        var mid = WireRung(1, WireKind.Sink); // 第 2 列接入本身合法（上方分支供电）
        mid.Wires[3] = WireKind.Sink; // 第 4 列违规（上方无连线）→ 本梯级向下供电终止
        var low = WireRung(1, WireKind.Sink); // 第 2 列接入随之悬挂，必须一并报出
        program.Rungs.AddRange([src, mid, low]);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Equal(2, errors.Count(e => e.Contains("上方没有供电连线")));
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public async Task Wire_Thru_PassesChainDown()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9)); // 携带能流的梯级须有末端接收
        // 中间梯级第 2 列为纯竖线「直通」：仅承载竖线向下延续，本格不放置元件与线圈
        var mid = WireRung(1, WireKind.Thru);
        var low = WireRung(1, WireKind.Sink);
        low.Contacts[2] = new LadderContact(ContactKind.No, Di(3));
        low.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.AddRange([src, mid, low]);
        var engine = new LadderEngine(store, program);

        Assert.Empty(engine.Start());
        store.WriteDiscreteInput(3, true);
        // X00=1：竖线「直通」穿过中间梯级，为其下方接入梯级供电
        store.WriteDiscreteInput(0, true);
        await WaitForAsync(() => store.ReadCoils(1, 1)[0]);
        // X00=0：线圈由 true 落回 false 只可能来自引擎观察到新电平后的扫描，无需固定延时赌时序
        store.WriteDiscreteInput(0, false);
        await WaitForAsync(() => !store.ReadCoils(1, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public async Task Wire_ThruRightOrContact_CanEnergizeCoil()
    {
        // 直通右侧的逻辑或触点不依赖上游能流即可自行注能：校验放行，线圈可经或位得电
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var mid = WireRung(1, WireKind.Thru);
        mid.Contacts[2] = new LadderContact(ContactKind.Or, Di(1));
        mid.Output = new LadderCoil(CoilKind.Coil, Coil(0));
        var low = WireRung(1, WireKind.Sink);
        low.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.AddRange([src, mid, low]);
        var engine = new LadderEngine(store, program);

        Assert.Empty(engine.Start());
        store.WriteDiscreteInput(1, true); // X01=1：或位注能，左侧路径虽被直通断开，线圈仍得电
        await WaitForAsync(() => store.ReadCoils(0, 1)[0]);
        await engine.StopAsync();
    }

    [Fact]
    public void Wire_ThruBreaksSeriesPath_CoilRightOfThru_StartCancelsAndReports()
    {
        // 直通列断开左右路径：末端线圈位于其右侧永不得电，启动校验报断开区并取消
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var mid = WireRung(1, WireKind.Thru);
        mid.Output = new LadderCoil(CoilKind.Coil, Coil(0)); // 线圈在直通列右侧：走不通
        program.Rungs.AddRange([src, mid]);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("末端线圈位于第 2 列直通连线右侧"));
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public void Wire_SinkOverwrittenByNextSink_StartCancelsAndReports()
    {
        // 截图场景：#3 梯级第 2 列接入的能流未驱动任何元件、被第 4 列接入覆盖，
        // 竖链末端没有接输出点，启动校验必须报出并取消
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[1] = WireKind.Branch;
        src.Wires[3] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var mid = WireRung(1, WireKind.Thru);
        mid.Wires[3] = WireKind.Thru;
        var low = WireRung(1, WireKind.Sink);
        low.Wires[3] = WireKind.Sink;
        low.Output = new LadderCoil(CoilKind.Coil, Coil(1));
        program.Rungs.AddRange([src, mid, low]);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("梯级3") && e.Contains("末端没有接输出点"));
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public void Wire_DanglingChainEnd_StartCancelsAndReports()
    {
        // 截图场景：分支→直通→直通 竖链末端没有接入梯级接收，启动校验报向下悬空并取消启动
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var src = Rung((ContactKind.No, Di(0)));
        src.Wires[3] = WireKind.Branch;
        src.Output = new LadderCoil(CoilKind.Coil, Coil(9));
        var mid = WireRung(3, WireKind.Thru);
        var low = WireRung(3, WireKind.Thru); // 竖链底端：下方无接收梯级
        program.Rungs.AddRange([src, mid, low]);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("梯级3") && e.Contains("向下悬空"));
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public void Wire_ThruWithoutSourceAbove_StartCancelsAndReports()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram();
        var thru = WireRung(2, WireKind.Thru);
        program.Rungs.Add(thru);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();
        Assert.Contains(errors, e => e.Contains("上方没有供电连线"));
        Assert.False(engine.IsRunning);
        Assert.True(thru.Enabled);
        Assert.True(thru.HasWire);
    }

    [Fact]
    public void LadderXml_WireThruRoundTrip()
    {
        var program = new LadderProgram();
        var rung = WireRung(1, WireKind.Thru);
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        Assert.Contains("<Wire Col=\"1\" Kind=\"thru\"", xml);
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(WireKind.Thru, parsed.Rungs[0].Wires[1]);
    }

    [Fact]
    public void LadderXml_WireKindNone_SilentlyIgnoredAsNoWire()
    {
        // "none" 是 TryParseWire 的合法输入，语义即无连线：等同未声明，不报"元素无效"
        var (parsed, errors) = LadderXml.Parse("""
        <LadderProgram>
          <Rung><Wire Col="1" Kind="none"/><Contact Type="no" Target="X00"/></Rung>
        </LadderProgram>
        """);
        Assert.Empty(errors);
        Assert.False(parsed.Rungs[0].HasWire);
        Assert.Equal(ContactKind.No, parsed.Rungs[0].Contacts[0]!.Value.Kind);
    }

    [Fact]
    public void LadderXml_LegacyWireAttr_WithStrayPlaceholder_StillRepositions()
    {
        // 旧 Wire 属性格式从不写空槽占位：残留占位视为手写内容，剥离后仍按紧凑重排，
        // 不因占位触发按列位直读而使触点撞上连线列被整梯级丢弃
        var (parsed, errors) = LadderXml.Parse("""
        <LadderProgram>
          <Rung Wire="1" WireKind="sink"><Contact Type="no" Target="X00"/><Contact Type="no" Target="X01"/><Contact Type=""/></Rung>
        </LadderProgram>
        """);
        Assert.Empty(errors);
        var rung = parsed.Rungs[0];
        Assert.Equal(WireKind.Sink, rung.Wires[1]);
        Assert.Null(rung.Contacts[0]);
        Assert.Null(rung.Contacts[1]); // 接入列左侧起排：跳过连线列
        Assert.Equal(ContactKind.No, rung.Contacts[2]!.Value.Kind);
        Assert.Equal(ContactKind.No, rung.Contacts[3]!.Value.Kind);
    }

    [Fact]
    public void LadderXml_LegacyWireAttr_ThruRightmost_ReportsMigrationHint()
    {
        // 旧紧凑布局最右连线为直通：触点无论排在直通左（结果被切断）还是右（无从取电）都落入新语义断开区，
        // 重排无法保证合法，给出明确迁移提示
        var (parsed, errors) = LadderXml.Parse("""
        <LadderProgram>
          <Rung Wire="1" WireKind="thru"><Contact Type="no" Target="X00"/><Contact Type="no" Target="X01"/></Rung>
        </LadderProgram>
        """);
        Assert.Contains(errors, e => e.Contains("最右连线为直通连线"));
    }

    [Fact]
    public void LadderXml_NewFormatWire_PlaceholdersKeepColumnPositions()
    {
        // 新 <Wire> 子元素格式的占位是真实的列位表达：按列位直读，不重排
        var (parsed, errors) = LadderXml.Parse("""
        <LadderProgram>
          <Rung><Wire Col="1" Kind="sink"/><Contact Type=""/><Contact Type=""/><Contact Type="no" Target="X00"/></Rung>
        </LadderProgram>
        """);
        Assert.Empty(errors);
        var rung = parsed.Rungs[0];
        Assert.Equal(WireKind.Sink, rung.Wires[1]);
        Assert.Null(rung.Contacts[0]);
        Assert.Null(rung.Contacts[1]);
        Assert.Equal(ContactKind.No, rung.Contacts[2]!.Value.Kind);
    }

    /// <summary>创建带单列并联连线的梯级（其余触点/线圈由调用方按需设置）。</summary>
    static LadderRung WireRung(int col, WireKind kind)
    {
        var rung = new LadderRung();
        rung.Wires[col] = kind;
        return rung;
    }
}
