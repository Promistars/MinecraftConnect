using System;
using System.IO;
using System.Linq;
using System.IO.MemoryMappedFiles;
using System.Security.Principal;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

[assembly: System.Reflection.AssemblyProduct("FriendsMC")]
[assembly: System.Reflection.AssemblyTitle("MC联机工具")]

partial class MinecraftConnect
{
    static readonly Uri Endpoint = new Uri("wss://mc.example.com/mc");
    static readonly string Profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FriendsMC", "MinecraftConnect", "friend.dat");
    static string token;
    static long retryDirectRouteAfter;
    static readonly SemaphoreSlim directSetup = new SemaphoreSlim(1, 1);
    static volatile bool directReady;

    static async Task<DirectTransport> DirectRoute()
    {
        if (!DirectTransport.Available || DateTime.UtcNow.Ticks < Interlocked.Read(ref retryDirectRouteAfter))
            return null;
        string dir = Path.Combine(Path.GetDirectoryName(Profile), "transport");
        DirectTransport link = null;
        await directSetup.WaitAsync();
        try
        {
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref retryDirectRouteAfter)) return null;
            if (!directReady)
            {
                if (!await DirectTransport.Reachable()) return null;
                bool existing = File.Exists(Path.Combine(dir, "device"));
                string pub = DirectTransport.Prepare(dir);
                if (existing) link = await DirectTransport.TryOpen(dir, token);
                if (link == null)
                {
                    using (var client = new ClientWebSocket())
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                        if (!await Authenticate(client, "SSHKEY " + token + " " + pub, timeout.Token))
                            return null;
                    link = await DirectTransport.TryOpen(dir, token);
                }
            }
            else link = await DirectTransport.TryOpen(dir, token);
            return link;
        }
        catch (Exception) { return null; }
        finally
        {
            directReady = link != null;
            if (!directReady && DateTime.UtcNow.Ticks >= Interlocked.Read(ref retryDirectRouteAfter))
            {
                Interlocked.Exchange(ref retryDirectRouteAfter, DateTime.UtcNow.AddSeconds(30).Ticks);
                Console.WriteLine("SSH 直连不可用，正在选择 ME Frp 线路。");
            }
            directSetup.Release();
        }
    }

    sealed class Route
    {
        public readonly string Name;
        public readonly Uri Address;
        public long RetryAfter;
        public double Score = -1;
        public bool Healthy;
        public Route(string name, string url) { Name = name; Address = new Uri(url); }
        public async Task<double> Ping(string key)
        {
            try { return await TimedSample(Address, key, 3); }
            catch (Exception) { return -1; }
        }
        public void Record(double ms)
        {
            Healthy = ms >= 0;
            if (!Healthy) return;
            Score = Score < 0 ? ms : Score * .45 + ms * .55;
        }
    }

    static readonly Route primaryRelay = new Route("线路一", "tcp://relay.example.com:25569");
    static readonly Route secondRelay = new Route("线路二", "tcp://relay2.example.com:25569");
    static readonly Route thirdRelay = new Route("线路三", "tcp://relay3.example.com:25569");
    static readonly Route[] routes = { primaryRelay, secondRelay, thirdRelay };
    static readonly object routeLock = new object();
    static Route preferred = primaryRelay;
    static Task firstCheck;
    static Task monitor;
    static long lastProbe;
    static int recheck;

    static string FormatPing(double ms)
    {
        return ms < 0 ? "未响应" : ms.ToString("F0") + " ms";
    }

    static async Task MeasureRoutes()
    {
        string key = token;
        double[] samples = await Task.WhenAll(routes.Select(r => r.Ping(key)));
        if (key != token) return;
        lock (routeLock)
        {
            bool first = routes.All(r => r.Score < 0);
            lastProbe = DateTime.UtcNow.Ticks;
            for (int i = 0; i < routes.Length; ++i) routes[i].Record(samples[i]);
            Route other = RankedRoutes().First();
            // Avoid changing routes on small differences or a single noisy sample.
            bool change = other.Healthy && other != preferred && (!preferred.Healthy ||
                Interlocked.Read(ref preferred.RetryAfter) > lastProbe ||
                other.Score + (first ? 0 : Math.Max(12, preferred.Score * .15)) < preferred.Score);
            if (change) preferred = other;
            if (first || change || !preferred.Healthy)
                Console.WriteLine("线路测速：{0}。{1}", String.Join("，", routes.Select((r,i) => r.Name + " " + FormatPing(samples[i]))),
                    preferred.Healthy ? "下次连接优先" + preferred.Name + "。" : "将尝试实际连接。");
        }
    }

    static async Task MonitorRoutes()
    {
        while (true)
        {
            await Task.Delay(45000);
            if (!directReady) await ProbeIfNeeded(true);
        }
    }

    static Task ProbeIfNeeded(bool periodic)
    {
        lock (routeLock)
        {
            if (firstCheck != null && !firstCheck.IsCompleted) return firstCheck;
            long elapsed = DateTime.UtcNow.Ticks - lastProbe;
            if (elapsed >= TimeSpan.FromSeconds(40).Ticks ||
                (!periodic && elapsed >= TimeSpan.FromSeconds(5).Ticks && recheck != 0))
            {
                Interlocked.Exchange(ref recheck, 0);
                firstCheck = MeasureRoutes();
            }
            if (monitor == null) monitor = MonitorRoutes();
            return firstCheck;
        }
    }

    static Route[] RankedRoutes()
    {
        long now = DateTime.UtcNow.Ticks;
        return routes.OrderBy(r => Interlocked.Read(ref r.RetryAfter) > now)
            .ThenByDescending(r => r.Healthy).ThenBy(r => r.Score).ToArray();
    }

    static async Task<FrpConnection> BestFrp()
    {
        if (TailPin.Length != 64) return null;
        await ProbeIfNeeded(false);
        Route[] order;
        lock (routeLock) order = RankedRoutes().OrderByDescending(r => r == preferred && r.Healthy).ToArray();
        foreach (Route route in order)
        {
            var link = await FrpConnection.Open(route, token);
            if (link != null)
            {
                lock (routeLock) preferred = route;
                return link;
            }
        }
        Console.WriteLine("三条 ME Frp 线路均不可用，正在切换到 Cloudflare。");
        return null;
    }

    sealed class FrpConnection : IDisposable
    {
        readonly TcpClient client = new TcpClient();
        public System.Net.Security.SslStream Stream;
        public string Name;

        public static async Task<FrpConnection> Open(Route route, string key)
        {
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref route.RetryAfter)) return null;
            var link = new FrpConnection { Name = route.Name };
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            try
            {
                using (deadline.Token.Register(link.client.Close))
                {
                    link.client.NoDelay = true;
                    await link.client.ConnectAsync(route.Address.DnsSafeHost, route.Address.Port);
                    link.Stream = new System.Net.Security.SslStream(link.client.GetStream(), false,
                        (sender, cert, chain, errors) => {
                            if (cert == null) return false;
                            using (var hash = SHA256.Create())
                                return BitConverter.ToString(hash.ComputeHash(cert.GetRawCertData())).Replace("-", "") == TailPin;
                        });
                    await link.Stream.AuthenticateAsClientAsync("mc-relay", null,
                        System.Security.Authentication.SslProtocols.Tls12, false);
                    byte[] request = Encoding.ASCII.GetBytes("OPEN " + key + "\n");
                    await link.Stream.WriteAsync(request, 0, request.Length, deadline.Token);
                    var reply = new byte[7];
                    for (int i = 0; i < reply.Length; i++)
                    {
                        if (await link.Stream.ReadAsync(reply, i, 1, deadline.Token) != 1) break;
                        if (reply[i] != 10) continue;
                        string status = Encoding.ASCII.GetString(reply, 0, i+1);
                        if (status == "OK\n") return link;
                        if (status == "DENIED\n") throw new UnauthorizedAccessException("设备凭证已失效。");
                        break;
                    }
                    throw new IOException(route.Name + "入口响应异常。");
                }
            }
            catch (UnauthorizedAccessException) { link.Dispose(); throw; }
            catch (Exception ex)
            {
                var cause = ex.GetBaseException();
                var socketError = cause as SocketException;
                bool timedOut = deadline.IsCancellationRequested || cause is TimeoutException ||
                    (socketError != null && socketError.SocketErrorCode == SocketError.TimedOut);
                link.Dispose();
                Interlocked.Exchange(ref route.RetryAfter, DateTime.UtcNow.AddSeconds(30).Ticks);
                Console.WriteLine(route.Name + (timedOut ? "连接超时，尝试下一条线路。" : "未连通，尝试下一条线路。"));
                return null;
            }
        }

        public void Dispose()
        {
            client.Close();
            if (Stream != null) Stream.Dispose();
        }
    }

    static bool ViaWebsite(string request)
    {
        using (var socket = new ClientWebSocket())
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            return Authenticate(socket, request, timeout.Token).GetAwaiter().GetResult();
    }

    static void Save(string name, string key, string code)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Profile));
        string tmp = Profile + "." + Guid.NewGuid().ToString("N");
        var data = Encoding.UTF8.GetBytes(name + "\n" + key + "\n" + code);
        byte[] encrypted = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
        using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            output.Write(encrypted, 0, encrypted.Length);
            output.Flush(true);
        }
        if (File.Exists(Profile)) File.Replace(tmp, Profile, null);
        else File.Move(tmp, Profile);
    }

    static async Task<bool> Authenticate(ClientWebSocket socket, string line, CancellationToken ct)
    {
        await socket.ConnectAsync(Endpoint, ct);
        await socket.SendAsync(new ArraySegment<byte>(Encoding.ASCII.GetBytes(line + "\n")), WebSocketMessageType.Binary, true, ct);
        byte[] buffer = new byte[16];
        int used = 0;
        while (used < buffer.Length)
        {
            var reply = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, used, buffer.Length - used), ct);
            if (reply.MessageType != WebSocketMessageType.Binary) throw new IOException("未收到邀请入口确认，请稍后重试。");
            used += reply.Count;
            if (used > 0 && buffer[used-1] == 10)
            {
                string result = Encoding.ASCII.GetString(buffer, 0, used);
                if (result == "OK\n") return true;
                if (result == "DENIED\n") return false;
                break;
            }
        }
        throw new IOException("入口响应异常。");
    }

    static void Register()
    {
        string[] account;
        if (File.Exists(Profile))
            account = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Profile), null, DataProtectionScope.CurrentUser)).Split('\n');
        else
        {
            Console.Write("请输入好友邀请码，或服主发给你的换机码：");
            string code = (Console.ReadLine() ?? "").Trim();
            Console.Write("请输入 PCL2 里使用的固定昵称（区分大小写）：");
            string name = (Console.ReadLine() ?? "").Trim();
            if (!Regex.IsMatch(code, @"\A(?:[A-Za-z0-9_-]{24}|MOVE-[A-Za-z0-9_-]{32})\z") || !Regex.IsMatch(name, @"\A[A-Za-z0-9_]{3,16}\z"))
                throw new IOException("请核对邀请码或换机码；昵称须为 3–16 位英文字母、数字或下划线。");
            byte[] bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            account = new string[] {name, BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(), code};
            Save(account[0], account[1], account[2]);
        }
        if (account.Length != 3) throw new IOException("本机联机凭证格式错误。");
        token = account[1];
        bool pending = account[2].Length > 0;
        bool moving = account[2].StartsWith("MOVE-", StringComparison.Ordinal) && account[2].Length == 37;
        string line = pending ? (moving ? "MOVE " : "CLAIM ") + account[2] + " " + account[0] + " " + token : "OPEN " + token;
        if (pending)
        {
            if (!ViaWebsite(line))
            {
                File.Delete(Profile);
                throw new IOException(moving ? "换机未获确认，请核对原昵称、换机码和有效期。" : "登记失败，请核对专属邀请码和昵称大小写。");
            }
            Save(account[0], token, "");
        }
        using (var direct = DirectRoute().GetAwaiter().GetResult())
        if (direct != null) Console.WriteLine("线路：SSH 直连");
        else using (var link = BestFrp().GetAwaiter().GetResult())
        {
            if (link == null && !ViaWebsite("OPEN " + token))
                throw new UnauthorizedAccessException("设备凭证已失效。");
            Console.WriteLine(link != null ? "线路：" + link.Name + " ME Frp" : "线路：Cloudflare 转发");
        }
        Console.WriteLine("已验证，请用此昵称进入游戏：" + account[0]);
    }

    static async Task ToServer(NetworkStream local, ClientWebSocket remote, CancellationToken token)
    {
        byte[] buffer = new byte[32768];
        int count;
        while ((count = await local.ReadAsync(buffer, 0, buffer.Length, token)) > 0)
            await remote.SendAsync(new ArraySegment<byte>(buffer, 0, count), WebSocketMessageType.Binary, true, token);
    }

    static async Task ToGame(NetworkStream local, ClientWebSocket remote, CancellationToken token)
    {
        byte[] buffer = new byte[32768];
        while (true)
        {
            var result = await remote.ReceiveAsync(new ArraySegment<byte>(buffer), token);
            if (result.MessageType == WebSocketMessageType.Close) return;
            if (result.MessageType != WebSocketMessageType.Binary) throw new IOException("入口返回了非游戏数据");
            await local.WriteAsync(buffer, 0, result.Count, token);
        }
    }

    static async Task Relay(TcpClient game)
    {
        string address = game.Client.LocalEndPoint.ToString();
        var session = System.Diagnostics.Stopwatch.StartNew();
        using (game)
        using (var socket = new ClientWebSocket())
        using (var stop = new CancellationTokenSource())
        {
            try
            {
                game.NoDelay = true;
                using (var direct = await DirectRoute())
                {
                    if (direct != null)
                    {
                        Console.WriteLine("本次连接：SSH 直连");
                        await direct.Relay(game.GetStream());
                        return;
                    }
                }
                using (var link = await BestFrp())
                {
                    if (link != null)
                    {
                        Console.WriteLine("本次连接：" + link.Name + " ME Frp");
                        var local = game.GetStream();
                        var duration = System.Diagnostics.Stopwatch.StartNew();
                        var send = local.CopyToAsync(link.Stream);
                        var receive = link.Stream.CopyToAsync(local);
                        var finished = await Task.WhenAny(send, receive);
                        if (duration.ElapsedMilliseconds >= 10000 || finished.IsFaulted)
                            Interlocked.Exchange(ref recheck, 1);
                        var other = finished == send ? receive : send;
                        if (other.IsCompleted)
                        {
                            await Task.WhenAll(send, receive);
                            return;
                        }
                        game.Close();
                        link.Dispose();
                        // The opposite read was pending when we closed its sockets.
                        try { await other; }
                        catch (ObjectDisposedException) { }
                        catch (IOException) { }
                        await finished;
                        return;
                    }
                }
                Console.WriteLine("本次连接：Cloudflare 转发");
                stop.CancelAfter(TimeSpan.FromSeconds(20));
                if (!await Authenticate(socket, "OPEN " + token, stop.Token))
                    throw new IOException("联机凭证已失效。");
                stop.CancelAfter(Timeout.Infinite);
                var stream = game.GetStream();
                var upload = ToServer(stream, socket, stop.Token);
                var download = ToGame(stream, socket, stop.Token);
                await Task.WhenAny(upload, download);
                stop.Cancel();
                socket.Abort();
                game.Close();
                try { await Task.WhenAll(upload, download); }
                catch (OperationCanceledException) { }
            }
            catch (Exception e) { Console.WriteLine("连接已结束：" + e.GetBaseException().Message); }
            finally
            {
                // Short server-list status queries are not play sessions.
                if (session.ElapsedMilliseconds >= 10000)
                    Console.WriteLine("联机工具仍在运行。重新加入时用原地址 {0}，按 C 可复制。无需重新安装或绑定。", address);
            }
        }
    }

    static string BoundToken()
    {
        if (!File.Exists(Profile)) throw new IOException("请先用普通联机工具绑定这台电脑。");
        var fields = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Profile), null, DataProtectionScope.CurrentUser)).Split('\n');
        if (fields.Length != 3 || fields[2] != "" || !Regex.IsMatch(fields[1], @"\A[0-9a-f]{64}\z"))
            throw new IOException("本机尚未完成绑定。");
        return fields[1];
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool FreeConsole();

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    static extern int MessageBoxW(IntPtr owner, string text, string caption, uint flags);

    static bool ConfirmBrowser(string digits)
    {
        const uint MB_YESNO = 0x04, MB_ICONWARNING = 0x30, MB_DEFBUTTON2 = 0x100,
                   MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
        string prompt = "请与原来打开的 https://mc.example.com/mc 页面核对这 6 位数字：\n\n" +
            digits + "\n\n只有你本人刚在该页面点击了授权，且数字完全一致，才点“是”。\n" +
            "数字不同、没有看到数字或请求来历不明，请点“否”。";
        return MessageBoxW(IntPtr.Zero, prompt, "Friends Server · 确认浏览器授权",
            MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2 | MB_SETFOREGROUND | MB_TOPMOST)
            == (int)System.Windows.Forms.DialogResult.Yes;
    }

    // The browser owns the session. Only send a challenge to the fixed service;
    // neither a destination URL nor credentials come from the protocol argument.
    static string PostAuthorization(string action, byte[] challenge, string key)
    {
        var request = (HttpWebRequest)WebRequest.Create("https://mc.example.com/mc?closet=" + action);
        request.Method = "POST";
        request.AllowAutoRedirect = false;
        request.ContentType = "text/plain; charset=us-ascii";
        request.ContentLength = challenge.Length;
        request.Timeout = request.ReadWriteTimeout = 15000;
        request.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
        using (var timeout = new CancellationTokenSource(15000))
        using (timeout.Token.Register(request.Abort))
        {
            using (var stream = request.GetRequestStream()) stream.Write(challenge, 0, challenge.Length);
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode == HttpStatusCode.NoContent) return null;
                if (action != "approve" || response.StatusCode != HttpStatusCode.OK)
                    throw new InvalidDataException();
                using (var stream = response.GetResponseStream())
                {
                    var digits = new byte[6];
                    for (int i = 0; i < digits.Length; ++i)
                    {
                        int b = stream.ReadByte();
                        if (b < '0' || b > '9') throw new InvalidDataException();
                        digits[i] = (byte)b;
                    }
                    if (stream.ReadByte() != -1) throw new InvalidDataException();
                    return Encoding.ASCII.GetString(digits);
                }
            }
        }
    }

    static void AuthorizeTab(string uri)
    {
        var match = Regex.Match(uri, @"\Afriendsmc-mc://authorize/([0-9a-f]{64})\z");
        if (!match.Success) throw new InvalidDataException();
        var challenge = Encoding.ASCII.GetBytes(match.Groups[1].Value);
        string key = BoundToken();
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        string digits = PostAuthorization("approve", challenge, key);
        if (digits != null)
            PostAuthorization(ConfirmBrowser(digits) ? "confirm" : "decline", challenge, key);
    }

    static void OpenBrowser(bool closet)
    {
        string key = BoundToken();
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(closet ? "https://mc.example.com/mc?closet=ticket" : "https://mc.example.com/mc?probe=ticket");
        request.Method = "POST";
        request.ContentLength = 0;
        request.AllowAutoRedirect = false;
        request.Timeout = 20000;
        request.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream()))
        {
            string ticket = reader.ReadToEnd();
            if (response.StatusCode != HttpStatusCode.OK || !Regex.IsMatch(ticket, @"\A[0-9a-f]{64}\z"))
                throw new IOException("未获得有效的一次性凭证。");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                (closet ? "https://mc.example.com/mc#closet=" : "https://mc.example.com/mc?probe=ui#") + ticket) { UseShellExecute = true });
        }
    }

    static void TestSsh()
    {
        try
        {
            Console.WriteLine("仅测试 SSH 直连 ssh.example.com:2222");
            DirectTransport.TestPort().GetAwaiter().GetResult();
            string key = BoundToken();
            string dir = Path.Combine(Path.GetDirectoryName(Profile), "transport");
            if (!DirectTransport.Available) throw new IOException("Windows 缺少 OpenSSH 客户端。");
            if (!File.Exists(Path.Combine(dir, "device")) || !File.Exists(Path.Combine(dir, "device.pub")))
                throw new IOException("此 Windows 用户尚无已登记的 SSH 设备密钥。");
            DirectTransport.Prepare(dir);
            using (var link = DirectTransport.TryOpen(dir, key, Console.WriteLine).GetAwaiter().GetResult())
            {
                if (link == null) throw new IOException("TCP 可达，但未完成 SSH 转发和联机入口验证。");
                Console.WriteLine("SSH 直连成功。服务器主机密钥、设备密钥和联机凭证均已验证。");
            }
        }
        catch (Exception ex) { Console.WriteLine("测试结束：" + ex.Message); Environment.ExitCode = 1; }
        Console.WriteLine("按回车关闭。");
        Console.ReadLine();
    }

    const string WebLaunchUri = "friendsmc-mc://launch/";
    const string PreviousWebLaunchUri = "friendsmc-legacy-mc://launch/";
    const string ClosetUri = "friendsmc-mc://closet/";

    static void InstallWebCopy(string current, string installed)
    {
        if (String.Equals(current, installed, StringComparison.OrdinalIgnoreCase)) return;
        if (File.Exists(installed))
        {
            try { if (System.Reflection.AssemblyName.GetAssemblyName(installed).Version >= Build) return; }
            catch (BadImageFormatException) { }
            // Replacing a running image can strand the old image in a ~RF*.TMP file.
            using (File.Open(installed, FileMode.Open, FileAccess.Write, FileShare.Read)) { }
        }
        string staged = Path.Combine(Path.GetDirectoryName(installed), Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(current, staged);
            if (File.Exists(installed)) File.Replace(staged, installed, null);
            else File.Move(staged, installed);
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }

    static void EnableWebLaunch()
    {
        string current = typeof(MinecraftConnect).Assembly.Location;
        string folder = Path.GetDirectoryName(Profile);
        string installed = Path.Combine(folder, "MinecraftConnect.exe");
        // Older launchers reject the new URI before consulting the update cache.
        // Keep the registered copy outside updates so it still checks for updates.
        try { InstallWebCopy(current, installed); }
        catch (Exception ex)
        {
            if (!File.Exists(installed) || !(ex is IOException || ex is UnauthorizedAccessException)) throw;
            // A parent waiting for this updated process can still lock the old EXE.
            installed = Path.Combine(folder, "MinecraftConnect-" + Build + ".exe");
            InstallWebCopy(current, installed);
        }
        using (var scheme = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\friendsmc-mc"))
        {
            scheme.SetValue("", "URL:FriendsMC 联机工具");
            scheme.SetValue("URL Protocol", "");
            using (var command = scheme.CreateSubKey(@"shell\open\command"))
                command.SetValue("", "\"" + installed + "\" --web-start \"%1\"");
        }

    }

    static void RegisterWebLaunch()
    {
        try { EnableWebLaunch(); }
        catch (Exception e) { Console.WriteLine("网页启动登记失败，仍可使用当前窗口联机：" + e.Message); }
    }

    static string InstanceName()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return @"Local\FriendsMC.MinecraftConnect." + identity.User.Value;
    }

    static TcpListener OpenGamePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 25565);
        listener.ExclusiveAddressUse = true;
        try { listener.Start(); return listener; }
        catch (SocketException ex)
        {
            listener.Stop();
            if (ex.SocketErrorCode != SocketError.AddressAlreadyInUse &&
                ex.SocketErrorCode != SocketError.AccessDenied) throw;
        }
        // Port zero reserves an available port in the same call that binds it.
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.ExclusiveAddressUse = true;
        listener.Start();
        return listener;
    }

    static void AddressKeys(string address, bool closeOnEnter)
    {
        Console.WriteLine("按 C 复制本次服务器地址，再到游戏中按 Ctrl+V 粘贴。");
        Console.WriteLine("按 L 把 Friends Server 保存到当前 PCL 实例的多人游戏列表。");
        Console.WriteLine("按 K 打开皮肤衣柜。");
        Console.WriteLine("按 P 关联已有 PCL2、检查模组并启动。按 R 重选或取消联动。");
        Console.WriteLine("按 I 查看安装指引。服主已配置整合包时按 M 导出。");
        if (closeOnEnter) Console.WriteLine("按回车关闭此提示窗口。");
        if (Console.IsInputRedirected)
        {
            if (closeOnEnter) Console.ReadLine();
            return;
        }

        // Windows clipboard access requires an STA thread. Keep it separate from game traffic.
        var keyboard = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    var key = Console.ReadKey(true);
                    if (closeOnEnter && key.Key == ConsoleKey.Enter) return;
                    if (key.Key == ConsoleKey.L) {
                        Pcl.SaveSelectedServer(address);
                        continue;
                    }
                    if (key.Key == ConsoleKey.M) {
                        try { Pcl.Export(); } catch(Exception ex) {Console.WriteLine("导出失败："+ex.Message);}
                        continue;
                    }
                    if (key.Key == ConsoleKey.P || key.Key == ConsoleKey.R || key.Key == ConsoleKey.I) {
                        if(closeOnEnter) Console.WriteLine("请回到原联机窗口进行 PCL 联动。");
                        else Pcl.Start(address,key.Key == ConsoleKey.R,key.Key == ConsoleKey.I);
                        continue;
                    }
                    if (key.Key == ConsoleKey.K)
                    {
                        try { OpenBrowser(true); }
                        catch (Exception ex) { Console.WriteLine("衣柜授权失败：" + ex.Message); }
                        continue;
                    }
                    if (key.KeyChar != 'c' && key.KeyChar != 'C') continue;
                    try
                    {
                        System.Windows.Forms.Clipboard.SetText(address);
                        Console.WriteLine("已复制：" + address);
                    }
                    catch (System.Runtime.InteropServices.ExternalException)
                    {
                        Console.WriteLine("剪贴板暂不可用，请再按 C，或手动复制：" + address);
                    }
                }
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
        });
        keyboard.IsBackground = true;
        keyboard.SetApartmentState(ApartmentState.STA);
        keyboard.Start();
        if (closeOnEnter) keyboard.Join();
    }

    static void ShowRunningInstance(string name)
    {
        int port = 0;
        try
        {
            using (var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read))
            using (var view = map.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read))
                port = view.ReadInt32(0);
        }
        catch (FileNotFoundException) { } // The first process is still starting or closing.
        if (port > 0 && port <= 65535)
        {
            RegisterWebLaunch();
            string address = new IPEndPoint(IPAddress.Loopback, port).ToString();
            Console.WriteLine("联机工具已开启并完成验证，直接进服即可。服务器地址：" + address);
            AddressKeys(address, true);
            return;
        }
        Console.WriteLine("联机工具正在启动或退出。请查看原窗口，显示服务器地址后即可进服。");
        Console.WriteLine("按回车关闭此提示窗口。");
        Console.ReadLine();
    }

    static void RunInstance()
    {
        string name = InstanceName();
        using (var mutex = new Mutex(false, name))
        {
            bool owner;
            try { owner = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { owner = true; }
            if (!owner) { ShowRunningInstance(name + ".port"); return; }
            try
            {
                using (var map = MemoryMappedFile.CreateOrOpen(name + ".port", sizeof(int)))
                using (var status = map.CreateViewAccessor())
                {
                    status.Write(0, 0);
                    var listener = OpenGamePort();
                    try { RunGame(listener, status); }
                    finally { status.Write(0, 0); listener.Stop(); }
                }
            }
            finally { mutex.ReleaseMutex(); }
        }
    }

    static void RunGame(TcpListener listener, MemoryMappedViewAccessor status)
    {
        try { Register(); }
        catch (UnauthorizedAccessException)
        {
            Console.WriteLine("设备验证已失效。若要用邀请码或换机码重新绑定，输入 REBIND；直接回车退出。");
            if (Console.ReadLine() != "REBIND") return;
            File.Delete(Profile);
            Register();
        }
        status.Write(0, ((IPEndPoint)listener.LocalEndpoint).Port);
        RegisterWebLaunch();
        Console.WriteLine("打开 Minecraft Java 版 26.4 → 多人游戏 → Friends Server。");
        Console.WriteLine("列表里没看到？按 L 保存，或按 C 复制地址后手动添加服务器。");
        string address = listener.LocalEndpoint.ToString();
        Console.WriteLine("服务器地址：" + address);
        Console.WriteLine("退回游戏菜单后可直接重新加入。保持此窗口开启，地址不变。");
        AddressKeys(address, false);
        if (Pcl.Enabled && !Console.IsInputRedirected) Pcl.Start(address,false);
        while (true) { var connection = listener.AcceptTcpClient(); Relay(connection).ConfigureAwait(false); }
    }

    static void Main(string[] args)
    {
#if !ME_TEST && !TAIL_TEST && !SSH_TEST
        bool fromWebsite = args.Length > 0 && args[0] == "--web-start";
        if (fromWebsite && (args.Length != 2 ||
            (args[1] != WebLaunchUri && args[1] != PreviousWebLaunchUri && args[1] != ClosetUri)))
        {
            // Never enter the game launcher, update loop, or browser on this path.
            FreeConsole();
            try
            {
                if (args.Length != 2) throw new InvalidDataException();
                AuthorizeTab(args[1]);
            }
            catch (Exception) { Environment.ExitCode = 1; }
            return;
        }
#endif
        Console.OutputEncoding = Encoding.UTF8;
        Console.Title = "Friends Server · Minecraft 联机";
#if ME_TEST
        TestMeFrp();
#elif TAIL_TEST
        TestTailnet();
#elif SSH_TEST
        TestSsh();
#else
        try
        {
            if (fromWebsite && args[1] == ClosetUri)
            {
                if (!IsUpdateCopy() && StartCached("--web-start " + ClosetUri)) return;
                OpenBrowser(true);
                return;
            }
            if (Array.IndexOf(args, "--ssh-test") >= 0) { TestSsh(); return; }
            if (Array.IndexOf(args, "--p2p") >= 0 || Path.GetFileNameWithoutExtension(
                typeof(MinecraftConnect).Assembly.Location).StartsWith("MinecraftP2PTest", StringComparison.OrdinalIgnoreCase))
            {
                OpenBrowser(false);
                return;
            }
            if (!StartUpdated(fromWebsite)) RunInstance();
        }
        catch (Exception e)
        {
            Console.WriteLine("无法启动本地联机入口：" + e.Message);
            Console.WriteLine("按回车退出。");
            Console.ReadLine();
        }
#endif
    }
}
