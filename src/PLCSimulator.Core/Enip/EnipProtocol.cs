using System.Buffers.Binary;
using System.Net;
using System.Text;
using PLCSimulator.Core.Communication;

namespace PLCSimulator.Core.Enip;

/// <summary>符号目标区（对应面板四区，符号名 X/Y/IR/HR + 0 基下标）。</summary>
public enum EnipSymbolArea
{
    /// <summary>X 离散输入（1x，只读）。</summary>
    Input,
    /// <summary>Y 线圈（0x，可写）。</summary>
    Output,
    /// <summary>IR 输入寄存器（3x，只读）。</summary>
    Ir,
    /// <summary>HR 保持寄存器（4x，可写）。</summary>
    Hr,
}

/// <summary>CIP 请求路径解码出的目标类型。</summary>
public enum EnipTargetKind
{
    /// <summary>解码失败。</summary>
    None,
    /// <summary>Symbol 类（0x64）符号寻址目标。</summary>
    Symbol,
    /// <summary>Identity 对象（类 0x01 实例 1）目标。</summary>
    Identity,
}

/// <summary>路径解码结果：符号（区 + 0 基下标）或 Identity 属性号（0 表示 GetAttributesAll 无属性段）。</summary>
public readonly record struct EnipTarget(EnipTargetKind Kind, EnipSymbolArea Area, int Index, byte IdentityAttribute);

/// <summary>Identity 对象数据（ListIdentity 应答与 TCP 身份读取共用）。</summary>
/// <param name="VendorId">厂商 ID。</param>
/// <param name="DeviceType">设备类型（14=可编程控制器）。</param>
/// <param name="ProductCode">产品代码。</param>
/// <param name="MajorRevision">主版本。</param>
/// <param name="MinorRevision">次版本。</param>
/// <param name="Status">状态 WORD。</param>
/// <param name="SerialNumber">序列号。</param>
/// <param name="ProductName">产品名称。</param>
/// <param name="State">设备状态（0xFF=不可运行，仿真器约定值）。</param>
public readonly record struct EnipIdentityInfo(
    ushort VendorId, ushort DeviceType, ushort ProductCode,
    byte MajorRevision, byte MinorRevision, ushort Status,
    uint SerialNumber, string ProductName, byte State);

/// <summary>已解析的封装层报文头（24 字节，字段除 Context 外均小端）。</summary>
public readonly record struct EnipHeader(
    ushort Command, ushort Length, uint SessionHandle, uint Status, ulong Context);

/// <summary>
/// EtherNet/IP 封装层 + CIP 层纯编解码（无网络依赖，可单元测试）。
/// 约定（仅显式消息，不支持 ForwardOpen 隐式 I/O）：
/// 封装头 24 字节（Command/Length/SessionHandle/Status/Context[8]/Options），命令 RegisterSession 0x0065、
/// UnregisterSession 0x0066、SendRRData 0x006F、SendUnitData 0x0070、ListIdentity 0x0063（UDP）；
/// CIP 服务 Read/GetAttributesAll 0x01 / Write/SetAttributesAll 0x02 / GetAttributeSingle 0x0E；
/// 符号路径 = CLASS8(0x20,0x64) + ANSI_EXT(0x91,len,name，长度为奇数时补 1 字节)，
/// Identity 路径 = CLASS8(0x20,0x01) + INST8(0x24,0x01) [+ ATTR8(0x30,attr)]（16-bit 形式 0x21/0x25/0x31 + 填充 + uint16）；
/// 数据类型 BOOL=0xC2（X/Y）、UINT=0xC7（IR/HR）；
/// 写请求值不带类型头（带类型头亦接受）；读应答数据带类型头；
/// 只读区写入回 0x08，未知符号回 0x16，越界回 0x05，路径/长度非法回 0x04/0x13/0x15/0x20/0x26（CIP Vol1 通用状态码表）。
/// </summary>
public static class EnipProtocol
{
    // ---------- 封装层命令 / 状态 ----------

    /// <summary>封装头长度（字节）。</summary>
    public const int HeaderLength = 24;

    /// <summary>封装命令：列出服务。</summary>
    public const ushort CmdListServices = 0x0004;
    /// <summary>封装命令：UDP 身份广播发现。</summary>
    public const ushort CmdListIdentity = 0x0063;
    /// <summary>封装命令：注册会话。</summary>
    public const ushort CmdRegisterSession = 0x0065;
    /// <summary>封装命令：注销会话。</summary>
    public const ushort CmdUnregisterSession = 0x0066;
    /// <summary>封装命令：非连接显式消息。</summary>
    public const ushort CmdSendRRData = 0x006F;
    /// <summary>封装命令：连接显式消息（本通道按无连接同等处理）。</summary>
    public const ushort CmdSendUnitData = 0x0070;

