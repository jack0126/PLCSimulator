using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.Core.Tests;

/// <summary>LadderKinds 统一映射的直接回归：穷举枚举→文本、未知成员抛异常、文本→枚举容错分支，
/// 以及经 LadderXml 往返补 set/sub/div 线圈的文本映射覆盖。</summary>
public class LadderKindsTests
{
    [Theory]
    [InlineData(ContactKind.None, "")]
    [InlineData(ContactKind.No, "no")]
    [InlineData(ContactKind.Nc, "nc")]
    [InlineData(ContactKind.Re, "re")]
    [InlineData(ContactKind.Fe, "fe")]
    [InlineData(ContactKind.Cmp, "cmp")]
    [InlineData(ContactKind.Inv, "inv")]
    [InlineData(ContactKind.Or, "or")]
    public void ContactText_CoversAllMembers(ContactKind kind, string text)
        => Assert.Equal(text, LadderKinds.ContactText(kind));

    [Theory]
    [InlineData(CoilKind.None, "")]
    [InlineData(CoilKind.Coil, "coil")]
    [InlineData(CoilKind.Set, "set")]
    [InlineData(CoilKind.Reset, "rst")]
    [InlineData(CoilKind.Mov, "mov")]
    [InlineData(CoilKind.Add, "add")]
    [InlineData(CoilKind.Sub, "sub")]
    [InlineData(CoilKind.Mul, "mul")]
    [InlineData(CoilKind.Div, "div")]
    [InlineData(CoilKind.Mod, "mod")]
    [InlineData(CoilKind.And, "and")]
    [InlineData(CoilKind.Or, "or")]
    [InlineData(CoilKind.Xor, "xor")]
    public void CoilText_CoversAllMembers(CoilKind kind, string text)
        => Assert.Equal(text, LadderKinds.CoilText(kind));

    [Fact]
    public void ContactText_UnknownMember_Throws()
        => Assert.Throws<InvalidOperationException>(() => LadderKinds.ContactText((ContactKind)99));

    [Fact]
    public void CoilText_UnknownMember_Throws()
        => Assert.Throws<InvalidOperationException>(() => LadderKinds.CoilText((CoilKind)99));

    [Theory]
    [InlineData("no", ContactKind.No)]
    [InlineData("NC", ContactKind.Nc)]
    [InlineData(" Re ", ContactKind.Re)]
    [InlineData("fe", ContactKind.Fe)]
    [InlineData("Cmp", ContactKind.Cmp)]
    [InlineData("INV", ContactKind.Inv)]
    [InlineData("or", ContactKind.Or)]
    [InlineData("", ContactKind.None)]
    [InlineData("none", ContactKind.None)]
    [InlineData(" NONE ", ContactKind.None)]
    public void TryParseContact_ValidTexts(string text, ContactKind expected)
    {
        Assert.True(LadderKinds.TryParseContact(text, out ContactKind kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("coil")] // 线圈文本不落入触点映射
    [InlineData("mov")]
    [InlineData("edge")]
    [InlineData("x00")]
    public void TryParseContact_InvalidTexts_ReturnFalse(string? text)
        => Assert.False(LadderKinds.TryParseContact(text, out _));

    [Theory]
    [InlineData("coil", CoilKind.Coil)]
    [InlineData("SET", CoilKind.Set)]
    [InlineData(" rst ", CoilKind.Reset)]
    [InlineData("mov", CoilKind.Mov)]
    [InlineData("ADD", CoilKind.Add)]
    [InlineData("sub", CoilKind.Sub)]
    [InlineData("mul", CoilKind.Mul)]
    [InlineData("div", CoilKind.Div)]
    [InlineData("MOD", CoilKind.Mod)]
    [InlineData("and", CoilKind.And)]
    [InlineData("OR", CoilKind.Or)]
    [InlineData(" xor ", CoilKind.Xor)]
    [InlineData("", CoilKind.None)]
    [InlineData("none", CoilKind.None)]
    public void TryParseCoil_ValidTexts(string text, CoilKind expected)
    {
        Assert.True(LadderKinds.TryParseCoil(text, out CoilKind kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no")] // 触点文本不落入线圈映射
    [InlineData("inv")]
    [InlineData("not")] // 位取反不设线圈：仅与/或/异或
    [InlineData("shl")]
    public void TryParseCoil_InvalidTexts_ReturnFalse(string? text)
        => Assert.False(LadderKinds.TryParseCoil(text, out _));

    [Fact]
    public void TryParse_RoundTripsEveryTextThroughItsParser()
    {
        foreach (ContactKind kind in Enum.GetValues<ContactKind>())
        {
            string text = LadderKinds.ContactText(kind);
            Assert.True(LadderKinds.TryParseContact(text, out ContactKind parsed));
            Assert.Equal(kind, parsed);
        }
        foreach (CoilKind kind in Enum.GetValues<CoilKind>())
        {
            string text = LadderKinds.CoilText(kind);
            Assert.True(LadderKinds.TryParseCoil(text, out CoilKind parsed));
            Assert.Equal(kind, parsed);
        }
    }

    /// <summary>XML 往返补 set（位区）/sub（常量操作数）/div（寄存器操作数）线圈的文本映射覆盖。</summary>
    [Fact]
    public void LadderXml_RoundTrips_SetSubDiv_CoilTexts()
    {
        var program = new LadderProgram { Name = "映射覆盖" };
        var rungSet = new LadderRung();
        rungSet.Contacts[0] = new LadderContact(ContactKind.No, new TargetRef(DataArea.DiscreteInput, 1));
        rungSet.Output = new LadderCoil(CoilKind.Set, new TargetRef(DataArea.Coil, 2));
        var rungSub = new LadderRung();
        rungSub.Contacts[0] = new LadderContact(ContactKind.No, new TargetRef(DataArea.DiscreteInput, 3));
        rungSub.Output = new LadderCoil(CoilKind.Sub, new TargetRef(DataArea.HoldingRegister, 4), ConstOperand: 5);
        var rungDiv = new LadderRung();
        rungDiv.Contacts[0] = new LadderContact(ContactKind.No, new TargetRef(DataArea.DiscreteInput, 5));
        rungDiv.Output = new LadderCoil(CoilKind.Div, new TargetRef(DataArea.HoldingRegister, 6),
            RegisterOperand: new TargetRef(DataArea.HoldingRegister, 7));
        program.Rungs.Add(rungSet);
        program.Rungs.Add(rungSub);
        program.Rungs.Add(rungDiv);

        string xml = LadderXml.Save(program);
        Assert.Contains("Type=\"set\"", xml);
        Assert.Contains("Type=\"sub\"", xml);
        Assert.Contains("Type=\"div\"", xml);

        var (parsed, errors) = LadderXml.Parse(xml);
        Assert.Empty(errors);
        Assert.Equal(3, parsed.Rungs.Count);
        Assert.Equal(CoilKind.Set, parsed.Rungs[0].Output!.Value.Kind);
        Assert.Equal(CoilKind.Sub, parsed.Rungs[1].Output!.Value.Kind);
        Assert.Equal(5, parsed.Rungs[1].Output!.Value.ConstOperand);
        Assert.Equal(CoilKind.Div, parsed.Rungs[2].Output!.Value.Kind);
        Assert.Equal(new TargetRef(DataArea.HoldingRegister, 7), parsed.Rungs[2].Output!.Value.RegisterOperand);
    }
}
