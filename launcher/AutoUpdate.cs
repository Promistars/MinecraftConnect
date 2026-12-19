using System;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

partial class MinecraftConnect
{
    const string DownloadUrl = "https://mc.example.com/mc/download";
    static readonly Version Build = typeof(MinecraftConnect).Assembly.GetName().Version;
    static string Updates { get { return Path.Combine(Path.GetDirectoryName(Profile), "updates"); } }
    static string Manifest { get { return Path.Combine(Updates, "current.manifest"); } }

    static bool IsUpdateCopy()
    {
        return String.Equals(Path.GetDirectoryName(typeof(MinecraftConnect).Assembly.Location),
                             Updates, StringComparison.OrdinalIgnoreCase);
    }

    sealed class Release
    {
        public Version Number;
        public string Hash;
        public string FileName { get { return Path.Combine(Updates, "MinecraftConnect-" + Number + ".exe"); } }

        public static Release Verify(string line)
        {
            var parts = line.Trim().Split('|');
            if (parts.Length != 4 || parts[0] != "FriendsMC.MinecraftConnect" ||
                !Regex.IsMatch(parts[2], @"\A[A-F0-9]{64}\z")) throw new InvalidDataException();
            byte[] data = Encoding.ASCII.GetBytes(String.Join("|", parts, 0, 3));
            using (var rsa = new RSACryptoServiceProvider(new CspParameters(24)))
            using (var key = new StreamReader(typeof(MinecraftConnect).Assembly.GetManifestResourceStream("UpdatePublic.xml")))
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(key.ReadToEnd());
                if (!rsa.VerifyData(data, "SHA256", Convert.FromBase64String(parts[3])))
                    throw new CryptographicException();
            }
            return new Release { Number = Version.Parse(parts[1]), Hash = parts[2] };
        }

        public bool Matches(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "") == Hash;
        }
    }

    static byte[] FetchUpdate(string suffix, int limit)
    {
        var req = (HttpWebRequest)WebRequest.Create(DownloadUrl + suffix);
        req.AllowAutoRedirect = false;
        int deadline = suffix == "?mode=release" ? 8000 : 30000;
        req.Timeout = deadline;
        req.ReadWriteTimeout = deadline;
        req.UserAgent = "FriendsMC-MinecraftConnect/" + Build;
        // Bound the whole transfer, including a server that only trickles bytes.
        using (var timeout = new CancellationTokenSource(deadline))
        using (timeout.Token.Register(req.Abort))
        using (var response = (HttpWebResponse)req.GetResponse())
        using (var stream = response.GetResponseStream())
        using (var memory = new MemoryStream())
        {
            if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit)
                throw new InvalidDataException();
            var buf = new byte[16384];
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
            {
                if (memory.Length + n > limit) throw new InvalidDataException();
                memory.Write(buf, 0, n);
            }
            return memory.ToArray();
        }
    }

    static void CommitUpdate(string path, byte[] content)
    {
        var tmp = Path.Combine(Updates, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(tmp, content);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    static Release CachedRelease()
    {
        try
        {
            if (!File.Exists(Manifest) || new FileInfo(Manifest).Length > 4096) return null;
            var cached = Release.Verify(File.ReadAllText(Manifest));
            if (cached.Number > Build && new FileInfo(cached.FileName).Length <= 8388608 &&
                cached.Matches(File.ReadAllBytes(cached.FileName)) &&
                System.Reflection.AssemblyName.GetAssemblyName(cached.FileName).Version == cached.Number)
                return cached;
        }
        catch (Exception) { Console.WriteLine("本地更新校验失败，继续使用原版。"); }
        return null;
    }

    static string CheckRelease(bool refresh, Action<string> report = null)
    {
        if (report == null) report = Console.WriteLine;
        try
        {
            using (var mutex = new Mutex(false, InstanceName() + ".update"))
            {
                // Older launchers can start a cached copy while still downloading an
                // update. Wait for their atomic manifest commit before choosing a build.
                try
                {
                    if (!mutex.WaitOne(0))
                    {
                        report("正在等待另一个窗口完成更新…");
                        if (!mutex.WaitOne(40000)) {
                            return "等待更新超时，继续使用已验证的本地版本。";
                        }
                        refresh = false;
                    }
                }
                catch (AbandonedMutexException) { }
                try
                {
                    if (!refresh) return null;
                    report("正在检查启动器更新…");
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var raw = FetchUpdate("?mode=release", 4096);
                    var release = Release.Verify(Encoding.ASCII.GetString(raw));
                    if (release.Number <= Build) return null;
                    var current = CachedRelease();
                    if (current != null && current.Number >= release.Number) return null;
                    report("发现新版 " + release.Number + "，正在下载并校验…");
                    var bytes = FetchUpdate("?version=" + release.Number, 8388608);
                    if (!release.Matches(bytes)) throw new CryptographicException();
                    Directory.CreateDirectory(Updates);
                    CommitUpdate(release.FileName, bytes);
                    CommitUpdate(Manifest, raw);
                    report("更新校验通过。");
                    return null;
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
        catch (CryptographicException) { return "更新校验失败，已拒绝该更新。"; }
        catch (Exception) { return "暂时无法检查更新，继续使用本地版本。"; }
    }

#if !STANDALONE
    static bool StartUpdated(bool fromWebsite)
    {
        Mutex running;
        if (Mutex.TryOpenExisting(InstanceName(), out running)) { running.Dispose(); return false; }
        // Finish selecting the release before claiming credentials, opening PCL or
        // binding the game port. Cached children never start another network check.
        var notice = CheckRelease(!IsUpdateCopy());
        if (notice != null) Console.WriteLine(notice);
        if (StartCached(fromWebsite ? "--web-start " + WebLaunchUri : "")) return true;
        Console.WriteLine("联机工具版本 " + Build + " · 支持自动更新");
        return false;
    }
#endif

    static bool StartCached(string command)
    {
        var cached = CachedRelease();
        if (cached == null) return false;
        try
        {
#if !STANDALONE
            try { EnableWebLaunch(); }
            catch (Exception) { Console.WriteLine("暂时无法登记网页启动，仍将打开新版。"); }
#endif
            Console.WriteLine("正在切换到联机工具 " + cached.Number + "，无需重新打开窗口。");
            var start = new ProcessStartInfo(cached.FileName, command)
                { UseShellExecute = false, WorkingDirectory = Updates };
#if STANDALONE
            start.CreateNoWindow = true;
            return OriginalLauncher.Start(start);
#else
            using (var child = Process.Start(start))
            {
                child.WaitForExit();
                Environment.ExitCode = child.ExitCode;
                return true;
            }
#endif
        }
        catch (Exception) { Console.WriteLine("无法打开新版，继续使用原版。"); return false; }
    }
}