    /// <summary>封装状态：成功。</summary>
    public const uint StatusSuccess = 0x00000000;
    /// <summary>封装状态：命令不支持。</summary>
    public const uint StatusInvalidCommand = 0x00000001;
    /// <summary>封装状态：会话句柄无效。</summary>
    public const uint StatusInvalidSession = 0x00000650;

    // ---------- CPF item 类型 ----------

    /// <summary>空地址 item（SendRRData 首项）。</summary>
    public const ushort ItemNullAddress = 0x0000;
    /// <summary>ListIdentity 应答身份 item。</summary>
    public const ushort ItemIdentity = 0x000C;
    /// <summary>连接地址 item（SendUnitData 首项，本通道忽略其内容）。</summary>
    public const ushort ItemConnectedAddress = 0x00A1;
    /// <summary>连接数据 item。</summary>
    public const ushort ItemConnectedData = 0x00B1;
    /// <summary>非连接 CIP 数据 item。</summary>
    public const ushort ItemUnconnectedData = 0x00B2;

    // ---------- CIP 服务码 ----------

    /// <summary>CIP 服务 0x01：Read / GetAttributesAll（符号读带可选元素数，Identity 读不带数据）。</summary>
    public const byte SvcRead = 0x01;
    /// <summary>CIP 服务 0x02：Write / SetAttributesAll。</summary>
    public const byte SvcWrite = 0x02;
    /// <summary>CIP 服务 0x0E：GetAttributeSingle。</summary>
    public const byte SvcGetAttributeSingle = 0x0E;

    // ---------- CIP 通用状态码（ODVA Vol1 表 2-3.22.1） ----------

    /// <summary>成功。</summary>
    public const byte CipSuccess = 0x00;
    /// <summary>路径段标识/语法无法解读。</summary>
    public const byte CipPathSegmentError = 0x04;
    /// <summary>路径引用的对象类/实例/成员不存在（含符号下标越界）。</summary>
    public const byte CipPathDestinationUnknown = 0x05;
    /// <summary>该对象不支持所请求服务（含只读区写入）。</summary>
    public const byte CipServiceNotSupported = 0x08;
    /// <summary>请求数据不足。</summary>
    public const byte CipNotEnoughData = 0x13;
    /// <summary>请求数据过多。</summary>
    public const byte CipTooMuchData = 0x15;
    /// <summary>对象不存在（符号名无法解析）。</summary>
    public const byte CipObjectDoesNotExist = 0x16;
    /// <summary>参数无效（数据类型头不符、元素数非法等）。</summary>
    public const byte CipInvalidParameter = 0x20;
    /// <summary>路径大小字段与实际不符。</summary>
    public const byte CipPathSizeInvalid = 0x26;

    // ---------- CIP 数据类型码 ----------

    /// <summary>BOOL（X/Y 位区）。</summary>
    public const ushort CipTypeBool = 0xC2;
    /// <summary>UINT（IR/HR 寄存器区）。</summary>
    public const ushort CipTypeUint = 0xC7;

    /// <summary>解析 24 字节封装头；不足 24 字节返回 false。</summary>
    public static bool TryParseHeader(ReadOnlySpan<byte> buffer, out EnipHeader header)
    {
        header = default;
        if (buffer.Length < HeaderLength)
        {
            return false;
        }
        header = new EnipHeader(
            ReadU16(buffer[0..]),
            ReadU16(buffer[2..]),
            ReadU32(buffer[4..]),
            ReadU32(buffer[8..]),
            BinaryPrimitives.ReadUInt64LittleEndian(buffer[12..]));
        return true;
    }

