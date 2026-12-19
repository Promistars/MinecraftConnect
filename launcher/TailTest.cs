using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

partial class MinecraftConnect
{
    const string TailPin = "REPLACE_WITH_CERTIFICATE_SHA256";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 8388608 };

    static string TailCli(string arguments, int timeout)
    {
        string programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string cli = Path.Combine(programFiles, "Tailscale", "tailscale.exe");
        if (!File.Exists(cli)) throw new IOException("请先安装并登录 Windows 版 Tailscale：https://tailscale.com/download/windows");
        using (var p = Process.Start(new ProcessStartInfo(cli, arguments) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
        {
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeout)) { p.Kill(); throw new IOException("Tailscale 命令超时。"); }
            string result = stdout.Result;
            if (p.ExitCode != 0) throw new IOException("Tailscale 命令失败。" + (arguments.StartsWith("ping ") ? result : "") + stderr.Result);
            return result;
        }
    }

    static Dictionary<string,string> EnrollTail(string key, string id)
    {
        var req = (HttpWebRequest)WebRequest.Create("https://mc.example.com/mc?probe=tail-bind");
        req.Method = "POST";
        req.AllowAutoRedirect = false;
        req.Timeout = 20000;
        req.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
        byte[] data = Encoding.UTF8.GetBytes(id);
        req.ContentLength = data.Length;
        using (var stream = req.GetRequestStream()) stream.Write(data, 0, data.Length);
        using (var res = req.GetResponse())
        using (var reader = new StreamReader(res.GetResponseStream()))
            return Json.Deserialize<Dictionary<string,string>>(reader.ReadToEnd());
    }

    static void CheckTailGate(IPAddress ip, string key)
    {
        using (var tcp = new TcpClient())
        {
            if (!tcp.ConnectAsync(ip, 25565).Wait(10000)) throw new TimeoutException("游戏验证入口连接超时。");
            tcp.ReceiveTimeout = tcp.SendTimeout = 10000;
            using (var tls = new SslStream(tcp.GetStream(), false, (sender, cert, chain, errors) => {
                if (cert == null) return false;
                using (var hash = SHA256.Create())
                    return BitConverter.ToString(hash.ComputeHash(cert.GetRawCertData())).Replace("-", "") == TailPin;
            }))
            {
                tls.AuthenticateAsClient("mc.example.com", null, SslProtocols.Tls12, false);
                byte[] line = Encoding.ASCII.GetBytes("OPEN " + key + "\n");
                tls.Write(line, 0, line.Length);
                if (tls.ReadByte() != 'O' || tls.ReadByte() != 'K' || tls.ReadByte() != '\n')
                    throw new IOException("联机凭证验证未通过。");
            }
        }
    }

    static void TestTailnet()
    {
        try
        {
            Console.WriteLine("热点测试 · Tailscale。请先关闭学校 VPN。");
            string key = BoundToken();
            var status = Json.Deserialize<Dictionary<string,object>>(TailCli("status --json", 12000));
            if ((string)status["BackendState"] != "Running") throw new IOException("请先登录并连接 Tailscale。");
            string id = (string)((Dictionary<string,object>)status["Self"])["ID"];
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var server = EnrollTail(key, id);
            if (server["state"] != "Running" && server["login"] != "")
            {
                Uri url;
                if (!Uri.TryCreate(server["login"], UriKind.Absolute, out url) || url.Scheme != "https" ||
                    url.Host != "login.tailscale.com") throw new IOException("服务端登录地址未通过校验。");
                Console.WriteLine("本机已绑定。按回车打开 Tailscale 官方网页，将 mc.example.com 加入这台电脑所在的网络。");
                Console.ReadLine();
                Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
                Console.WriteLine("完成网页授权后按回车继续。");
                Console.ReadLine();
                server = EnrollTail(key, id);
            }
            IPAddress ip;
            if (server["state"] != "Running" || !IPAddress.TryParse(server["ip"], out ip))
                throw new IOException("服务端尚未就绪（" + server["state"] + "）。完成 Tailscale 授权后重新打开本工具。");
            Console.WriteLine("开始测量。via DERP 表示中继，via peer-relay 表示设备中继，via IP:端口 表示直连。");
            string samples = TailCli("ping --until-direct=false --c=8 --timeout=3s " + ip, 45000);
            Console.Write(samples);
            CheckTailGate(ip, key);
            Console.WriteLine("游戏验证入口已通过：本机 Tailscale 身份、服务器证书和现有设备凭证均已验证。");
        }
        catch (WebException ex) {
            var response = ex.Response as HttpWebResponse;
            if (response != null && response.StatusCode == HttpStatusCode.Conflict) Console.WriteLine("该入口已绑定另一台 Tailscale 设备。");
            else Console.WriteLine("授权请求失败：" + ex.Message);
            Environment.ExitCode = 1;
        }
        catch (Exception ex) { Console.WriteLine("测试结束：" + ex.GetBaseException().Message); Environment.ExitCode = 1; }
        Console.WriteLine("按回车关闭。");
        Console.ReadLine();
    }
}
