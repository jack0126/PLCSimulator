// McpChatDemo：连接 PLCSimulator 的 MCP 服务 + 本地 OpenAI 兼容大模型，演示 MCP 工具调用。
// 流程：连接 MCP → 列出工具 → 用户提问 → 大模型决定是否调用工具 → FunctionInvokingChatClient
// 自动执行 MCP 工具并把结果回传大模型 → 输出最终回答。

using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using OpenAI;

namespace McpChatDemo;

internal static class Program
{
    // ===== 配置区（按需修改） =====
    private const string McpEndpoint = "http://127.0.0.1:8765/mcp"; // PLCSimulator MCP 端点
    private const string LlmBaseUrl  = "http://127.0.0.1:11435/v1/"; // OpenAI 兼容接口（注意结尾 /v1/）
    private const string ApiKey      = "sk123456";
    private const string Model       = "Qwen3.5-9B";

    private static async Task<int> Main()
    {
        // 1. 连接 MCP 服务，列出可用工具
        Console.WriteLine($"[1] 连接 MCP 服务 {McpEndpoint} ...");
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Name = "PlcChatDemo",
            Endpoint = new Uri(McpEndpoint),
        });
        McpClient mcp;
        try
        {
            mcp = await McpClient.CreateAsync(transport);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"    连接失败：{ex.Message}");
            Console.WriteLine("    请确认 PLCSimulator 已启动、配置页勾选了 MCP 服务且已点“启动”（端点 " + McpEndpoint + "）");
            return 1;
        }
        var tools = await mcp.ListToolsAsync();
        Console.WriteLine($"    已连接，服务端：{mcp.ServerInfo?.Name} v{mcp.ServerInfo?.Version}，可用工具 {tools.Count} 个：");
        foreach (var tool in tools)
        {
            Console.WriteLine($"      - {tool.Name}");
        }

        // 2. 创建大模型客户端（OpenAI 兼容接口），并用 FunctionInvokingChatClient 包装以自动执行工具
        Console.WriteLine($"[2] 连接大模型 {LlmBaseUrl}（{Model}）...");
        var chatClient = new OpenAIClient(new System.ClientModel.ApiKeyCredential(ApiKey),
            new OpenAIClientOptions { Endpoint = new Uri(LlmBaseUrl) })
            .GetChatClient(Model)
            .AsIChatClient(); // 转为 IChatClient，供 FunctionInvokingChatClient 包装
        IChatClient ai = new FunctionInvokingChatClient(chatClient)
        {
            // 工具执行出错时把错误文本回传模型，而不是抛异常中断
            IncludeDetailedErrors = true,
        };

        // 3. 多轮对话循环
        var history = new List<ChatMessage>
        {
            new(ChatRole.System, "你是虚拟 PLC 仿真器的助手，可以通过 MCP 工具查看面板点位、读写 Y 线圈和 HR 保持寄存器。请用中文简洁回答，并说明你调用了哪些工具。"),
        };

        Console.WriteLine("[3] 就绪。输入问题回车发送（exit 退出）：");
        Console.WriteLine();
        while (Console.ReadLine() is { } raw && raw.Trim() is { } input && input.Length > 0 && !input.Equals("exit", StringComparison.OrdinalIgnoreCase))
        {
            history.Add(new ChatMessage(ChatRole.User, input));

            var options = new ChatOptions
            {
                Tools = [.. tools], // MCP 工具即为 AIFunction，直接传给模型
            };

            Console.Write("助手: ");
            try
            {
                var response = await ai.GetResponseAsync(history, options);
                history.AddMessages(response);
                Console.WriteLine(response.Text);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"调用失败：{ex.Message}");
                // 移除刚加的用户消息，避免失败内容污染上下文
                history.RemoveAt(history.Count - 1);
            }
            Console.WriteLine();
        }

        return 0;
    }
}
