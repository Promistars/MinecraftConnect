using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

partial class MinecraftConnect
{
    sealed class ProbeWire
    {
        public Stream Stream, Input;
        public ClientWebSocket Socket;
        public CancellationToken Stop;
        public async Task Send(byte[] data)
        {
            if (Socket != null) await Socket.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, Stop);
            else
            {
                await (Input ?? Stream).WriteAsync(data, 0, data.Length, Stop);
                if (Input != null) await Input.FlushAsync();
            }
        }

        public async Task<byte[]> Read(int length)
        {
            byte[] data = new byte[length];
            int pos = 0;
            while (pos < length)
            {
                int n;
                if (Socket == null) n = await Stream.ReadAsync(data, pos, length-pos, Stop);
                else
                {
                    var part = await Socket.ReceiveAsync(new ArraySegment<byte>(data,pos,length-pos), Stop);
                    if (part.MessageType != WebSocketMessageType.Binary) throw new IOException("连接已关闭");
                    n = part.Count;
                }
                if (n == 0) throw new IOException("没有收到完整回包");
                pos += n;
            }
            return data;
        }
    }

    static async Task<double> GamePing(ProbeWire wire)
    {
        // Status handshake for protocol 778, followed by a status request.
        await wire.Send(new byte[]{16,0,138,6,9,108,111,99,97,108,104,111,115,116,99,221,1,1,0});
        int size = 0;
        for (int shift = 0; shift < 21; shift += 7)
        {
            int b = (await wire.Read(1))[0];
            size |= (b & 127) << shift;
            if (b < 128) break;
            if (shift == 14) throw new IOException("状态包太大");
        }
        if (size < 2 || (await wire.Read(size))[0] != 0) throw new IOException("无效游戏状态");
        var ping = new byte[10];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(ping);
        ping[0] = 9; ping[1] = 1;
        var watch = Stopwatch.StartNew();
        await wire.Send(ping);
        if (!ping.SequenceEqual(await wire.Read(ping.Length))) throw new IOException("Ping 回包不匹配");
        return watch.Elapsed.TotalMilliseconds;
    }

    static async Task<double> Sample(Uri target, string key)
    {
        return await TimedSample(target, key, 12);
    }

    static async Task<double> TimedSample(Uri target, string key, int seconds)
    {
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
        {
            var wire = new ProbeWire {Stop=timeout.Token};
            if (target == null)
            {
                using (var ws = new ClientWebSocket())
                {
                    wire.Socket = ws;
                    if (!await Authenticate(ws, "OPEN " + key, timeout.Token)) throw new IOException("设备凭证失效");
                    return await GamePing(wire);
                }
            }
            using (var tcp = new TcpClient())
            using (timeout.Token.Register(tcp.Close))
            {
                await tcp.ConnectAsync(target.DnsSafeHost, target.Port);
                tcp.NoDelay = true;
                using (var tls = new SslStream(tcp.GetStream(), false, (sender, cert, chain, errors) => {
                    if (cert == null) return false;
                    using (var hash = SHA256.Create())
                        return BitConverter.ToString(hash.ComputeHash(cert.GetRawCertData())).Replace("-", "") == TailPin;
                }))
                {
                    await tls.AuthenticateAsClientAsync("mc.example.com", null, SslProtocols.Tls12, false);
                    wire.Stream = tls;
                    await wire.Send(Encoding.ASCII.GetBytes("OPEN " + key + "\n"));
                    if (Encoding.ASCII.GetString(await wire.Read(3)) != "OK\n") throw new IOException("设备验证失败");
                    return await GamePing(wire);
                }
            }
        }
    }

    static void TestMeFrp()
    {
        try
        {
            string key = BoundToken();
            Console.Write("输入 ME Frp 公网地址（域名:端口），直接回车可只测 Cloudflare：");
            string address = (Console.ReadLine() ?? "").Trim();
            Uri target = null;
            if (address.Length != 0 && (!Uri.TryCreate("tcp://" + address, UriKind.Absolute, out target) ||
                target.Port < 1 || target.UserInfo.Length != 0 || target.AbsolutePath != "/" ||
                target.Query.Length != 0 || target.Fragment.Length != 0)) throw new IOException("地址格式错误");
            var names = new [] {"Cloudflare", "ME Frp"};
            var values = new [] {new List<double>(), new List<double>()};
            int routes = target == null ? 1 : 2;
            for (int round=0; round<12; round++)
            {
                for (int i=0; i<routes; i++)
                {
                    int route = (round+i)%routes;
                    try {
                        double ms = Sample(route == 0 ? null : target,key).GetAwaiter().GetResult();
                        values[route].Add(ms);
                        Console.WriteLine("{0} 第 {1} 次：{2:F1} ms", names[route],round+1,ms);
                    } catch (Exception ex) { Console.WriteLine("{0} 第 {1} 次失败：{2}",names[route],round+1,ex.GetBaseException().Message); }
                }
            }
            for (int i=0; i<routes; i++)
            {
                values[i].Sort();
                int n=values[i].Count;
                Console.WriteLine("{0} 成功 {1}/12", names[i],n);
                if(n>0) Console.WriteLine("中位数 {0:F1} ms，P95 {1:F1} ms", (values[i][(n-1)/2]+values[i][n/2])/2,values[i][(int)Math.Ceiling(n*.95)-1]);
            }
        }
        catch(Exception ex) { Console.WriteLine("测试结束：" + ex.Message); }
        Console.WriteLine("按回车关闭。"); Console.ReadLine();
    }
}
