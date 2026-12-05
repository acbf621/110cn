using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DNF100.CloudLauncher;
using DNF100.Updates;

namespace DNF110.CloudLauncher;

public sealed record Server110Info(
    string Service,
    string Version,
    string Profile,
    bool AdapterReady,
    string Notice,
    string Transport,
    string? ChannelHost,
    int? ChannelPort);

public sealed record Login110Session(string Token, DateTimeOffset ExpiresUtc, string AccountMid);

public sealed record Launch110Grant(
    string Profile,
    string AccountMid,
    uint Uin,
    string NativeTokenHex,
    string Transport,
    string ChannelHost,
    int ChannelPort,
    DateTimeOffset ExpiresUtc);

internal sealed record GatewayError(string Code, string Message);

/// <summary>
/// 110CN 云服网关客户端（HTTPS + 证书 SHA-256 指纹锁定 + 账号注册/登录/直连票据签发 + 资源自动更新）。
/// </summary>
public sealed class Cloud110Client : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient http;
    private readonly string certificatePin;

    public Cloud110Client(string serverUrl, string certificateSha256)
    {
        string normalizedUrl = Launcher110Settings.NormalizeServerUrl(serverUrl);
        certificatePin = Launcher110Settings.NormalizeFingerprint(certificateSha256);
        if (certificatePin.Length is not (0 or 64))
            throw new ArgumentException("证书 SHA-256 指纹须为空（使用系统受信证书）或 64 位十六进制字符。");

        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) => IsCertificateTrusted(cert, errors, certificatePin)
        };
        http = new HttpClient(handler)
        {
            BaseAddress = new Uri(normalizedUrl + "/"),
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public static bool IsCertificateTrusted(X509Certificate2? certificate, SslPolicyErrors errors, string expectedPin)
    {
        if (certificate is null) return false;
        if (!string.IsNullOrEmpty(expectedPin))
        {
            string actual = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
            return CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actual),
                Convert.FromHexString(expectedPin));
        }
        return errors == SslPolicyErrors.None;
    }

    public async Task<Server110Info> GetInfoAsync(CancellationToken token = default)
    {
        using var response = await http.GetAsync("api/v1/info", token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        var info = await response.Content.ReadFromJsonAsync<Server110Info>(Json, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("网关返回空的服务信息。");
        if (info.Profile != UpdateRules.Profile110 || info.Transport != "native-c1-direct-v1")
            throw new InvalidOperationException($"服务器档案不匹配（期望 {UpdateRules.Profile110}/native-c1-direct-v1，实际 {info.Profile}/{info.Transport}）。");
        return info;
    }

    public async Task<string> RegisterAsync(string account, string password, CancellationToken token = default)
    {
        using var response = await http.PostAsJsonAsync("api/v1/register", new { account, password }, Json, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false), cancellationToken: token).ConfigureAwait(false);
        string registered = doc.RootElement.TryGetProperty("account", out var acc) ? acc.GetString() ?? account : account;
        return $"注册成功：{registered}，现在可以点击“开始游戏”";
    }

    public async Task<Login110Session> LoginAsync(string account, string password, CancellationToken token = default)
    {
        using var response = await http.PostAsJsonAsync("api/v1/login", new { account, password }, Json, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<Login110Session>(Json, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("登录返回数据为空。");
    }

    public async Task<Launch110Grant> RequestLaunchAsync(string sessionToken, CancellationToken token = default)
    {
        using var response = await http.PostAsJsonAsync("api/v1/launch", new { token = sessionToken }, Json, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        var grant = await response.Content.ReadFromJsonAsync<Launch110Grant>(Json, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("未获取到游戏启动票据。");
        if (grant.Profile != UpdateRules.Profile110 || grant.Transport != "native-c1-direct-v1")
            throw new InvalidOperationException("服务端未启用 110CN 原生直连模式。");
        if (grant.Uin == 0 || string.IsNullOrWhiteSpace(grant.ChannelHost) || grant.ChannelPort is < 1 or > 65535
            || grant.NativeTokenHex?.Length != 32)
            throw new InvalidOperationException("服务端签发的 110CN 直连票据无效。");
        return grant;
    }

    public async Task LogoutBestEffortAsync(string sessionToken)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionToken);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await http.SendAsync(req, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // 最佳努力吊销会话，不影响启动
        }
    }

    public async Task<string> CheckAndApplyUpdatesAsync(string clientDirectory, IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        var updater = new ClientUpdater(
            http,
            clientDirectory,
            ensureIdle: () =>
            {
                if (TclsSharedMemoryLauncher.IsClientRunning(clientDirectory))
                    throw new InvalidOperationException("游戏正在运行中，请先关闭 DNF.exe 再检查或安装更新。");
            },
            expectedProfile: UpdateRules.Profile110,
            stateFolderName: ".dnf110-updates");

        using var lease = updater.Acquire();
        try
        {
            return await updater.UpdateAsync(progress, token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null)
        {
            int code = (int)ex.StatusCode.Value;
            throw new InvalidOperationException(code == 503
                ? "更新服务暂时不可用（HTTP 503），请稍后重试或取消勾选“启动前自动检查更新”后再登录。"
                : $"检查客户端更新失败（HTTP {code}），请稍后重试或联系服主。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("无法连接云服更新接口，请检查网络与服务器地址。", ex);
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode) return;
        string? message = null;
        try
        {
            var err = await response.Content.ReadFromJsonAsync<GatewayError>(Json, token).ConfigureAwait(false);
            message = err?.Message;
        }
        catch { }
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
            ? $"服务器返回错误（HTTP {(int)response.StatusCode}）"
            : message);
    }

    public void Dispose() => http.Dispose();
}
