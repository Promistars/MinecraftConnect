using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;

partial class MinecraftConnect {
    sealed partial class Install {
        internal readonly string Root,Game;
        readonly Action<string,int,int> report;
        readonly CancellationToken ct;
        readonly Pcl.Existing existing;
        string assetsDir;
        bool useOriginalAssets;
        readonly System.Collections.Concurrent.ConcurrentDictionary<string,bool> checkedFolders =
            new System.Collections.Concurrent.ConcurrentDictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        internal int Reused;
        readonly List<Entry> files = new List<Entry>();
        sealed class Entry {
            public string Path,Url,Hash,Relative;
            public int Length;
            public bool Good(){return Matches(Path);}
            public bool Matches(string file) {
                if(!File.Exists(file)||new FileInfo(file).Length!=Length)return false;
                using(var f=File.OpenRead(file))
                using(HashAlgorithm h=Hash.Length==40?(HashAlgorithm)SHA1.Create():SHA256.Create())
                    return BitConverter.ToString(h.ComputeHash(f)).Replace("-","").ToLowerInvariant()==Hash;
            }
        }
        public Install(string dir,Action<string,int,int> progress,CancellationToken stop,Pcl.Existing source=null){
            Root=Path.GetFullPath(dir);
            if(Root.Length>115 || Root.StartsWith(@"\\") || Root.Contains(";"))
                throw new IOException("请选择较短的本地目录，路径不能包含分号。");
            existing=source;
            Game=source==null?Path.Combine(Root,"instance"):source.Data;
            assetsDir=Path.Combine(Root,"assets");
            report=progress;ct=stop;
            using(var s=typeof(Install).Assembly.GetManifestResourceStream("windows.lock.gz"))
            using(var r=new StreamReader(new GZipStream(s,CompressionMode.Decompress))){
                string line;
                while((line=r.ReadLine())!=null){
                    var a=line.Split('|');
                    var path=Path.GetFullPath(Path.Combine(Root,a[0]));
                    if(!path.StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                    files.Add(new Entry{Relative=a[0],Path=path,Length=int.Parse(a[1]),Hash=a[2],Url=a[3]});
                }
            }
        }
        internal static void CheckPath(string path){
            for(var p=new DirectoryInfo(path);p!=null;p=p.Parent)
                if(p.Exists && (p.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("请选择不含目录链接的安装位置。");
        }
        void Write(Entry e,Stream input,Action<int> progress=null) {
            string parent=Path.GetDirectoryName(e.Path);
            CheckPath(parent);Directory.CreateDirectory(parent);
            string tmp=Path.Combine(parent,Guid.NewGuid().ToString("N")+".part");
            try {
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    var buf=new byte[65536];int n;
                    while((n=input.Read(buf,0,buf.Length))>0){
                        ct.ThrowIfCancellationRequested();
                        if(f.Length+n>e.Length)throw new InvalidDataException("文件超出校验长度。");
                        f.Write(buf,0,n);
                        if(progress!=null)progress((int)f.Length);
                    }
                }
                if(!new Entry{Path=tmp,Hash=e.Hash,Length=e.Length}.Good())
                    throw new InvalidDataException("文件校验未通过。");
                if(File.Exists(e.Path)){
                    if((File.GetAttributes(e.Path)&FileAttributes.ReparsePoint)!=0)throw new IOException("文件存在链接。");
                    File.Replace(tmp,e.Path,null);
                }else File.Move(tmp,e.Path);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        string Original(Entry e){
            if(existing==null)return null;
            if(e.Relative=="client.jar")return existing.Client;
            if(e.Relative.StartsWith("lib/",StringComparison.Ordinal))
                return Path.GetFullPath(Path.Combine(existing.Library,"libraries",e.Relative.Substring(4)));
            if(e.Relative.StartsWith("assets/",StringComparison.Ordinal))
                return Path.GetFullPath(Path.Combine(existing.Library,e.Relative));
            return null;
        }
        bool Verified(Entry e,string original){
            if(original==null||original.Length>=260)return false;
            checkedFolders.GetOrAdd(Path.GetDirectoryName(original),dir=>{CheckPath(dir);return true;});
            var info=new FileInfo(original);
            if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0||info.Length!=e.Length)return false;
            return e.Matches(original);
        }
        bool LocalFile(Entry e) {
            ct.ThrowIfCancellationRequested();
            string original=Original(e);
            if(original!=null){
                if(e.Relative.StartsWith("assets/",StringComparison.Ordinal)){
                    if(useOriginalAssets)return true;
                    if(e.Good())return true;
                    // Partial game libraries must not receive repairs. Fill only our cache.
                    if(Verified(e,original)){
                        using(var input=File.OpenRead(original))Write(e,input);
                        Interlocked.Increment(ref Reused);
                        return true;
                    }
                }else if(Verified(e,original)){
                    e.Path=original;
                    Interlocked.Increment(ref Reused);
                    return true;
                }
            }
            return e.Good();
        }
        void Fetch(Entry e,Action<int> progress) {
            for(int i=0;;i++){
                ct.ThrowIfCancellationRequested();
                progress(0);
                try{
                    var req=(HttpWebRequest)WebRequest.Create(e.Url);
                    req.UserAgent="FriendsMC-Launcher/2.0";req.Timeout=req.ReadWriteTimeout=35000;
                    req.MaximumAutomaticRedirections=5;
                    using(ct.Register(req.Abort))
                    using(var resp=(HttpWebResponse)req.GetResponse())
                    using(var stream=resp.GetResponseStream()){
                        if(resp.StatusCode!=HttpStatusCode.OK||resp.ResponseUri.Scheme!="https")
                            throw new InvalidDataException("无法读取发布源。");
                        Write(e,stream,progress);
                    }
                    return;
                }catch(Exception ex){
                    ct.ThrowIfCancellationRequested();
                    if(i>=2 || !(ex is WebException || ex is IOException || ex is InvalidDataException))
                        throw new IOException(Path.GetFileName(e.Path)+" · "+new Uri(e.Url).Host+" · "+ex.Message);
                    ct.WaitHandle.WaitOne(500*(i+1));
                }
            }
        }
        internal void Prepare(){
            ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit=24;
            CheckPath(Game);
            if(existing==null)Directory.CreateDirectory(Game);
            else if(!Directory.Exists(Game))throw new IOException("已有游戏目录不可用，请重新选择。");
            PrepareJava();
            if(existing!=null){
                var assets=files.Where(e=>e.Relative.StartsWith("assets/",StringComparison.Ordinal)).ToArray();
                int n=0;
                report("校验已有游戏资源",0,assets.Length);
                Parallel.ForEach(assets,new ParallelOptions{MaxDegreeOfParallelism=12,CancellationToken=ct},(e,state)=>{
                    if(!Verified(e,Original(e))){state.Stop();return;}
                    int count=Interlocked.Increment(ref n);
                    if(count%100==0 || count==assets.Length)report("校验已有游戏资源",count,assets.Length);
                });
                if(n==assets.Length){
                    assetsDir=Path.Combine(existing.Library,"assets");
                    useOriginalAssets=true;
                    Reused+=n;
                }
            }
            foreach(bool assets in new[]{false,true}){
                if(assets && useOriginalAssets)continue;
                var items=files.Where(e=>e.Url!="-" && e.Relative!="runtime.zip" && e.Relative.StartsWith("assets/objects/")==assets).ToArray();
                int completed=0;
                string label=assets?"游戏资源":"Minecraft 26.4 和 Fabric";
                var missing=new System.Collections.Concurrent.ConcurrentBag<Entry>();
                report("校验 "+label,0,items.Length);
                try{
                    Parallel.ForEach(items,new ParallelOptions{MaxDegreeOfParallelism=assets?16:6,CancellationToken=ct},e=>{
                        if(!LocalFile(e))missing.Add(e);
                        int done=Interlocked.Increment(ref completed);
                        if(!assets || done%50==0 || done==items.Length)report("校验 "+label,done,items.Length);
                    });
                }catch(AggregateException ex){ct.ThrowIfCancellationRequested();throw ex.Flatten().InnerExceptions.First();}
                DownloadBatch(missing.ToArray(),assets?"游戏资源":"运行库",assets?16:6);
            }
        }
        static string Quote(string s){
            if(s.IndexOfAny(new[]{'"','\n','\r'})>=0)throw new InvalidDataException();
            return "\""+s+"\"";
        }
        // Private launcher component, outside the user's mods folder.
        string EmbeddedMod(string resource,string prefix){
            using(var stream=typeof(Install).Assembly.GetManifestResourceStream(resource))
            using(var sha=SHA256.Create()){
                string hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
                string path=Path.Combine(Root,"support",prefix+"-"+hash+".jar");
                var f=new Entry{Path=path,Length=(int)stream.Length,Hash=hash};
                if(!f.Good()){stream.Position=0;Write(f,stream);}
                return path;
            }
        }
        public Process Play(string player,string address,int memory){
            ct.ThrowIfCancellationRequested();
            string cp=string.Join(";",files.Where(x=>x.Relative.EndsWith(".jar") && x.Url!="-").Select(x=>x.Path));
            string uuid;
            using(var md=MD5.Create()){
                var bytes=md.ComputeHash(Encoding.UTF8.GetBytes("OfflinePlayer:"+player));
                bytes[6]=(byte)((bytes[6]&15)|48);bytes[8]=(byte)((bytes[8]&63)|128);
                uuid=BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
            }
            var args=new[]{"-Djava.awt.headless=false","-Xmx"+memory+"m","-XX:StackShadowPages=32","--enable-native-access=ALL-UNNAMED","--add-exports","java.base/jdk.internal.misc=ALL-UNNAMED",
                "-XX:+UnlockDiagnosticVMOptions","-XX:-UseBASE64Intrinsics","-DFabricMcEmu= net.minecraft.client.main.Main ",
                "-Djdk.net.unixdomain.tmpdir="+Path.Combine(Root,"support"),
                "-Dfabric.addMods="+String.Join(Path.PathSeparator.ToString(),new[]{EmbeddedMod("friendsmc-layers.jar","layers"),EmbeddedMod("chat-policy.jar","chat-policy")}.Concat(ExtraJars)),
                "-cp",cp,"net.fabricmc.loader.impl.launch.knot.KnotClient","--username",player,"--version","26.4",
                "--gameDir",Game,"--assetsDir",assetsDir,"--assetIndex","36","--uuid",uuid,
                "--accessToken","0","--offlineDeveloperMode","--versionType","release","--quickPlayMultiplayer",address};
            var cfg=new ProcessStartInfo(JavaWindow,string.Join(" ",args.Select(Quote))){
                UseShellExecute=false,WorkingDirectory=Game,CreateNoWindow=true
            };
            return Process.Start(cfg);
        }
    }
}
