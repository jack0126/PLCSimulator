using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;
using Xunit;

namespace PLCSimulator.Core.Tests;

/// <summary>自定义变量：名称校验、启动时 0xF000 起地址分配、$引用运行取值与 XML 持久化往返。</summary>
public class LadderVariableTests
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

    [Theory]
    [InlineData("$a", true)]
    [InlineData("$Var1", true)]
    [InlineData("$ABC", true)]
    [InlineData("$a1b2", true)]
    [InlineData("a", false)]        // 缺 $
    [InlineData("$", false)]        // $ 后为空
    [InlineData("$1st", false)]     // $ 后须以字母开头
    [InlineData("$a b", false)]     // 空格
    [InlineData("$a-b", false)]     // 连字符
    [InlineData("$a_b", false)]     // 下划线
    [InlineData("$变量", false)]    // 非字母数字
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryNormalize_ValidatesDollarPrefixedReference(string? text, bool expected)
    {
        Assert.Equal(expected, LadderVariableName.TryNormalize(text, out string name));
        if (expected)
        {
            Assert.Equal(text, name);
        }
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("Var1", "Var1")]
    [InlineData("$lamp", "lamp")]   // 容忍误输入的 $ 前缀（旧文件兼容）
    [InlineData(" a1b2 ", "a1b2")]
    [InlineData("1st", "")]         // 须以字母开头
    [InlineData("a b", "")]
    [InlineData("a-b", "")]
    [InlineData("变量", "")]
    [InlineData("", "")]
    [InlineData("$", "")]
    [InlineData(null, "")]
    public void TryNormalizeDeclaration_ValidatesBareName(string? text, string expected)
    {
        Assert.Equal(expected.Length > 0, LadderVariableName.TryNormalizeDeclaration(text, out string name));
        Assert.Equal(expected, name);
    }

    [Fact]
    public void Start_AllocatesAddressesFromF000PerAreaAcrossPrograms()
    {
        var store = new PlcDataStore();
        var p1 = new LadderProgram { Name = "A" };
        p1.Variables.Add(new LadderVariable { Name = "a", Area = LadderVarArea.X });
        p1.Variables.Add(new LadderVariable { Name = "b", Area = LadderVarArea.Y });
        p1.Variables.Add(new LadderVariable { Name = "c", Area = LadderVarArea.IR });
        p1.Variables.Add(new LadderVariable { Name = "d", Area = LadderVarArea.HR });
        var p2 = new LadderProgram { Name = "B" };
        p2.Variables.Add(new LadderVariable { Name = "e", Area = LadderVarArea.X });
        p2.Variables.Add(new LadderVariable { Name = "f", Area = LadderVarArea.Y });
        var engine = new LadderEngine(store, new[] { p1, p2 });

        List<string> errors = engine.Start();

        Assert.Empty(errors);
        Assert.Equal(0xF000, p1.Variables[0].Address);
        Assert.Equal(0xF000, p1.Variables[1].Address);
        Assert.Equal(0xF000, p1.Variables[2].Address);
        Assert.Equal(0xF000, p1.Variables[3].Address);
        // 跨集合按区全局顺序分配：同区在上一集合之后继续编号
        Assert.Equal(0xF001, p2.Variables[0].Address);
        Assert.Equal(0xF001, p2.Variables[1].Address);
        Assert.Equal(p1.Variables[0].Address, p2.Variables[0].Address - 1);
    }

    [Fact]
    public async Task Start_ResolvesVariableRefs_LadderRunsThroughRealAddresses()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram { Name = "V" };
        program.Variables.Add(new LadderVariable { Name = "sensor", Area = LadderVarArea.X });
        program.Variables.Add(new LadderVariable { Name = "lamp", Area = LadderVarArea.Y });
        program.Variables.Add(new LadderVariable { Name = "setpoint", Area = LadderVarArea.HR });
        // 梯级1：$sensor 常开 → $lamp 线圈（模型记录裸名，引用展示为 $名）
        var rung1 = new LadderRung();
        rung1.Contacts[0] = new LadderContact(ContactKind.No, null, Variable: "sensor");
        rung1.Output = new LadderCoil(CoilKind.Coil, default, 0, null, "lamp");
        // 梯级2：$sensor 导通时赋值 $setpoint = 123
        var rung2 = new LadderRung();
        rung2.Contacts[0] = new LadderContact(ContactKind.No, null, Variable: "sensor");
        rung2.Output = new LadderCoil(CoilKind.Mov, default, 123, null, "setpoint");
        program.Rungs.AddRange([rung1, rung2]);
        var engine = new LadderEngine(store, program);

        engine.Start();
        int sensor = 0xF000;   // sensor → X 区 0xF000
        int lamp = 0xF000;     // lamp → Y 区 0xF000
        int setpoint = 0xF000; // setpoint → HR 区 0xF000
        Assert.False(store.ReadCoils(lamp, 1)[0]);
        store.WriteDiscreteInput(sensor, true);
        await WaitForAsync(() => store.ReadCoils(lamp, 1)[0]);
        await WaitForAsync(() => store.ReadHoldingRegisters(setpoint, 1)[0] == 123);
        store.WriteDiscreteInput(sensor, false);
        await WaitForAsync(() => !store.ReadCoils(lamp, 1)[0]);
        Assert.Equal(123, store.ReadHoldingRegisters(setpoint, 1)[0]); // 赋值保持（线圈未再驱动）
        await engine.StopAsync();
    }

    [Fact]
    public void Start_UndeclaredVariableReference_DisablesRungAndReports()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram { Name = "V" };
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.No, null, Variable: "$ghost");
        rung.Output = new LadderCoil(CoilKind.Coil, new TargetRef(DataArea.Coil, 9));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();

        Assert.NotEmpty(errors);
        Assert.Contains("$ghost", errors[0]);
        Assert.False(rung.Enabled);
    }

    [Fact]
    public void Start_DuplicateAndInvalidVariableNames_AreSkippedWithErrors()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram { Name = "V" };
        program.Variables.Add(new LadderVariable { Name = "a", Area = LadderVarArea.Y });
        program.Variables.Add(new LadderVariable { Name = "$a", Area = LadderVarArea.X }); // 重名（$ 前缀被剥离）
        program.Variables.Add(new LadderVariable { Name = "bad-name", Area = LadderVarArea.X }); // 非法名（连字符）
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();

        Assert.Equal(2, errors.Count);
        Assert.Equal(0xF000, program.Variables[0].Address);
    }

    [Fact]
    public void Start_AreaMismatchedVariableReference_DisablesRung()
    {
        var store = new PlcDataStore();
        var program = new LadderProgram { Name = "V" };
        program.Variables.Add(new LadderVariable { Name = "$flag", Area = LadderVarArea.Y });
        var rung = new LadderRung();
        // cmp 需要 IR/HR 变量，$flag 是 Y 区 → 类型不匹配
        rung.Contacts[0] = new LadderContact(ContactKind.Cmp, null, CmpOp.Eq, 5, "$flag");
        rung.Output = new LadderCoil(CoilKind.Coil, new TargetRef(DataArea.Coil, 0));
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();

        Assert.NotEmpty(errors);
        Assert.False(rung.Enabled);
    }

    [Fact]
    public void Start_BitCoilReferencingXVariable_DisablesRung()
    {
        // 位线圈（coil/set/rst）只接受 Y 类型变量：引用 X 变量的梯级启动时自动停用并报错
        var store = new PlcDataStore();
        var program = new LadderProgram { Name = "V" };
        program.Variables.Add(new LadderVariable { Name = "flag", Area = LadderVarArea.X });
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.No, new TargetRef(DataArea.DiscreteInput, 0));
        rung.Output = new LadderCoil(CoilKind.Coil, default, 0, null, "flag");
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();

        Assert.Contains(errors, e => e.Contains("线圈区（Y）"));
        Assert.False(rung.Enabled);
    }

    [Fact]
    public void Start_WordCoilReferencingIRVariable_DisablesRung()
    {
        // 赋值/运算线圈目标只接受 HR 类型变量：引用 IR 变量的梯级启动时自动停用并报错
        var store = new PlcDataStore();
        var program = new LadderProgram { Name = "V" };
        program.Variables.Add(new LadderVariable { Name = "acc", Area = LadderVarArea.IR });
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.No, new TargetRef(DataArea.DiscreteInput, 0));
        rung.Output = new LadderCoil(CoilKind.Add, default, 1, null, "acc");
        program.Rungs.Add(rung);
        var engine = new LadderEngine(store, program);

        List<string> errors = engine.Start();

        Assert.Contains(errors, e => e.Contains("保持寄存器区（HR）"));
        Assert.False(rung.Enabled);
    }

    [Fact]
    public void Xml_RoundTripsVariablesAndDollarReferences()
    {
        var program = new LadderProgram { Name = "V" };
        program.Variables.Add(new LadderVariable { Name = "lamp", Area = LadderVarArea.Y });
        program.Variables.Add(new LadderVariable { Name = "counter", Area = LadderVarArea.IR });
        var rung = new LadderRung();
        rung.Contacts[0] = new LadderContact(ContactKind.Cmp, null, CmpOp.Ge, 10, "counter");
        rung.Output = new LadderCoil(CoilKind.Set, default, 0, null, "lamp");
        program.Rungs.Add(rung);

        string xml = LadderXml.Save(program);
        // 声明保存为裸名，引用保存为 $名
        Assert.Contains("<Variable Name=\"lamp\" Area=\"Y\"", xml);
        Assert.Contains("Target=\"$counter\"", xml);

        (LadderProgram parsed, List<string> errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(2, parsed.Variables.Count);
        Assert.Equal("lamp", parsed.Variables[0].Name);
        Assert.Equal(LadderVarArea.Y, parsed.Variables[0].Area);
        Assert.Equal("counter", parsed.Variables[1].Name);
        Assert.Equal(LadderVarArea.IR, parsed.Variables[1].Area);

        LadderContact contact = parsed.Rungs[0].Contacts[0]!.Value;
        Assert.Null(contact.Target);
        Assert.Equal("counter", contact.Variable);
        Assert.Equal(CmpOp.Ge, contact.Op);
        Assert.Equal(10, contact.CompareValue);
        Assert.Equal("lamp", parsed.Rungs[0].Output!.Value.Variable);
    }

    [Fact]
    public void Xml_InvalidVariableDeclarations_AreReportedAndSkipped()
    {
        string xml = """
            <LadderProgram Name="V">
              <Variable Name="bad-name" Area="Y" />
              <Variable Name="$ok" Area="WRONG" />
              <Variable Name="$dup" Area="X" />
              <Variable Name="$dup" Area="Y" />
            </LadderProgram>
            """;

        (LadderProgram program, List<string> errors) = LadderXml.Parse(xml);

        Assert.Equal(3, errors.Count);
        // "bad-name"（非法名）与 "$ok"（非法区）被跳过；重名 "dup"（容忍 $ 前缀）保留首个声明
        var dup = Assert.Single(program.Variables);
        Assert.Equal("dup", dup.Name);
        Assert.Equal(LadderVarArea.X, dup.Area);
    }
}
