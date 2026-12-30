using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Opc.Ua;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.OpcUa;

/// <summary>
/// OPC UA 通道（<see cref="ICommChannel"/> 实现）：以 SecurityPolicy None + 匿名方式启动
/// opc.tcp 服务器（上位机作为客户端接入），地址空间约定见 <see cref="OpcUaAddressSpace"/>；
/// 后台按 <see cref="OpcUaChannelOptions.SyncIntervalMs"/> 将数据区变化同步到节点并推送订阅。
/// 端口占用等启动失败抛异常（启动失败语义由 App 层转为提示文本）。
/// </summary>
public sealed class OpcUaChannel : ICommChannel
{
    private readonly PlcDataStore _store;
    private readonly OpcUaChannelOptions _options;
    private OpcUaServer? _server;
    private CancellationTokenSource? _cts;
    private Task? _syncLoop;

    /// <summary>注入数据区与通道参数。</summary>
    public OpcUaChannel(PlcDataStore store, OpcUaChannelOptions options)
    {
        _store = store;
        _options = options;
    }

    /// <summary>服务运行中。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>监听端口。</summary>
    public int Port => _options.Port;

    /// <summary>当前上位机会话数。</summary>
    public int SessionCount => _server?.SessionCount ?? 0;

    /// <summary>累计成功写入次数。</summary>
    public int WriteCount => _server?.NodeManager?.WriteCount ?? 0;

    /// <summary>累计写入被拒次数（只读区/类型不符）。</summary>
    public int WriteErrorCount => _server?.NodeManager?.WriteErrorCount ?? 0;

    /// <summary>客户端接入地址。</summary>
    public string EndpointUrl => $"opc.tcp://{Host}:{_options.Port}";

    private string Host => _options.ListenLocalOnly ? "127.0.0.1" : "0.0.0.0";

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("OpcUaChannel 已在运行");
        }

        ApplicationConfiguration config = BuildConfiguration();
        EnsureApplicationCertificate(config);
        await config.ValidateAsync(ApplicationType.Server);
        // 仅开放 SecurityPolicy None + 匿名，无证书信任链交互；校验器全部接受仅作防御兜底
        config.CertificateValidator.CertificateValidation += (_, e) => e.Accept = true;

        var server = new OpcUaServer(_store, _options.Areas);
        try
        {
            await server.StartAsync(config, ct);
        }
        catch
        {
            server.Dispose();
            throw;
        }

        _server = server;
        IsRunning = true;
        // 后台同步循环链接外部 ct：调用方取消即终止循环，与 ICommChannel 契约一致（同 MqttChannel）
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _syncLoop = Task.Run(() => SyncLoopAsync(_cts.Token));
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }
        IsRunning = false;
        _cts!.Cancel();
        try
        {
            if (_syncLoop is not null)
            {
                await _syncLoop;
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        _cts.Dispose();
        _cts = null;
        _syncLoop = null;
        OpcUaServer? server = _server;
        _server = null;
        if (server is not null)
        {
            try
            {
                await server.StopAsync();
            }
            catch (Exception)
            {
                // 停止异常不影响释放
            }
            server.Dispose();
        }
    }

    /// <summary>数据区 → 节点值同步循环；同步失败（如正在停止）跳过本轮。</summary>
    private async Task SyncLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(20, _options.SyncIntervalMs)));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                _server?.NodeManager?.SyncFromStore();
            }
            catch (Exception)
            {
                // 停止竞态或地址空间未就绪：跳过本轮
            }
        }
    }

    /// <summary>
    /// 应用证书引导：参考栈即使仅开放 SecurityPolicy None，CreateSession 也会用应用证书校验接入域名，
    /// 缺证书直接 BadUnexpectedError。故在 PKI own 存储（certs/ + private/ 子目录结构）查找或自签一张
    /// CN=PLCSimulator 证书（RSA2048/SHA256/EKU serverAuth，SAN 含主机名与 urn），复用直至过期或主机名变化。
    /// </summary>
    private void EnsureApplicationCertificate(ApplicationConfiguration config)
    {
        const string subject = "CN=PLCSimulator";
        string host = Dns.GetHostName();
        string ownDir = Path.Combine(
            _options.PkiRootPath
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCSimulator", "OpcUa"),
            "own");
        string certsDir = Path.Combine(ownDir, "certs");
        string privateDir = Path.Combine(ownDir, "private");
        Directory.CreateDirectory(certsDir);
        Directory.CreateDirectory(privateDir);

        foreach (string der in Directory.GetFiles(certsDir, "*.der"))
        {
            try
            {
                using X509Certificate2 existing = X509CertificateLoader.LoadCertificateFromFile(der);
                if (existing.Thumbprint is null
                    || !X509Utils.CompareDistinguishedName(subject, existing.Subject)
                    || existing.NotAfter <= DateTime.UtcNow.AddDays(30)
                    || !X509Utils.GetDomainsFromCertificate(existing)
                        .Any(d => string.Equals(d, host, StringComparison.OrdinalIgnoreCase))
                    || !File.Exists(Path.Combine(privateDir, existing.Thumbprint + ".pfx")))
                {
                    continue;
                }
                config.SecurityConfiguration.ApplicationCertificate.Thumbprint = existing.Thumbprint;
                return;
            }
            catch (Exception)
            {
                // 损坏/不可读条目跳过
            }
        }

        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true)); // serverAuth
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(host);
        san.AddDnsName(Environment.MachineName);
        san.AddUri(new Uri("urn:PLCSimulator"));
        request.CertificateExtensions.Add(san.Build());
        using X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(2));
        File.WriteAllBytes(Path.Combine(privateDir, certificate.Thumbprint + ".pfx"),
            certificate.Export(X509ContentType.Pfx, ""));
        File.WriteAllBytes(Path.Combine(certsDir, certificate.Thumbprint + ".der"), certificate.RawData);
        config.SecurityConfiguration.ApplicationCertificate.Thumbprint = certificate.Thumbprint;
    }

    private ApplicationConfiguration BuildConfiguration()
    {
        string pkiRoot = _options.PkiRootPath
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCSimulator", "OpcUa");
        return new ApplicationConfiguration
        {
            ApplicationName = "PLCSimulator",
            ApplicationUri = "urn:PLCSimulator",
            ApplicationType = ApplicationType.Server,
            ServerConfiguration = new ServerConfiguration
            {
                BaseAddresses = new StringCollection { EndpointUrl },
                SecurityPolicies = new ServerSecurityPolicyCollection
                {
                    new ServerSecurityPolicy
                    {
                        SecurityMode = MessageSecurityMode.None,
                        SecurityPolicyUri = SecurityPolicies.None,
                    },
                },
                UserTokenPolicies = new UserTokenPolicyCollection
                {
                    new UserTokenPolicy { PolicyId = "anonymous", TokenType = UserTokenType.Anonymous },
                },
                MaxSessionCount = 16,
                ServerCapabilities = new StringCollection { "PLCSimulator" },
            },
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pkiRoot, "own"),
                    SubjectName = "CN=PLCSimulator",
                },
                TrustedPeerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pkiRoot, "trusted"),
                },
                TrustedIssuerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pkiRoot, "issuer"),
                },
                RejectedCertificateStore = new CertificateStoreIdentifier
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pkiRoot, "rejected"),
                },
            },
            TransportConfigurations = new TransportConfigurationCollection(),
            TransportQuotas = new TransportQuotas { OperationTimeout = 15000 },
        };
    }
}
