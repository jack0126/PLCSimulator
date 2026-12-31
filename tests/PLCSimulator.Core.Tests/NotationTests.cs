using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;
using Xunit;

// Notation 是全局可变静态状态，改名类用例会短暂影响其他依赖默认记法的断言
// （如 LadderEngineTests 的 FormatBitAddress），禁用程序集内并行以保证确定性。
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PLCSimulator.Core.Tests;

/// <summary>Notation 专项单测：端口名归一化、自定义/规范名差异处理、Changed 事件、
/// 候选解析优先级与规范名恒可用、持久化/显示记法随改名的行为边界
/// （每个用例前后恢复默认端口名，避免污染其他测试类）。</summary>
public class NotationTests : IDisposable
{
    public NotationTests() => Reset();
    public void Dispose() => Reset();

    private static void Reset()
    {
        Notation.Input = Notation.CanonicalInput;
        Notation.Output = Notation.CanonicalOutput;
        Notation.InputRegister = Notation.CanonicalInputRegister;
        Notation.HoldingRegister = Notation.CanonicalHoldingRegister;
    }

    // ---------- Normalize ----------

    [Theory]
    [InlineData("avi", "AVI")]          // 小写自动转大写
    [InlineData(" x ", "X")]            // Trim 后合法
    [InlineData("I", "I")]              // 1 位合法
    [InlineData("ABCD", "ABCD")]        // 4 位边界合法
    public void Normalize_AcceptsAndUppercasesValidLetters(string? text, string expected)
        => Assert.Equal(expected, Notation.Normalize(text, "FALLBACK"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]                 // Trim 后为空
    [InlineData("ABCDE")]               // 超过 4 位
    [InlineData("A1")]                  // 含数字
    [InlineData("I-0")]                 // 含连字符
    [InlineData("Ｘ")]                  // 全角字母（非 ASCII）
    [InlineData("输入")]                // 非 ASCII 字母
    public void Normalize_RejectsInvalidAndReturnsFallback(string? text)
        => Assert.Equal("HR", Notation.Normalize(text, "HR"));

    // ---------- 属性读写与 Changed ----------

    [Fact]
    public void Defaults_AreCanonicalPrefixes()
    {
        Assert.Equal("X", Notation.Input);
        Assert.Equal("Y", Notation.Output);
        Assert.Equal("IR", Notation.InputRegister);
        Assert.Equal("HR", Notation.HoldingRegister);
    }

    [Fact]
    public void Setter_CustomNameReturnedAndForFollows()
    {
        Notation.Input = "di";
        Assert.Equal("DI", Notation.Input);
        Assert.Equal("DI", Notation.For(DataArea.DiscreteInput));
        // 其他区不受影响
        Assert.Equal("Y", Notation.For(DataArea.Coil));
    }

    [Fact]
    public void Setter_InvalidValueFallsBackToCanonical()
    {
        Notation.Output = "1Y";
        Assert.Equal(Notation.CanonicalOutput, Notation.Output);
    }

    [Fact]
    public void Setter_CanonicalValueMeansNoCustom()
    {
        Notation.Input = "A";
        Notation.Input = Notation.CanonicalInput;   // 改回规范名 → 无自定义，返回原名
        Assert.Equal("X", Notation.Input);
        // 空配置同样返回原名
        Notation.Input = "";
        Assert.Equal("X", Notation.Input);
    }

    [Fact]
    public void Changed_FiresOnlyOnActualChange()
    {
        int count = 0;
        void Handler() => count++;
        Notation.Changed += Handler;
        try
        {
            Notation.Input = "A";        // 实际变化 → 触发
            Notation.Input = "A";        // 同值 → 不触发
            Notation.Input = "a";        // 归一化后同值 → 不触发
            Notation.HoldingRegister = "bad!"; // 非法回退后同值 → 不触发
            Notation.HoldingRegister = "HR";   // 自定义改回规范名（此前已是规范名）→ 不触发
        }
        finally
        {
            Notation.Changed -= Handler;
        }
        Assert.Equal(1, count);
    }

    [Fact]
    public void CanonicalFor_StaysFixedAfterRename()
    {
        Notation.Input = "A";
        Notation.HoldingRegister = "D";
        Assert.Equal("X", Notation.CanonicalFor(DataArea.DiscreteInput));
        Assert.Equal("HR", Notation.CanonicalFor(DataArea.HoldingRegister));
    }

    // ---------- 候选解析：规范名恒可用，自定义名作等价别名 ----------

    [Fact]
    public void Candidates_CustomFirstCanonicalFallback_SortedByLengthDescending()
    {
        Notation.Input = "AVI";
        var candidates = Notation.Candidates().ToList();
        for (int i = 1; i < candidates.Count; i++)
        {
            Assert.True(candidates[i - 1].Prefix.Length >= candidates[i].Prefix.Length);
        }
        Assert.Contains(candidates, c => c.Prefix == "AVI" && c.Area == DataArea.DiscreteInput);
        Assert.Contains(candidates, c => c.Prefix == "X" && c.Area == DataArea.DiscreteInput);
    }

    [Fact]
    public void TryParse_AcceptsBothCustomAndCanonical_AfterRename()
    {
        Notation.Input = "A";
        Assert.True(TargetRef.TryParse("A05", out var custom));
        Assert.Equal((DataArea.DiscreteInput, 5), (custom.Area, custom.Address));
        // 规范名恒可用（内部固定 X/Y/IR/HR，改名不影响旧地址写法）
        Assert.True(TargetRef.TryParse("X05", out var canonical));
        Assert.Equal((DataArea.DiscreteInput, 5), (canonical.Area, canonical.Address));
    }

    [Fact]
    public void SnapshotCandidates_OnlyParseSnapshotNames()
    {
        // MCP 等对外寻址：仅接受服务启动快照端口名，无规范名兜底（与 MQTT/OPC-UA/EtherNet-IP 同一约定）
        Notation.Output = "OUT";
        var areas = new PLCSimulator.Core.Communication.CommPointAreas(4, 4, 2, 2)
        {
            InputName = Notation.Input,
            OutputName = Notation.Output,
            IrName = Notation.InputRegister,
            HrName = Notation.HoldingRegister,
        };
        Assert.True(TargetRef.TryParse("OUT00", areas.Candidates(), out var custom));
        Assert.Equal((DataArea.Coil, 0), (custom.Area, custom.Address));
        Assert.False(TargetRef.TryParse("Y00", areas.Candidates(), out _));
        // 未改名区快照即规范名，照常解析
        Assert.True(TargetRef.TryParse("IR00", areas.Candidates(), out _));
        // 宽松解析 TryParse 仍保留规范名兜底（面板/梯形图用）
        Assert.True(TargetRef.TryParse("Y00", out var loose));
        Assert.Equal(DataArea.Coil, loose.Area);
    }

    [Fact]
    public void SnapshotCandidates_FrozenAtStartup_IgnoreLiveRename()
    {
        // 快照捕获后改名不影响已运行服务的寻址（重启服务才生效）
        var areas = new PLCSimulator.Core.Communication.CommPointAreas(4, 4, 2, 2);
        Notation.Output = "OUT";
        Assert.True(TargetRef.TryParse("Y00", areas.Candidates(), out _));
        Assert.False(TargetRef.TryParse("OUT00", areas.Candidates(), out _));
    }

    [Fact]
    public void TryParse_UnrenamedPrefixes_AcceptsCanonical()
    {
        Assert.True(TargetRef.TryParse("X05", out _));
        Assert.True(TargetRef.TryParse("Y05", out _));
        Assert.True(TargetRef.TryParse("IR05", out _));
        Assert.True(TargetRef.TryParse("HR05", out _));
    }

    [Fact]
    public void TryParse_LongerPrefixWins_AmbiguityResolved()
    {
        // 输入寄存器区改名为 I：IR00 按长前缀（规范名 IR）命中输入寄存器，I7 按自定义名命中
        Notation.InputRegister = "I";
        Assert.True(TargetRef.TryParse("IR00", out var ir));
        Assert.Equal((DataArea.InputRegister, 0), (ir.Area, ir.Address));
        Assert.True(TargetRef.TryParse("I7", out var i7));
        Assert.Equal((DataArea.InputRegister, 7), (i7.Area, i7.Address));
    }

    [Fact]
    public void TryParse_CustomShadowingCanonical_PrefersCustom()
    {
        // 直接写 Notation 绕过 App 层保留名校验，构造自定义名遮蔽他区规范名的场景：
        // 离散输入区自定义为 Y（线圈规范名），候选中自定义声明在前，Y00 命中离散输入区而非线圈区
        Notation.Input = "Y";
        Assert.True(TargetRef.TryParse("Y00", out var shadowed));
        Assert.Equal((DataArea.DiscreteInput, 0), (shadowed.Area, shadowed.Address));
        // 本区规范名 X 仍按兜底命中离散输入区
        Assert.True(TargetRef.TryParse("X00", out var canonical));
        Assert.Equal((DataArea.DiscreteInput, 0), (canonical.Area, canonical.Address));
    }

    [Fact]
    public void TryParse_CaseInsensitive_AndRejectsMalformed()
    {
        Notation.Output = "co";
        Assert.True(TargetRef.TryParse("CO9", out _));
        Assert.False(TargetRef.TryParse("CO", out _));       // 无编号
        Assert.False(TargetRef.TryParse("CO 9", out _));     // 编号含空白
        Assert.False(TargetRef.TryParse("CO-9", out _));     // 非纯十进制
        Assert.False(TargetRef.TryParse("Z9", out _));       // 未知前缀
    }

    [Fact]
    public void ToString_UsesCurrentPortName()
    {
        Notation.HoldingRegister = "D";
        Assert.Equal("D12", new TargetRef(DataArea.HoldingRegister, 12).ToString());
        // 未自定义时返回规范名
        Notation.HoldingRegister = "HR";
        Assert.Equal("HR12", new TargetRef(DataArea.HoldingRegister, 12).ToString());
    }

    // ---------- 梯形图持久化与显示 ----------

    [Fact]
    public void LadderXml_CanonicalPersistence_IndependentFromRename()
    {
        Notation.Input = "A";
        Notation.HoldingRegister = "D";
        // 写盘恒用规范名，改名不影响已保存文件的可解析性
        Assert.Equal("X00", LadderXml.FormatCanonicalAddress(new TargetRef(DataArea.DiscreteInput, 0)));
        Assert.Equal("HR12", LadderXml.FormatCanonicalAddress(new TargetRef(DataArea.HoldingRegister, 12)));
        // 显示记法跟随当前端口名
        Assert.Equal("A00", LadderXml.FormatBitAddress(new TargetRef(DataArea.DiscreteInput, 0)));
        Assert.Equal("D12", LadderXml.FormatWordAddress(new TargetRef(DataArea.HoldingRegister, 12)));
    }

    [Fact]
    public void LadderXml_Parse_AcceptsCanonicalAndCustomAfterRename()
    {
        Notation.Input = "A";
        Notation.Output = "B";
        // 文件恒存规范名：改名后旧 XML 载入仍按原数据区命中
        string xml = """
            <LadderProgram Name="改名后载入">
              <Rung>
                <Contact Type="no" Target="X00" />
                <Contact Type="or" Target="Y01" />
                <Output Type="coil" Target="Y02" />
              </Rung>
            </LadderProgram>
            """;
        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal((DataArea.DiscreteInput, 0), (parsed.Rungs[0].Contacts[0]!.Value.Target!.Value.Area, parsed.Rungs[0].Contacts[0]!.Value.Target!.Value.Address));
        Assert.Equal((DataArea.Coil, 1), (parsed.Rungs[0].Contacts[1]!.Value.Target!.Value.Area, parsed.Rungs[0].Contacts[1]!.Value.Target!.Value.Address));
        Assert.Equal((DataArea.Coil, 2), (parsed.Rungs[0].Output!.Value.Target.Area, parsed.Rungs[0].Output!.Value.Target.Address));
        // 实时校验：规范名与自定义名均可用
        Assert.True(LadderXml.TryValidateRef("X00", false, null, out _, out var x, out _));
        Assert.Equal(DataArea.DiscreteInput, x.Area);
        Assert.True(LadderXml.TryValidateRef("A00", false, null, out _, out var a, out _));
        Assert.Equal(DataArea.DiscreteInput, a.Area);
        // 保存仍写规范名
        Assert.Contains("Target=\"X00\"", LadderXml.Save(parsed));
    }

    [Fact]
    public void LadderVariable_AreaTextFollows_CanonicalAndParseFixed()
    {
        Notation.Input = "A";
        Assert.Equal("A", LadderVariable.AreaText(LadderVarArea.X));
        Assert.Equal("X", LadderVariable.CanonicalAreaText(LadderVarArea.X));
        // 类型持久化解析仅接受规范名，自定义端口名不参与（XML 恒写规范名）
        Assert.True(LadderVariable.TryParseArea("x", out var area) && area == LadderVarArea.X);
        Assert.False(LadderVariable.TryParseArea("A", out _));
    }
}