    /// <summary>组装 24 字节封装头 + 载荷为完整报文。</summary>
    public static byte[] BuildPacket(ushort command, uint sessionHandle, uint status, ulong context, ReadOnlySpan<byte> payload)
    {
        var packet = new byte[HeaderLength + payload.Length];
        WriteU16(packet.AsSpan(0), command);
        WriteU16(packet.AsSpan(2), (ushort)payload.Length);
        WriteU32(packet.AsSpan(4), sessionHandle);
        WriteU32(packet.AsSpan(8), status);
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(12), context);
        WriteU32(packet.AsSpan(20), 0); // Options 恒 0
        payload.CopyTo(packet.AsSpan(HeaderLength));
        return packet;
    }

    /// <summary>RegisterSession 应答载荷：协议版本 1 + 选项 0。</summary>
    public static byte[] BuildRegisterSessionReplyPayload() => [0x01, 0x00, 0x00, 0x00];

    /// <summary>
    /// 从 SendRRData/SendUnitData 载荷中提取 CIP 报文：
    /// InterfaceHandle(4)+Timeout(2)+ItemCount(2)+items；返回首个数据 item（0x00B2/0x00B1）内容。
    /// 结构非法返回 false。
    /// </summary>
    public static bool TryExtractCipMessage(ReadOnlySpan<byte> payload, out ReadOnlySpan<byte> cip)
    {
        cip = default;
        if (payload.Length < 8)
        {
            return false;
        }
        int itemCount = ReadU16(payload[6..]);
        int pos = 8;
        for (int i = 0; i < itemCount; i++)
        {
            if (pos + 4 > payload.Length)
            {
                return false;
            }
            ushort typeId = ReadU16(payload[pos..]);
            int length = ReadU16(payload[(pos + 2)..]);
            pos += 4;
            if (pos + length > payload.Length)
            {
                return false;
            }
            if (typeId is ItemUnconnectedData or ItemConnectedData)
            {
                cip = payload[pos..(pos + length)];
                return true;
            }
            pos += length; // 空地址/连接地址等 item 跳过
        }
        return false;
    }

    /// <summary>组装 SendRRData 应答载荷：InterfaceHandle=0、Timeout=0、两 item（空地址 + 0x00B2 CIP 应答）。</summary>
    public static byte[] BuildSendDataPayload(ReadOnlySpan<byte> cipResponse)
    {
        var payload = new byte[8 + 4 + 4 + cipResponse.Length];
        // InterfaceHandle(4)=0, Timeout(2)=0 已为 0
        WriteU16(payload.AsSpan(6), 2); // ItemCount
        WriteU16(payload.AsSpan(8), ItemNullAddress);
        WriteU16(payload.AsSpan(10), 0);
        WriteU16(payload.AsSpan(12), ItemUnconnectedData);
        WriteU16(payload.AsSpan(14), (ushort)cipResponse.Length);
        cipResponse.CopyTo(payload.AsSpan(16));
        return payload;
    }

    /// <summary>
    /// 拆分 CIP 请求：service(1) + pathSizeWords(1) + path + 请求数据。
    /// 报文不足 2 字节或路径声明长度越出报文时返回 false 并给出对应通用状态码。
    /// </summary>
    public static bool TryParseCipRequest(ReadOnlySpan<byte> message, out byte service, out ReadOnlySpan<byte> path, out ReadOnlySpan<byte> data, out byte cipError)
    {
        service = message.Length > 0 ? message[0] : (byte)0;
        path = default;
        data = default;
        cipError = CipSuccess;
        if (message.Length < 2)
        {
            cipError = CipNotEnoughData;
            return false;
        }
        int pathBytes = message[1] * 2;
        if (2 + pathBytes > message.Length)
        {
            cipError = CipPathSizeInvalid;
            return false;
        }
        path = message.Slice(2, pathBytes);
        data = message[(2 + pathBytes)..];
        return true;
    }

    /// <summary>组装 CIP 应答：service|0x80 + 保留 0 + 通用状态 + 扩展状态字数 0 + 数据。</summary>
    public static byte[] BuildCipResponse(byte service, byte generalStatus, ReadOnlySpan<byte> data)
    {
        var buf = new byte[4 + data.Length];
        buf[0] = (byte)(service | 0x80);
        buf[1] = 0;
        buf[2] = generalStatus;
        buf[3] = 0; // 扩展状态字数
        data.CopyTo(buf.AsSpan(4));
        return buf;
    }

    /// <summary>解码 CIP 请求路径：支持 Symbol 类（0x64 + ANSI_EXT 0x91 符号名）与 Identity 类（0x01 实例 1，可选属性段）。</summary>
    public static bool TryDecodePath(CommPointAreas areas, ReadOnlySpan<byte> path, out EnipTarget target, out byte cipError)
    {
        target = default;
        cipError = CipPathSegmentError;
        int pos = 0;
        if (!TryReadLogicalSegment(path, ref pos, SegClass, out ushort classId))
        {
            return false; // 首段不是类段
        }

        if (classId == 0x64)
        {
            if (pos + 2 > path.Length || path[pos] != 0x91)
            {
                return false; // Symbol 类必须跟 ANSI_EXT 段
            }
            int nameLen = path[pos + 1];
            pos += 2;
            if (nameLen == 0 || pos + nameLen > path.Length)
            {
                return false;
            }
            string name = Encoding.ASCII.GetString(path.Slice(pos, nameLen));
            pos += nameLen + (nameLen % 2); // 名称长度为奇数时补 1 字节凑整字
            if (pos != path.Length)
            {
                return false; // 符号段后不允许其它段
            }
            if (!TryResolveSymbol(areas, name, out EnipSymbolArea area, out int index))
            {
                cipError = CipObjectDoesNotExist;
                return false;
            }
            target = new EnipTarget(EnipTargetKind.Symbol, area, index, 0);
            cipError = CipSuccess;
            return true;
        }

        if (classId == 0x01)
        {
            if (!TryReadLogicalSegment(path, ref pos, SegInstance, out ushort instance))
            {
                return false;
            }
            if (instance != 1)
            {
                cipError = CipObjectDoesNotExist;
                return false;
            }
            byte attribute = 0;
            if (pos < path.Length) // 可选属性段
            {
                if (!TryReadLogicalSegment(path, ref pos, SegAttribute, out ushort attr))
                {
                    return false;
                }
                if (attr is < 1 or > 255)
                {
                    cipError = CipPathDestinationUnknown;
                    return false;
                }
                attribute = (byte)attr;
            }
            if (pos != path.Length)
            {
                return false;
            }
            target = new EnipTarget(EnipTargetKind.Identity, default, 1, attribute);
            cipError = CipSuccess;
            return true;
        }

        cipError = CipPathDestinationUnknown; // 不支持的对象类
        return false;
    }

    // 逻辑段类型位（byte & 0x1C）：0x00 类、0x04 实例、0x10 属性
    private const byte SegClass = 0x00;
    private const byte SegInstance = 0x04;
    private const byte SegAttribute = 0x10;

    /// <summary>
    /// 读取一个逻辑段：8-bit 形式 [基值|type|0x00, id8]（2 字节），
    /// 16-bit 形式 [基值|type|0x01, 0x00, id16 小端]（4 字节）；type 不符或越界返回 false。
    /// </summary>
    private static bool TryReadLogicalSegment(ReadOnlySpan<byte> path, ref int pos, byte typeBits, out ushort id)
    {
        id = 0;
        if (pos + 2 > path.Length)
        {
            return false;
        }
        byte b = path[pos];
        if ((b & 0xE0) != 0x20 || (b & 0x1C) != typeBits)
        {
            return false;
        }
        switch (b & 0x03)
        {
            case 0x00: // 8-bit 逻辑段
                id = path[pos + 1];
                pos += 2;
                return true;
            case 0x01: // 16-bit 逻辑段（含填充字节）
                if (pos + 4 > path.Length)
                {
                    return false;
                }
                id = ReadU16(path.Slice(pos + 2, 2));
                pos += 4;
                return true;
            default: // 32-bit 形式不支持
                return false;
        }
    }

    /// <summary>
    /// 解析符号名为（区, 0 基下标）：仅接受启动快照端口名（未自定义即 X/Y/IR/HR），
    /// 自定义后规范名不再解析——与 MQTT topic/OPC UA NodeId 的命名约定一致；
    /// 大小写不敏感，前缀后必须为纯数字（1~5 位），同名冲突时端口名在前、长前缀先命中。
    /// </summary>
    public static bool TryResolveSymbol(CommPointAreas areas, string name, out EnipSymbolArea area, out int index)
    {
        area = default;
        index = 0;
        string s = name.Trim().ToUpperInvariant();
        var candidates = new List<(string Prefix, EnipSymbolArea Area)>
        {
            (areas.InputName.ToUpperInvariant(), EnipSymbolArea.Input),
            (areas.OutputName.ToUpperInvariant(), EnipSymbolArea.Output),
            (areas.IrName.ToUpperInvariant(), EnipSymbolArea.Ir),
            (areas.HrName.ToUpperInvariant(), EnipSymbolArea.Hr),
        };
        foreach ((string prefix, EnipSymbolArea candidate) in candidates
                     .GroupBy(c => c.Prefix, StringComparer.Ordinal)
                     .Select(g => g.First())
                     .OrderByDescending(c => c.Prefix.Length))
        {
            if (!s.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }
            string digits = s[prefix.Length..];
            if (digits.Length is 0 or > 5)
            {
                continue;
            }
            int value = 0;
            bool numeric = true;
            foreach (char c in digits)
            {
                if (!char.IsAsciiDigit(c))
                {
                    numeric = false;
                    break;
                }
                value = value * 10 + (c - '0');
            }
            if (!numeric)
            {
                continue;
            }
            area = candidate;
            index = value;
            return true;
        }
        return false;
    }

    /// <summary>区是否位区（X/Y 为 BOOL，IR/HR 为 UINT）。</summary>
    public static bool IsBitArea(EnipSymbolArea area) => area is EnipSymbolArea.Input or EnipSymbolArea.Output;

    /// <summary>组装符号读应答数据段：UINT 类型头(2) + 值（BOOL 1 字节 / UINT 2 字节小端）。</summary>
    public static byte[] BuildSymbolReadData(EnipSymbolArea area, bool bitValue, ushort wordValue)
    {
        if (IsBitArea(area))
        {
            return [(byte)CipTypeBool, 0x00, (byte)(bitValue ? 1 : 0)];
        }
        return [(byte)CipTypeUint, 0x00, (byte)(wordValue & 0xFF), (byte)(wordValue >> 8)];
    }

    /// <summary>
    /// 解析符号写请求数据段：接受裸值（BOOL 1 字节 / UINT 2 字节）或带匹配类型头的形式；
    /// 长度不足回 0x13、超长回 0x15、类型头不符或 BOOL 非 0/1 回 0x20。
    /// </summary>
    public static bool TryParseWriteValue(ReadOnlySpan<byte> data, EnipSymbolArea area, out bool bit, out ushort word, out byte cipError)
    {
        bit = false;
        word = 0;
        cipError = CipSuccess;
        bool isBit = IsBitArea(area);
        int raw = isBit ? 1 : 2;
        if (data.Length < raw)
        {
            cipError = CipNotEnoughData;
            return false;
        }
        ReadOnlySpan<byte> value = data;
        if (data.Length > raw)
        {
            if (data.Length != raw + 2 || ReadU16(data) != (isBit ? CipTypeBool : CipTypeUint))
            {
                cipError = data.Length > raw + 2 ? CipTooMuchData : CipInvalidParameter;
                return false;
            }
            value = data.Slice(2);
        }
        if (isBit)
        {
            if (value[0] > 1)
            {
                cipError = CipInvalidParameter;
                return false;
            }
            bit = value[0] == 1;
        }
        else
        {
            word = ReadU16(value);
        }
        return true;
    }

    /// <summary>组装 ListIdentity 应答身份 item 数据（封装版本 + sockaddr_in + Identity 属性序列；
    /// sockaddr 与 Revision 为大端，产品名按 1 字节长度 + 字符原样存放、状态字节紧随其后，与 Wireshark 解析一致）。</summary>
    public static byte[] BuildIdentityItem(EnipIdentityInfo info, IPAddress address, int port)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(info.ProductName);
        int nameBlock = 1 + nameBytes.Length; // 长度字节 + 字符（不补位）
        var item = new byte[2 + 16 + 2 + 2 + 2 + 2 + 2 + 4 + nameBlock + 1];
        int pos = 0;
        WriteU16(item.AsSpan(pos), 1); // 封装协议版本
        pos += 2;
        item[pos++] = 0x00; // sin_family = AF_INET(2)，大端
        item[pos++] = 0x02;
        item[pos++] = (byte)((port >> 8) & 0xFF); // sin_port 大端
        item[pos++] = (byte)(port & 0xFF);
        foreach (byte b in address.GetAddressBytes())
        {
            item[pos++] = b; // sin_addr 大端（网络序）
        }
        pos += 8; // sin_zero 保留 8 字节（已为 0）
        WriteU16(item.AsSpan(pos), info.VendorId);
        pos += 2;
        WriteU16(item.AsSpan(pos), info.DeviceType);
        pos += 2;
        WriteU16(item.AsSpan(pos), info.ProductCode);
        pos += 2;
        item[pos++] = info.MajorRevision; // Revision 大端：主版本在前
        item[pos++] = info.MinorRevision;
        WriteU16(item.AsSpan(pos), info.Status);
        pos += 2;
        WriteU32(item.AsSpan(pos), info.SerialNumber);
        pos += 4;
        item[pos++] = (byte)nameBytes.Length;
        nameBytes.CopyTo(item.AsSpan(pos));
        pos += nameBytes.Length;
        item[pos] = info.State;
        return item;
    }

    /// <summary>组装 ListIdentity 完整应答报文（CPF：itemCount=1 + 0x000C 身份 item）。</summary>
    public static byte[] BuildListIdentityResponse(EnipIdentityInfo info, IPAddress address, int port, ulong context)
    {
        byte[] item = BuildIdentityItem(info, address, port);
        var payload = new byte[2 + 4 + item.Length];
        WriteU16(payload.AsSpan(0), 1); // ItemCount
        WriteU16(payload.AsSpan(2), ItemIdentity);
        WriteU16(payload.AsSpan(4), (ushort)item.Length);
        item.CopyTo(payload.AsSpan(6));
        return BuildPacket(CmdListIdentity, 0, StatusSuccess, context, payload);
    }

    /// <summary>组装 Identity 对象 GetAttributesAll 应答数据段（属性 1-8 顺序，Revision 与产品名均为
    /// CIP STRING：uint16 长度 + 字符补齐偶数）。</summary>
    public static byte[] BuildIdentityAttributesAll(EnipIdentityInfo info)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(info.ProductName);
        int nameBlock = 2 + nameBytes.Length + (nameBytes.Length % 2);
        byte[] revision = Encoding.ASCII.GetBytes($"{info.MajorRevision}.{info.MinorRevision}");
        int revBlock = 2 + revision.Length + (revision.Length % 2);
        var buf = new byte[2 + 2 + 2 + revBlock + 2 + 4 + nameBlock + 1];
        int pos = 0;
        WriteU16(buf.AsSpan(pos), info.VendorId);
        pos += 2;
        WriteU16(buf.AsSpan(pos), info.DeviceType);
        pos += 2;
        WriteU16(buf.AsSpan(pos), info.ProductCode);
        pos += 2;
        WriteU16(buf.AsSpan(pos), (ushort)revision.Length);
        pos += 2;
        revision.CopyTo(buf.AsSpan(pos));
        pos += revision.Length;
        if (revision.Length % 2 != 0)
        {
            buf[pos++] = 0x00;
        }
        WriteU16(buf.AsSpan(pos), info.Status);
        pos += 2;
        WriteU32(buf.AsSpan(pos), info.SerialNumber);
        pos += 4;
        WriteU16(buf.AsSpan(pos), (ushort)nameBytes.Length);
        pos += 2;
        nameBytes.CopyTo(buf.AsSpan(pos));
        pos += nameBytes.Length;
        if (nameBytes.Length % 2 != 0)
        {
            buf[pos++] = 0x00;
        }
        buf[pos] = info.State;
        return buf;
    }

    /// <summary>组装 Identity 对象 GetAttributeSingle 应答数据段；属性 1-8 之外的值返回 false。</summary>
    public static bool TryBuildIdentityAttribute(EnipIdentityInfo info, byte attribute, out byte[] data)
    {
        data = attribute switch
        {
            1 => [(byte)(info.VendorId & 0xFF), (byte)(info.VendorId >> 8)],
            2 => [(byte)(info.DeviceType & 0xFF), (byte)(info.DeviceType >> 8)],
            3 => [(byte)(info.ProductCode & 0xFF), (byte)(info.ProductCode >> 8)],
            4 => BuildIdentityString($"{info.MajorRevision}.{info.MinorRevision}"),
            5 => [(byte)(info.Status & 0xFF), (byte)(info.Status >> 8)],
            6 => [(byte)(info.SerialNumber & 0xFF), (byte)((info.SerialNumber >> 8) & 0xFF), (byte)((info.SerialNumber >> 16) & 0xFF), (byte)(info.SerialNumber >> 24)],
            7 => BuildIdentityString(info.ProductName),
            8 => [info.State],
            _ => [],
        };
        return data.Length > 0;
    }

    private static byte[] BuildIdentityString(string value)
    {
        byte[] chars = Encoding.ASCII.GetBytes(value);
        var buf = new byte[2 + chars.Length + (chars.Length % 2)];
        WriteU16(buf.AsSpan(0), (ushort)chars.Length);
        chars.CopyTo(buf.AsSpan(2));
        return buf;
    }

    /// <summary>读取小端 UINT（供请求解析使用）。</summary>
    public static ushort ReadUInt16(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt16LittleEndian(s);

    private static ushort ReadU16(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt16LittleEndian(s);

    private static uint ReadU32(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt32LittleEndian(s);

    private static void WriteU16(Span<byte> s, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(s, v);

    private static void WriteU32(Span<byte> s, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(s, v);
}
