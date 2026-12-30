using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Enip;

/// <summary>
/// CIP 显式消息请求处理（纯函数，可单元测试）：解析服务码 + 路径，按 Symbol 类
/// （启动快照端口名符号 + 0 基下标，未自定义即 X/Y/IR/HR，自定义后规范名不再解析，与 MQTT/OPC UA 一致）与 Identity 对象路由到
/// <see cref="PlcDataStore"/>。
/// 语义与 Modbus/MQTT/OPC UA 通道一致：X/IR 只读（写入回 0x08），Y/HR 可写，
/// 不检查梯形图地址锁（最后写入者生效）。始终返回合法 CIP 应答（错误经通用状态码上报）。
/// </summary>
public static class EnipRequestHandler
{
    /// <summary>处理一条 CIP 请求报文（service+path+data），返回完整 CIP 应答报文。</summary>
    public static byte[] Process(PlcDataStore store, CommPointAreas areas, EnipIdentityInfo identity, ReadOnlySpan<byte> request)
    {
        if (!EnipProtocol.TryParseCipRequest(request, out byte service, out var path, out var data, out byte cipError))
        {
            return EnipProtocol.BuildCipResponse(service, cipError, []);
        }
        if (!EnipProtocol.TryDecodePath(areas, path, out EnipTarget target, out cipError))
        {
            return EnipProtocol.BuildCipResponse(service, cipError, []);
        }
        return target.Kind == EnipTargetKind.Symbol
            ? ProcessSymbol(store, areas, service, target, data)
            : ProcessIdentity(identity, service, target);
    }

    /// <summary>符号读写：Read（0x01）带类型头返回值，Write（0x02）落数据区。</summary>
    private static byte[] ProcessSymbol(PlcDataStore store, CommPointAreas areas, byte service, EnipTarget target, ReadOnlySpan<byte> data)
    {
        int areaCount = target.Area switch
        {
            EnipSymbolArea.Input => areas.InputCount,
            EnipSymbolArea.Output => areas.OutputCount,
            EnipSymbolArea.Ir => areas.IrCount,
            _ => areas.HrCount,
        };
        if (target.Index >= areaCount)
        {
            return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipPathDestinationUnknown, []);
        }

        switch (service)
        {
            case EnipProtocol.SvcRead:
            {
                // Read 请求数据为 UINT 元素数：0/1 取整个标量，缺省按 1，>1 非法
                if (data.Length >= 2 && EnipProtocol.ReadUInt16(data) > 1)
                {
                    return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipInvalidParameter, []);
                }
                return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipSuccess, ReadValue(store, target.Area, target.Index));
            }
            case EnipProtocol.SvcWrite:
            {
                if (target.Area is EnipSymbolArea.Input or EnipSymbolArea.Ir)
                {
                    return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipServiceNotSupported, []);
                }
                if (!EnipProtocol.TryParseWriteValue(data, target.Area, out bool bit, out ushort word, out byte error))
                {
                    return EnipProtocol.BuildCipResponse(service, error, []);
                }
                if (target.Area == EnipSymbolArea.Output)
                {
                    store.WriteCoil(target.Index, bit);
                }
                else
                {
                    store.WriteRegister(target.Index, word);
                }
                return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipSuccess, []);
            }
            default:
            {
                return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipServiceNotSupported, []);
            }
        }
    }

    private static byte[] ReadValue(PlcDataStore store, EnipSymbolArea area, int index) => area switch
    {
        EnipSymbolArea.Input => EnipProtocol.BuildSymbolReadData(area, store.ReadDiscreteInputs(index, 1)[0], 0),
        EnipSymbolArea.Output => EnipProtocol.BuildSymbolReadData(area, store.ReadCoils(index, 1)[0], 0),
        EnipSymbolArea.Ir => EnipProtocol.BuildSymbolReadData(area, false, store.ReadInputRegisters(index, 1)[0]),
        _ => EnipProtocol.BuildSymbolReadData(area, false, store.ReadHoldingRegisters(index, 1)[0]),
    };

    /// <summary>Identity 对象：服务 0x01（GetAttributesAll，无属性段）返回全属性，0x0E 返回单属性（1-8）。</summary>
    private static byte[] ProcessIdentity(EnipIdentityInfo identity, byte service, EnipTarget target)
    {
        if (service == EnipProtocol.SvcRead && target.IdentityAttribute == 0)
        {
            return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipSuccess, EnipProtocol.BuildIdentityAttributesAll(identity));
        }
        if (service == EnipProtocol.SvcGetAttributeSingle && target.IdentityAttribute > 0)
        {
            if (!EnipProtocol.TryBuildIdentityAttribute(identity, target.IdentityAttribute, out byte[] attr))
            {
                return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipPathDestinationUnknown, []);
            }
            return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipSuccess, attr);
        }
        return EnipProtocol.BuildCipResponse(service, EnipProtocol.CipServiceNotSupported, []);
    }
}
