using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Threading;
using System.Net;
using System.Linq;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Windows.Forms;

partial class MinecraftConnect
{
    // Local user choice only. Do not accept paths, executable names or addresses from a URL.
    static partial class Pcl
    {
#if !STANDALONE
        const string Official = "https://raw.githubusercontent.com/Meloong-Git/PCL/827f9a387edb6b54df53ed1edc0c1e07504c7b93/最新正式版.zip";
        const string ZipHash = "623c792932081849186e5cb36473127f9c5c29ed292d99d6f3ea8e23a4cc7d4d";
        const string ExeHash = "dc4590213f4f63d9a02b7de64b1919b66c04bf4a402398fb5e005f3897c1cc5c";
        const string Binary = "Plain Craft Launcher 2.exe";
        const string Pack = "FriendsMC-26.4-Xaero.mrpack";
#endif
        static readonly string Home = Path.Combine(Path.GetDirectoryName(Profile),"game");
#if !STANDALONE
        static readonly string Managed = Path.Combine(Home,"PCL2",Binary);
        static readonly string Lease = Path.Combine(Home,"quickplay.txt");
#endif
        static readonly string Pref = Path.Combine(Home,"chosen.txt");
        static readonly UTF8Encoding Utf = new UTF8Encoding(false,true);
#if !STANDALONE
        static int busy;
        public static bool Enabled { get { return File.Exists(Pref) || File.Exists(Pending); } }
        static string Hash(byte[] b)
        {
            using (var h=SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-","").ToLowerInvariant();
        }
#endif
        static byte[] ReadEntry(ZipArchive z,string name,int max)
        {
            var e=z.GetEntry(name);
            if (e==null || e.Length>max) throw new InvalidDataException(name);
            using(var s=e.Open())
            using(var m=new MemoryStream()) {s.CopyTo(m);return m.ToArray();}
        }
        static void Atomic(string path,byte[] bytes,bool replace)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllBytes(tmp,bytes);
                if(replace && File.Exists(path)) File.Replace(tmp,path,null);
                else File.Move(tmp,path);
            } finally {if(File.Exists(tmp))File.Delete(tmp);}
        }
        const string MirrorPrefix="https://mc.example.com/mc/download?mode=mod&sha512=";
        static byte[] Download(string url,int max,int deadline=20000,Action<int> progress=null,
                               CancellationToken stop=default(CancellationToken),string authorization=null)
        {
            stop.ThrowIfCancellationRequested();
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req=(HttpWebRequest)WebRequest.Create(url);
            req.Timeout=deadline;req.ReadWriteTimeout=deadline;req.AllowAutoRedirect=false;
            req.UserAgent="FriendsMC-MinecraftConnect/"+Build;
            if(authorization!=null){
                bool trusted=url.StartsWith(MirrorPrefix,StringComparison.Ordinal);
#if STANDALONE
                trusted=trusted||ExtraUrl(url);
#endif
                if(!trusted)throw new InvalidOperationException();
                req.Headers[HttpRequestHeader.Authorization]="Bearer "+authorization;
            }
            using(var timeout=new CancellationTokenSource(deadline))
            using(stop.Register(()=>ThreadPool.QueueUserWorkItem(_=>req.Abort())))
            using(timeout.Token.Register(req.Abort))
            using(var r=(HttpWebResponse)req.GetResponse())
            using(var s=r.GetResponseStream())
            using(var m=new MemoryStream()){
                if(r.StatusCode!=HttpStatusCode.OK || r.ContentLength>max)throw new InvalidDataException();
                byte[] buf=new byte[32768]; int n;
                while((n=s.Read(buf,0,buf.Length))>0){
                    stop.ThrowIfCancellationRequested();
                    if(progress!=null)timeout.CancelAfter(deadline);
                    if(m.Length+n>max)throw new InvalidDataException();
                    m.Write(buf,0,n);
                    if(progress!=null)progress((int)m.Length);
                }
                return m.ToArray();
            }
        }
#if !STANDALONE
        public static byte[] VerifyPcl(byte[] zip)
        {
            if(Hash(zip)!=ZipHash)throw new InvalidDataException("PCL 压缩包校验失败");
            using(var z=new ZipArchive(new MemoryStream(zip))){
                byte[] bytes=ReadEntry(z,Binary,8388608);
                if(Hash(bytes)!=ExeHash)throw new InvalidDataException("PCL 文件校验失败");
                return bytes;
            }
        }
        static DialogResult Ask(string message,MessageBoxButtons buttons)
        {
            return MessageBox.Show(message,"FriendsMC · PCL2",buttons,MessageBoxIcon.Information);
        }
        static Link Choose(bool reset,bool install,string address)
        {
            var saved=SavedLink();
            if(!reset && !install && saved!=null)return saved;
            bool disconnect;
            var plan=SelectPaths(install,out disconnect);
            if(disconnect){
                foreach(string path in new[]{Pref,ModConsent,Path.Combine(Home,"join.txt")})
                    if(File.Exists(path))File.Delete(path);
                Console.WriteLine("已取消 PCL 联动，按 C 可复制地址。");
            }
            if(plan==null)return null;
            if(Running())throw new IOException("请先关闭其他 PCL 窗口。");
            if(reset && File.Exists(ModConsent))File.Delete(ModConsent);
            if(plan.InstallDir!=null){Install(address,plan);return null;}
            if(plan.DownloadLauncher)WriteLauncher(plan.Exe,OfficialBytes(null));
            var link=new Link{Exe=plan.Exe,Digest=plan.HashValue,Dir=plan.Game};
            link.Verify();
            link.Save();
            return link;
        }
#endif
        static string Ini(string file,string key)
        {
            if(!File.Exists(file))return "";
            string result="";
            foreach(var line in File.ReadLines(file,Utf))
                if(line.StartsWith(key+":",StringComparison.Ordinal))result=line.Substring(key.Length+1);
            return result;
        }
        static string Root(string exe)
        {
            string dir=Path.GetDirectoryName(exe);
            string saved=Ini(Path.Combine(dir,"PCL","Setup.ini"),"LaunchFolderSelect");
            string path=saved==""?Path.Combine(dir,".minecraft"):saved.Replace("$",dir+@"\");
            if(!Path.IsPathRooted(path)||path.StartsWith(@"\\")||path.Length<3||path[1]!=':')throw new IOException("请在 PCL 选择本地游戏文件夹。");
            return Path.GetFullPath(path);
        }
        static Dictionary<string,object> Json(byte[] b)
        {
            return new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(Utf.GetString(b).TrimStart('\uFEFF'));
        }
        static string Value(Dictionary<string,object> d,string k)
        {
            object v;return d!=null && d.TryGetValue(k,out v) ? v as string : null;
        }
        public static bool Compatible(byte[] b)
        {
            var d=Json(b);
            if(Value(d,"clientVersion")!="26.4" && Value(d,"inheritsFrom")!="26.4")return false;
            object libs;
            return d.TryGetValue("libraries",out libs) && libs is System.Collections.IList &&
                ((System.Collections.IList)libs).Cast<object>().Any(x=>Value(x as Dictionary<string,object>,"name")=="net.fabricmc:fabric-loader:0.20.1");
        }
        static bool Instance(string dir)
        {
            string id=Path.GetFileName(dir);
            string file=Path.Combine(dir,id+".json");
            try {
                if(!File.Exists(file)||new FileInfo(file).Length>2000000)return false;
                var b=File.ReadAllBytes(file);
                if(!Compatible(b))return false;
                var game=Path.Combine(dir,id+".jar");
                if(!File.Exists(game) && Value(Json(b),"inheritsFrom")=="26.4")
                    game=Path.Combine(Path.GetDirectoryName(dir),"26.4","26.4.jar");
                return File.Exists(game) && new FileInfo(game).Length>0;
            }catch(Exception){return false;}
        }
        public static string[] Instances(string root)
        {
            string versions=Path.Combine(root,"versions");
            if(!Directory.Exists(versions))return new string[0];
            string selected=Ini(Path.Combine(root,"PCL.ini"),"Version");
            return Directory.GetDirectories(versions).Where(Instance).OrderByDescending(d=>Path.GetFileName(d)==selected).ToArray();
        }
#if !STANDALONE
        public static void Export()
        {
            if(Interlocked.Exchange(ref busy,1)!=0){
                ExportVerified();
                return;
            }
            var thread=new Thread(()=>{
                try{RefreshCatalog();ExportVerified();}
                catch(Exception ex){Console.WriteLine("导出失败："+ex.Message);}
                finally{Interlocked.Exchange(ref busy,0);}
            });
            thread.IsBackground=true;
            thread.Start();
        }
        static void ExportVerified()
        {
            string file=Path.Combine(Home,Pack);
            Atomic(file,PackBytes(),true);
            Console.WriteLine("已导出整合包："+file);
            Process.Start("explorer.exe","/select,\""+file+"\"");
        }
#endif
        static string Settings(string dir){return Path.Combine(dir,"PCL","Setup.ini");}
        static string GameFolder(string exe,string root,string dir)
        {
            var setup=Settings(dir);
            string value=Ini(setup,"VersionArgumentIndieV2");
            bool isolated;
            if(bool.TryParse(value,out isolated))return isolated?dir:root;
            if(value!="")throw new InvalidDataException("无法识别实例隔离设置");
            string legacy=Ini(setup,"VersionArgumentIndie");
            if(legacy=="1")return dir;
            if(legacy=="2")return root;
            string mods=Path.Combine(dir,"mods"), saves=Path.Combine(dir,"saves");
            if((Directory.Exists(mods) && Directory.EnumerateFiles(mods).Any()) ||
               (Directory.Exists(saves) && Directory.EnumerateDirectories(saves).Any()))return dir;
            // This path is used only for a modded release (26.4 Fabric).
            switch(exe==null?"":Ini(Settings(Path.GetDirectoryName(exe)),"LaunchArgumentIndieV2")){
                case "0":case "2":return root;
                case "":case "1":case "3":case "4":return dir;
                default:throw new InvalidDataException("无法识别 PCL 隔离设置");
            }
        }
#if !STANDALONE
        static void SaveServer(string folder,string address)
        {
            try{
                bool named=FriendsMCServerList.Save(folder,address);
                Console.WriteLine(named?"多人游戏列表已保存 FriendsMC_server · "+address:
                    "列表里已有该地址，保留了你设置的名称："+address);
                Console.WriteLine("如果已打开多人游戏，请返回主菜单再打开列表。");
            }catch(Exception){
                Console.WriteLine("未能更新服务器列表。按 C 复制地址，在多人游戏中点「添加服务器」。");
            }
        }
        public static void SaveSelectedServer(string address)
        {
            try{
                var link=SavedLink();
                if(link==null)throw new InvalidDataException();
                string root=link.RootPath;
                string selected=Ini(Path.Combine(root,"PCL.ini"),"Version");
                string dir=link.Dir??Instances(root).FirstOrDefault(d=>Path.GetFileName(d)==selected);
                if(dir==null)throw new InvalidDataException();
                SaveServer(GameFolder(link.Exe,root,dir),address);
            }catch(Exception){
                Console.WriteLine("未找到已关联的 26.4 Fabric 实例。请按 P 关联 PCL 并选中游戏版本，或按 C 手动添加。");
            }
        }
        public static bool CheckMods(string folder)
        {
            bool api=false,old=false,map=false,tweak=false,lib=false;
            if(Directory.Exists(folder))foreach(var f in Directory.GetFiles(folder,"*.jar")){
                try {
                    using(var stream=File.OpenRead(f))
                    using(var z=new ZipArchive(stream)){
                        if(z.GetEntry("fabric.mod.json")==null)continue;
                        var d=Json(ReadEntry(z,"fabric.mod.json",524288));
                        switch(Value(d,"id")){
                            case "fabric-api":api=Value(d,"version")=="0.169.3+26.4";break;
                            case "immersiveminimaps":old=true;break;
                            case "xaerominimap":map=true;break;
                            case "tweakeroo":tweak=true;break;
                            case "malilib":lib=true;break;
                        }
                    }
                }catch(Exception){Console.WriteLine("未能读取模组："+Path.GetFileName(f));}
            }
            if(old)Console.WriteLine("请先在 PCL 禁用旧 Immersive Minimaps，防止进服闪退。");
            if(!api)Console.WriteLine("未检测到 Fabric API 0.169.3+26.4："+folder);
            if(!map || !tweak || !lib)Console.WriteLine("可按 M 导出含 Xaero、Tweakeroo 和 MaLiLib 的新版整合包。");
            if(tweak&&!lib)Console.WriteLine("Tweakeroo 缺少 MaLiLib。");
            return api && !old && (!tweak||lib);
        }
        public static void SetAddress(string file,string address)
        {
            WriteValue(file,"VersionServerEnter",address);
        }
        static void WriteValue(string file,string name,string value)
        {
            string key=name+":";
            byte[] old=File.Exists(file)?File.ReadAllBytes(file):new byte[0];
            string content=Utf.GetString(old);
            string bom=content.StartsWith("\uFEFF",StringComparison.Ordinal)?"\uFEFF":"";
            string next=bom+String.Join("\r\n",content.Substring(bom.Length).Split('\n').Select(l=>l.TrimEnd('\r'))
                .Where(l=>!l.StartsWith(key,StringComparison.Ordinal))).TrimEnd('\r','\n');
            if(next.Length>bom.Length)next+="\r\n";
            if(value.Length>0)next+=key+value+"\r\n";
            Atomic(file,Utf.GetBytes(next),true);
        }
        static bool Running()
        {
            Mutex found;
            if(!Mutex.TryOpenExisting("PCL_SingletonMutex",out found))return false;
            found.Dispose();return true;
        }
        static void Restore()
        {
            if(!File.Exists(Lease))return;
            var fields=File.ReadAllLines(Lease,Utf);
            if(fields.Length<2 || !fields[0].EndsWith(@"\PCL\Setup.ini",StringComparison.OrdinalIgnoreCase) ||
                !fields[1].StartsWith("127.0.0.1:",StringComparison.Ordinal))throw new InvalidDataException("请检查上次 PCL 自动加入设置");
            if(Ini(fields[0],"VersionServerEnter")==fields[1])
                SetAddress(fields[0],fields.Length==3?fields[2]:"");
            File.Delete(Lease);
        }
        static void Launch(string address,bool reset,bool install)
        {
            if(Running()){
                Console.WriteLine("PCL 已开着。退出游戏和 PCL 后按 P 检查模组并自动进服。只更新列表请按 L。");
                return;
            }
            Restore();
            RestoreSelection();
            RecoverInstall();
            RefreshCatalog();
            var link=Choose(reset,install,address);
            if(link==null)return;
            string exe=link.Exe,root=link.RootPath;
            string[] instances=Instances(root);
            if(instances.Length==1 && Path.GetFullPath(instances[0])==GameDir(Path.GetDirectoryName(exe)))
                EnsureSelection(Path.GetDirectoryName(exe));
            string selected=Ini(Path.Combine(root,"PCL.ini"),"Version");
            Console.WriteLine("PCL "+FileVersionInfo.GetVersionInfo(exe).FileVersion+" · 检查 "+root);
            string dir=link.Dir??instances.FirstOrDefault(d=>Path.GetFileName(d)==selected);
            if(Running() || Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Any()){
                Console.WriteLine("PCL 已开着。请先退出 PCL 再按 P 配置本次地址，或按 C 手动进服。");
                return;
            }
            if(dir==null){
                Console.WriteLine("原 PCL 未选中兼容版本，请选择已有实例或独立新装。");
                link=Choose(true,false,address);
                if(link==null)return;
                exe=link.Exe;root=link.RootPath;dir=link.Dir;
            }
            if(dir==null)throw new IOException("请先在联机设置中选择游戏实例。");
            Console.WriteLine("关联实例："+dir);
            CheckWritableInstance(dir);
            Local(Settings(dir));
            try {
                PrepareAndStart(link,dir,address);
            } finally {
                if(!Running()){
                    Restore();
                    RestoreSelection();
                }
            }
        }
        static void PrepareAndStart(Link link,string dir,string address)
        {
            string exe=link.Exe,root=link.RootPath;
            string file=null,previous="";
            string gameFolder=GameFolder(exe,root,dir);
            if(!Same(gameFolder,dir))CheckWritableInstance(gameFolder);
            if(SyncMods(dir,gameFolder,DownloadMod) && CheckMods(Path.Combine(gameFolder,"mods"))){
                string settings=Settings(dir);
                previous=Ini(settings,"VersionServerEnter");
                string permission=Path.Combine(Home,"join.txt");
                bool allowed=File.Exists(permission)&&File.ReadAllText(permission)==settings && previous=="";
                if(!allowed)allowed=Ask("为当前实例开启自动进服并保存到多人游戏列表？\n"+dir+"\n本次地址 "+address+"\n自动加入设置会在 PCL 退出后恢复。列表将保留 FriendsMC_server，联动时同步端口。",MessageBoxButtons.YesNo)==DialogResult.Yes;
                if(allowed){
                    if(previous=="")Atomic(permission,Utf.GetBytes(settings),true);
                    if(Running())throw new IOException("请先退出 PCL。");
                    Atomic(Lease,Utf.GetBytes(settings+"\n"+address+"\n"+previous),false);
                    SetAddress(settings,address);
                    file=settings;
                    SaveServer(gameFolder,address);
                }
            }
            link.Verify();
            if(Running())throw new IOException("PCL 已打开。请退出后按 P。");
            SelectForRun(link);
            using(var process=Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)})){
                if(file!=null)Console.WriteLine("已设置本次地址 "+address+"。请在 PCL 核对昵称并点「启动游戏」，进入后保持联机工具开启。");
                else Console.WriteLine("当前未配置快速加入，按 C 复制实际地址。");
                process.WaitForExit();
            }
        }
        public static void Start(string address,bool reset,bool install=false)
        {
            if(Interlocked.Exchange(ref busy,1)!=0){Console.WriteLine("PCL 联动进行中，请先关闭 PCL。");return;}
            var thread=new Thread(()=>{
                try{Launch(address,reset,install);}
                catch(Exception ex){Console.WriteLine("PCL 联动未完成："+ex.Message+"。按 C 仍可手动进服。");}
                finally{Interlocked.Exchange(ref busy,0);}
            });
            thread.IsBackground=true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
#endif
    }
}
