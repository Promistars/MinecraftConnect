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
        const string Pack = "FriendsMC-26.4-Xaero.mrpack";
        static readonly string Home = Path.Combine(Path.GetDirectoryName(Profile),"game");
        static readonly string Pref = Path.Combine(Home,"chosen.txt");
        static readonly string Lease = Path.Combine(Home,"quickplay.txt");
        static readonly UTF8Encoding Utf = new UTF8Encoding(false,true);
        static int busy;
        public static bool Enabled { get { return File.Exists(Pref); } }
        static string Hash(byte[] b)
        {
            using (var h=SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-","").ToLowerInvariant();
        }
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
        static byte[] Download(string url,int max,int deadline=20000)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req=(HttpWebRequest)WebRequest.Create(url);
            req.Timeout=deadline;req.ReadWriteTimeout=deadline;req.AllowAutoRedirect=false;
            req.UserAgent="FriendsMC-MinecraftConnect/"+Build;
            using(var timeout=new CancellationTokenSource(deadline))
            using(timeout.Token.Register(req.Abort))
            using(var r=(HttpWebResponse)req.GetResponse())
            using(var s=r.GetResponseStream())
            using(var m=new MemoryStream()){
                if(r.StatusCode!=HttpStatusCode.OK || r.ContentLength>max)throw new InvalidDataException();
                byte[] buf=new byte[32768]; int n;
                while((n=s.Read(buf,0,buf.Length))>0){
                    if(m.Length+n>max)throw new InvalidDataException();
                    m.Write(buf,0,n);
                }
                return m.ToArray();
            }
        }
        static DialogResult Ask(string message,MessageBoxButtons buttons)
        {
            return MessageBox.Show(message,"FriendsMC · PCL2",buttons,MessageBoxIcon.Information);
        }
        static string Choose(bool reset)
        {
            string path=null;
            if(!reset && Enabled){
                var lines=File.ReadAllLines(Pref);
                if(lines.Length==2 && Path.IsPathRooted(lines[0]) && File.Exists(lines[0]) &&
                    !lines[0].StartsWith(@"\\") && new FileInfo(lines[0]).Length<67108864 &&
                    Hash(File.ReadAllBytes(lines[0]))==lines[1]) path=lines[0];
                else Console.WriteLine("PCL 文件已移动或更改，请重新确认来源。");
            }
            if(path!=null)return path;
            if(Ask("选择电脑上已有的 PCL2，允许在此设备上记住选择吗？\n选择「否」取消联动并保留手动联机。",MessageBoxButtons.YesNo)!=DialogResult.Yes){
                if(Enabled)File.Delete(Pref);
                if(File.Exists(Path.Combine(Home,"join.txt")))File.Delete(Path.Combine(Home,"join.txt"));
                return null;
            }
            using(var dlg=new OpenFileDialog{Title="选择可信来源的 PCL2 启动器",Filter="PCL2 (*.exe)|*.exe",RestoreDirectory=true}){
                if(dlg.ShowDialog()!=DialogResult.OK)return null;
                path=dlg.FileName;
            }
            if(path.StartsWith(@"\\") || new FileInfo(path).Length>=67108864 ||
                FileVersionInfo.GetVersionInfo(path).ProductName!="Plain Craft Launcher")
                throw new InvalidDataException("请选择本地 Plain Craft Launcher 程序。");
            string hash=Hash(File.ReadAllBytes(path));
            if(Ask("请确认所选文件来自可信来源。\n"+path+"\n允许以后自动打开此文件吗？",MessageBoxButtons.YesNo)!=DialogResult.Yes)return null;
            Atomic(Pref,Utf.GetBytes(path+"\n"+hash),true);
            return path;
        }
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
            switch(Ini(Path.Combine(Path.GetDirectoryName(exe),"PCL","Setup.ini"),"LaunchArgumentIndieV2")){
                case "0":case "2":return root;
                case "":case "1":case "3":case "4":return dir;
                default:throw new InvalidDataException("无法识别 PCL 隔离设置");
            }
        }
        static void SaveServer(string folder,string address)
        {
            try{
                bool named=FriendsMCServerList.Save(folder,address);
                Console.WriteLine(named?"多人游戏列表已保存 Friends Server · "+address:
                    "列表里已有该地址，保留了你设置的名称："+address);
                Console.WriteLine("如果已打开多人游戏，请返回主菜单再打开列表。");
            }catch(Exception){
                Console.WriteLine("未能更新服务器列表。按 C 复制地址，在多人游戏中点「添加服务器」。");
            }
        }
        public static void SaveSelectedServer(string address)
        {
            try{
                if(!File.Exists(Pref))throw new InvalidDataException();
                var lines=File.ReadAllLines(Pref);
                if(lines.Length!=2 || !Path.IsPathRooted(lines[0]) || lines[0].StartsWith(@"\\") ||
                   !File.Exists(lines[0]) || new FileInfo(lines[0]).Length>=67108864 ||
                   Hash(File.ReadAllBytes(lines[0]))!=lines[1])throw new InvalidDataException();
                string root=Root(lines[0]);
                string selected=Ini(Path.Combine(root,"PCL.ini"),"Version");
                string dir=Instances(root).FirstOrDefault(d=>Path.GetFileName(d)==selected);
                if(dir==null)throw new InvalidDataException();
                SaveServer(GameFolder(lines[0],root,dir),address);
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
            if(HasCatalog && (!map || !tweak || !lib))Console.WriteLine("可按 M 导出含 Xaero、Tweakeroo 和 MaLiLib 的新版整合包。");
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
            if(reset && File.Exists(ModConsent))File.Delete(ModConsent);
            if(install){
                Console.WriteLine("请使用可信的启动器安装 Java 版 26.4、Fabric Loader 0.20.1 和 Fabric API 0.169.3+26.4。");
                if(HasCatalog)Console.WriteLine("按 M 可以导出已签名的整合包，再用支持该格式的启动器导入。");
                Console.WriteLine("用 PCL 选择实例并退出 PCL 后，按 P 关联。按 C 可以复制地址手动进服。");
                return;
            }
            string exe=Choose(reset);
            if(exe==null)return;
            if(HasCatalog)RefreshCatalog();
            else Console.WriteLine("本构建未配置自动补装。请按服主要求手动安装模组。");
            string root=Root(exe);
            string[] instances=Instances(root);
            string selected=Ini(Path.Combine(root,"PCL.ini"),"Version");
            Console.WriteLine("PCL "+FileVersionInfo.GetVersionInfo(exe).FileVersion+" · 检查 "+root);
            string dir=instances.FirstOrDefault(d=>Path.GetFileName(d)==selected);
            if(Running() || Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Any()){
                Console.WriteLine("PCL 已开着。请先退出 PCL 再按 P 配置本次地址，或按 C 手动进服。");
                return;
            }
            string file=null,previous="";
            string gameFolder=dir==null?null:GameFolder(exe,root,dir);
            if(gameFolder!=null && (!HasCatalog || SyncMods(dir,gameFolder,DownloadMod)) && CheckMods(Path.Combine(gameFolder,"mods"))){
                string settings=Settings(dir);
                previous=Ini(settings,"VersionServerEnter");
                string permission=Path.Combine(Home,"join.txt");
                bool allowed=File.Exists(permission)&&File.ReadAllText(permission)==settings && previous=="";
                if(!allowed)allowed=Ask("为当前实例开启自动进服并保存到多人游戏列表？\n"+dir+"\n本次地址 "+address+"\n自动加入设置会在 PCL 退出后恢复。列表将保留 Friends Server，联动时同步端口。",MessageBoxButtons.YesNo)==DialogResult.Yes;
                if(allowed){
                    if(previous=="")Atomic(permission,Utf.GetBytes(settings),true);
                    if(Running())throw new IOException("请先退出 PCL。");
                    Atomic(Lease,Utf.GetBytes(settings+"\n"+address+"\n"+previous),false);
                    SetAddress(settings,address);
                    file=settings;
                    SaveServer(gameFolder,address);
                }
            }else if(instances.Length>0 && dir==null){
                Console.WriteLine("在 PCL 选择 "+Path.GetFileName(instances[0])+"，退出 PCL 再按 P 开启自动进服。");
            }
            try {
                if(instances.Length==0){
                    Console.WriteLine("未找到 Java 26.4 + Fabric Loader 0.20.1。请手动安装，将自动复查 15 分钟。");
                    if(HasCatalog)Console.WriteLine("支持导入整合包的启动器可使用按 M 导出的 .mrpack。");
                }
                if(!File.Exists(Pref)||File.ReadAllText(Pref)!=exe+"\n"+Hash(File.ReadAllBytes(exe)))
                    throw new IOException("PCL 程序已变化，请重新选择。");
                using(var process=Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)})){
                    if(file!=null)Console.WriteLine("已设置本次地址 "+address+"。请在 PCL 核对昵称并点「启动游戏」，进入后保持联机工具开启。");
                    else Console.WriteLine("当前未配置快速加入，按 C 复制实际地址。");
                    if(instances.Length==0){
                        for(int t=0;t<180;t++){
                            Thread.Sleep(5000);
                            root=Root(exe);
                            var found=Instances(root);
                            if(found.Length>0){
                                Console.WriteLine("检测到 "+Path.GetFileName(found[0])+"。请选中此实例，关闭 PCL 后按 P 复查并进服。");
                                CheckMods(Path.Combine(GameFolder(exe,root,found[0]),"mods"));break;
                            }
                            if(process.HasExited){
                                Console.WriteLine("PCL 已退出。安装完成后按 P 重新检测。");
                                break;
                            }
                        }
                    }
                    if(file!=null)process.WaitForExit();
                }
            }finally{
                if(file!=null)Restore();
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
    }
}
