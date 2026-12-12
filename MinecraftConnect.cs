using System;
using System.IO;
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
    // A failed route is retried on a subsequent game connection.
    static long retryPrimaryAfter;

    sealed class PrimaryConnection : IDisposable
    {
        readonly TcpClient client = new TcpClient();
        public System.Net.Security.SslStream Stream;

        public static async Task<PrimaryConnection> Open(string key)
        {
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref retryPrimaryAfter)) return null;
            var link = new PrimaryConnection();
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            try
            {
                using (deadline.Token.Register(link.client.Close))
                {
                    link.client.NoDelay = true;
                    await link.client.ConnectAsync("relay.example.com", 25569);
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
                    throw new IOException("主入口响应异常。");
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
                Interlocked.Exchange(ref retryPrimaryAfter, DateTime.UtcNow.AddSeconds(30).Ticks);
                Console.WriteLine(timedOut ? "主线路连接超时，正在切换到 Cloudflare" :
                    "主线路未连通，尝试 Cloudflare：" + cause.Message);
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
        using (var link = PrimaryConnection.Open(token).GetAwaiter().GetResult())
        {
            if (link == null && !ViaWebsite("OPEN " + token))
                throw new UnauthorizedAccessException("设备凭证已失效。");
            Console.WriteLine(link != null ? "线路：主 ME Frp" : "线路：Cloudflare 转发");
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
        using (game)
        using (var socket = new ClientWebSocket())
        using (var stop = new CancellationTokenSource())
        {
            try
            {
                game.NoDelay = true;
                using (var link = await PrimaryConnection.Open(token))
                {
                    if (link != null)
                    {
                        Console.WriteLine("本次连接：主 ME Frp");
                        var local = game.GetStream();
                        var send = local.CopyToAsync(link.Stream);
                        var receive = link.Stream.CopyToAsync(local);
                        var finished = await Task.WhenAny(send, receive);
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

    static void StartProbe()
    {
        string key = BoundToken();
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create("https://mc.example.com/mc?probe=ticket");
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
                throw new IOException("测速握手未获得有效的一次性凭证。");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://mc.example.com/mc?probe=ui#" + ticket) { UseShellExecute = true });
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

    static void EnableWebLaunch()
    {
        string current = typeof(MinecraftConnect).Assembly.Location;
        string folder = Path.GetDirectoryName(Profile);
        string installed = Path.Combine(folder, "MinecraftConnect.exe");
        if (!String.Equals(current, installed, StringComparison.OrdinalIgnoreCase))
        {
            string staged = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(current, staged);
                if (File.Exists(installed)) File.Replace(staged, installed, null);
                else File.Move(staged, installed);
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }
        using (var scheme = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\friendsmc-mc"))
        {
            scheme.SetValue("", "URL:FriendsMC 联机工具");
            scheme.SetValue("URL Protocol", "");
            using (var command = scheme.CreateSubKey(@"shell\open\command"))
                command.SetValue("", "\"" + installed + "\" --web-start \"%1\"");
        }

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
        try { EnableWebLaunch(); }
        catch (Exception e) { Console.WriteLine("网页启动登记失败，仍可使用当前窗口联机：" + e.Message); }
        Console.WriteLine("打开 Minecraft Java 版 26.4 → 多人游戏 → 直接连接");
        string address = listener.LocalEndpoint.ToString();
        Console.WriteLine("服务器地址：" + address);
        Console.WriteLine("游玩期间保持此窗口开启，结束后关闭即可。");
        AddressKeys(address, false);
        while (true) { var connection = listener.AcceptTcpClient(); Relay(connection).ConfigureAwait(false); }
    }

    static void Main(string[] args)
    {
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
            bool fromWebsite = args.Length > 0 && args[0] == "--web-start";
            if (fromWebsite && (args.Length != 2 || (args[1] != WebLaunchUri && args[1] != PreviousWebLaunchUri))) return;
            if (Array.IndexOf(args, "--ssh-test") >= 0) { TestSsh(); return; }
            if (Array.IndexOf(args, "--p2p") >= 0 || Path.GetFileNameWithoutExtension(
                typeof(MinecraftConnect).Assembly.Location).StartsWith("MinecraftP2PTest", StringComparison.OrdinalIgnoreCase))
            {
                StartProbe();
                return;
            }
            RunInstance();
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
