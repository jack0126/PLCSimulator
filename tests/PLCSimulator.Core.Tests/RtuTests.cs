using PLCSimulator.Core.Data;
using PLCSimulator.Core.Modbus;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class RtuTests
{
    private static byte[] BuildRequest(byte unitId, byte[] pdu) => Crc16.Append([unitId, .. pdu]);

    // ---------- 帧间静默参数 ----------

    [Fact]
    public void FrameGapMs_9600Baud_IsAbout4ms()
    {
        double gap = RtuServer.FrameGapMs(9600);

        Assert.Equal(3.5 * 11.0 * 1000 / 9600, gap, 3);
    }

    [Fact]
    public void FrameGapMs_Above19200Baud_Fixed1_75ms()
    {
        Assert.Equal(1.75, RtuServer.FrameGapMs(115200));
        Assert.Equal(1.75, RtuServer.FrameGapMs(38400));
    }

    // ---------- 按静默切帧 ----------

    [Fact]
    public void Assembler_MergedBatchFrames_SplitByLengthAndCrc()
    {
        // 两帧同批到达（时间差被驱动抹平）：按预期长度 + CRC 提前成帧，不再合并丢弃
        var assembler = new RtuFrameAssembler(RtuServer.FrameGapMs(9600));
        byte[] frame1 = BuildRequest(0x01, [0x03, 0x00, 0x00, 0x00, 0x01]);
        byte[] frame2 = BuildRequest(0x01, [0x01, 0x00, 0x05, 0x00, 0x08]);

        var frames = new List<byte[]>();
        double t = 0;
        foreach (byte b in frame1.Concat(frame2))
        {
            byte[]? result = assembler.Feed(b, t);
            if (result != null)
            {
                frames.Add(result);
            }
            t += 0.05; // 同批合成时间戳，帧间无静默
        }

        Assert.Equal(2, frames.Count);
        Assert.Equal(frame1, frames[0]);
        Assert.Equal(frame2, frames[1]);
    }

    [Fact]
    public void Assembler_UnknownFc_FallsBackToSilenceSplit()
    {
        // 长度不可判定（未知功能码）时回退静默切帧；不完整帧不误发
        var assembler = new RtuFrameAssembler(10);
        byte[] frame = BuildRequest(0x01, [0x2A, 0x00, 0x01, 0x00, 0x02]);

        byte[]? result = null;
        double t = 0;
        foreach (byte b in frame[..^1])
        {
            result ??= assembler.Feed(b, t);
            t += 1; // 帧内间隔小于静默阈值
        }
        Assert.Null(result); // 缺尾字节且无法按长度判定，不应成帧

        assembler.Feed(frame[^1], t);
        byte[]? tail = assembler.FlushIfIdle(t + 10);
        Assert.Equal(frame, tail);
    }

    // ---------- RTU 帧处理 ----------

    [Fact]
    public void ProcessFrame_ValidRequest_ReturnsResponseWithCrc()
    {
        var store = new PlcDataStore();
        store.WriteRegister(100, 0x1234);
        byte[] request = BuildRequest(0x01, [0x03, 0x00, 0x64, 0x00, 0x01]);

        byte[]? response = RtuServer.ProcessFrame(store, request);

        Assert.NotNull(response);
        Assert.Equal([0x01, 0x03, 0x02, 0x12, 0x34], response[..^2]);
        Assert.True(Crc16.Validate(response));
    }

    [Fact]
    public void ProcessFrame_CrcError_ReturnsNull()
    {
        var store = new PlcDataStore();
        byte[] request = BuildRequest(0x01, [0x03, 0x00, 0x00, 0x00, 0x01]);
        request[^1] ^= 0xFF;

        Assert.Null(RtuServer.ProcessFrame(store, request));
    }

    [Fact]
    public void ProcessFrame_Broadcast_ExecutesButNoResponse()
    {
        var store = new PlcDataStore();
        byte[] request = BuildRequest(0x00, [0x06, 0x00, 0x0A, 0x12, 0x34]);

        byte[]? response = RtuServer.ProcessFrame(store, request);

        Assert.Null(response);
        Assert.Equal(0x1234, store.ReadHoldingRegisters(10, 1)[0]);
    }

    [Fact]
    public void ProcessFrame_UnitIdFilter_Mismatch_ReturnsNull()
    {
        var store = new PlcDataStore();
        byte[] request = BuildRequest(0x05, [0x03, 0x00, 0x00, 0x00, 0x01]);

        Assert.Null(RtuServer.ProcessFrame(store, request, unitIdFilter: 0x01));
        // 匹配的 UnitId 正常响应
        Assert.NotNull(RtuServer.ProcessFrame(store, request, unitIdFilter: 0x05));
    }

    [Fact]
    public void ProcessFrame_TooShort_ReturnsNull()
    {
        var store = new PlcDataStore();

        Assert.Null(RtuServer.ProcessFrame(store, [0x01, 0x03, 0xAB]));
    }
}
