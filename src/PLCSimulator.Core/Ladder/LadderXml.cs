using System.Xml;
using System.Xml.Linq;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Ladder;

/// <summary>
/// 梯形图 XML 存取：保存恒用规范记法 X00 / Y00 / IR00 / HR00（不随面板端口名自定义变化），
/// 载入后按 <see cref="Notation"/> 当前端口名展示使用（规范名亦恒可解析），
/// 校验错误以文本返回调用方，不抛异常。根元素 <LadderProgram>（单集合文件）。
/// 本类按职责拆分为多个 partial 文件：序列化（LadderXml.Write.cs）、反序列化（LadderXml.Read.cs）、
/// 地址与运算符校验格式化（LadderXml.Address.cs）；DTO 定义见 LadderDtos.cs。
/// </summary>
public static partial class LadderXml
{
    private const string ProgramElementName = "LadderProgram";
    private const string VariableElementName = "Variable";
    private const string RungElementName = "Rung";
    private const string ContactElementName = "Contact";
    private const string OutputElementName = "Output";
    private const string WireElementName = "Wire";

    /// <summary>将程序序列化为 XML 文本（含声明头，单集合文件）。</summary>
    public static string Save(LadderProgram program)
        => new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            ProgramToXml(ToDto(program))).ToString(SaveOptions.None);

    /// <summary>解析梯形图 XML（根元素 LadderProgram）。返回合法程序与逐条错误描述（含梯级序号）。</summary>
    public static (LadderProgram Program, List<string> Errors) Parse(string xml)
    {
        var errors = new List<string>();
        XElement? root;
        try
        {
            root = XDocument.Parse(xml).Root;
        }
        catch (XmlException ex)
        {
            errors.Add($"XML 解析失败：{ex.Message}");
            return (new LadderProgram(), errors);
        }
        if (root is null)
        {
            errors.Add("XML 中没有内容");
            return (new LadderProgram(), errors);
        }
        if (root.Name.LocalName != ProgramElementName)
        {
            errors.Add($"根元素应为 <{ProgramElementName}>，当前 <{root.Name.LocalName}>");
            return (new LadderProgram(), errors);
        }
        var (dto, xmlErrors) = ProgramDtoFromXml(root);
        errors.AddRange(xmlErrors);
        return (CreateProgram(dto, errors), errors);
    }
}
