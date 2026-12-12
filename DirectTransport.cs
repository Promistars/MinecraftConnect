using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

sealed class DirectTransport : IDisposable
{
    static readonly string Server = "ssh.example.com";
    const string HostKey = "ssh-ed25519 REPLACE_WITH_SSH_HOST_PUBLIC_KEY";
    static readonly string SystemBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32", "OpenSSH");
    static readonly string Ssh = Path.Combine(SystemBin, "ssh.exe");
    readonly Process child;

    DirectTransport(Process process) { child = process; }

    static Process Start(string exe, string args, string dir, Action<string> error = null)
    {
        var config = new ProcessStartInfo(exe, args) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir,
            RedirectStandardError = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        var p = Process.Start(config);
        if (error != null) p.ErrorDataReceived += (sender, line) => {
            if (!String.IsNullOrWhiteSpace(line.Data)) error(line.Data);
        };
        p.BeginErrorReadLine();
        return p;
    }

    public static bool Available { get { return File.Exists(Ssh) && !HostKey.Contains("REPLACE_WITH_"); } }

    public static string Prepare(string dir)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "host.pub"), "[ssh.example.com]:2222 " + HostKey + "\n", Encoding.ASCII);
        if (!File.Exists(Path.Combine(dir, "device")))
        {
            string temp = "device-" + Guid.NewGuid().ToString("N");
            using (var p = Start(Path.Combine(SystemBin, "ssh-keygen.exe"), "-q -t ed25519 -N \"\" -f " + temp, dir))
            {
                if (!p.WaitForExit(8000)) { p.Kill(); throw new IOException("生成设备密钥超时"); }
                if (p.ExitCode != 0) throw new IOException("无法生成设备密钥");
            }
            File.Copy(Path.Combine(dir, temp + ".pub"), Path.Combine(dir, "device.pub"), true);
            File.Move(Path.Combine(dir, temp), Path.Combine(dir, "device"));
            File.Delete(Path.Combine(dir, temp + ".pub"));
        }
        var fields = File.ReadAllText(Path.Combine(dir, "device.pub")).Trim().Split(' ');
        if (fields.Length < 2 || fields[0] != "ssh-ed25519") throw new IOException("无效的设备公钥");
        return fields[1];
    }

    async Task<bool> Handshake(string token)
    {
        var bytes = Encoding.ASCII.GetBytes("OPEN " + token + "\n");
        await child.StandardInput.BaseStream.WriteAsync(bytes, 0, bytes.Length);
        await child.StandardInput.BaseStream.FlushAsync();
        var reply = new byte[12];
        int used = 0;
        while (used < reply.Length)
        {
            int n = await child.StandardOutput.BaseStream.ReadAsync(reply, used, reply.Length - used);
            if (n == 0) throw new IOException("SSH 转发未就绪");
            used += n;
            if (reply[used-1] == 10)
            {
                string response = Encoding.ASCII.GetString(reply, 0, used);
                if (response == "OK\n") return true;
                if (response == "DENIED\n") throw new UnauthorizedAccessException("设备凭证已失效。");
                break;
            }
        }
        throw new IOException("无效的直连响应");
    }

    public static async Task TestPort()
    {
        using (var tcp = new TcpClient())
        {
            var timer = Stopwatch.StartNew();
            var connect = tcp.ConnectAsync(Server, 2222);
            if (await Task.WhenAny(connect, Task.Delay(10000)) != connect)
            {
                tcp.Close();
                try { await connect; } catch (SocketException) {} catch (ObjectDisposedException) {}
                throw new TimeoutException("TCP 2222 在 10 秒内没有连上。");
            }
            await connect;
            Console.WriteLine("TCP 2222 已连通，建连耗时 {0} ms。", timer.ElapsedMilliseconds);
        }
    }

    public static async Task<bool> Reachable()
    {
        using (var tcp = new TcpClient())
        {
            var connect = tcp.ConnectAsync(Server, 2222);
            if (await Task.WhenAny(connect, Task.Delay(1000)) != connect)
            {
                tcp.Close();
                try { await connect; } catch (SocketException) {} catch (ObjectDisposedException) {}
                return false;
            }
            await connect;
            return true;
        }
    }

    public static async Task<DirectTransport> TryOpen(string dir, string token, Action<string> diagnostic = null)
    {
        DirectTransport link = null;
        bool success = false;
        try
        {
            // NUL skips per-user OpenSSH configuration including proxies and forwarding rules.
            string args = "-F NUL -T -o BatchMode=yes -o IdentitiesOnly=yes -o IdentityAgent=none " +
                "-o StrictHostKeyChecking=yes -o UserKnownHostsFile=host.pub -o GlobalKnownHostsFile=NUL " +
                "-o HostKeyAlgorithms=ssh-ed25519 -o ConnectTimeout=4 -o ServerAliveInterval=15 " +
                "-o ServerAliveCountMax=2 -i device -p 2222 -W 127.0.0.1:25565 mc-forward@" + Server;
            link = new DirectTransport(Start(Ssh, args, dir, diagnostic));
            var exchange = link.Handshake(token);
            if (await Task.WhenAny(exchange, Task.Delay(6500)) != exchange)
            {
                link.Dispose(); link = null;
                try { await exchange; } catch (IOException) { } catch (ObjectDisposedException) { }
                return null;
            }
            success = await exchange;
            return link;
        }
        catch (IOException) { return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }
        finally { if (!success && link != null) link.Dispose(); }
    }

    async Task Upload(NetworkStream game)
    {
        byte[] buffer = new byte[32768];
        Stream pipe = child.StandardInput.BaseStream;
        int count;
        while ((count = await game.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            await pipe.WriteAsync(buffer, 0, count);
            await pipe.FlushAsync();
        }
    }

    public async Task Relay(NetworkStream game)
    {
        var upload = Upload(game);
        var download = child.StandardOutput.BaseStream.CopyToAsync(game);
        await Task.WhenAny(upload, download);
        game.Close();
        try { if (!child.HasExited) child.Kill(); } catch (InvalidOperationException) { }
        try { await Task.WhenAll(upload, download); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        try { if (!child.HasExited) child.Kill(); } catch (InvalidOperationException) { }
        child.Dispose();
    }
}
