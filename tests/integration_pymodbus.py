"""PLCSimulator M1 验收：pymodbus 客户端联调 8 个功能码。

用法：先启动 PLCSimulator 的 Modbus TCP 服务，然后运行本脚本：

    python tests/integration_pymodbus.py [host] [port]

默认连接 127.0.0.1:1502。
"""

import sys

from pymodbus.client import ModbusTcpClient

HOST = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1"
PORT = int(sys.argv[2]) if len(sys.argv) > 2 else 1502


def expect(name, actual, expected):
    assert actual == expected, f"{name}: 期望 {expected}, 实际 {actual}"
    print(f"  OK {name}")


def read_coils(client, address, count):
    # pymodbus 会把 bits 填充到 8 的倍数，按请求量截取后再比较
    return client.read_coils(address=address, count=count).bits[:count]


def main():
    client = ModbusTcpClient(HOST, port=PORT)
    assert client.connect(), f"无法连接 {HOST}:{PORT}"
    print(f"已连接 {HOST}:{PORT}")

    # 06 写单个保持寄存器 + 03 回读
    client.write_register(address=100, value=0x1234)
    expect("03 读保持寄存器", client.read_holding_registers(address=100, count=1).registers, [0x1234])

    # 05 写单个线圈 + 01 回读
    client.write_coil(address=5, value=True)
    expect("01 读线圈", read_coils(client, 5, 1), [True])

    # 0F 写多线圈 + 01 回读
    client.write_coils(address=10, values=[True, False, True])
    expect("0F 写多线圈回读", read_coils(client, 10, 3), [True, False, True])

    # 10 写多寄存器 + 03 回读
    client.write_registers(address=200, values=[0x1111, 0x2222])
    expect("10 写多寄存器回读", client.read_holding_registers(address=200, count=2).registers, [0x1111, 0x2222])

    # 02 / 04 只读区
    expect("02 读离散输入", client.read_discrete_inputs(address=0, count=16).bits[:16], [False] * 16)
    expect("04 读输入寄存器", client.read_input_registers(address=0, count=1).registers, [0])

    client.close()
    print("全部通过")


if __name__ == "__main__":
    main()
