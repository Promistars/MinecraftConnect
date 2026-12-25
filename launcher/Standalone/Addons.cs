using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

partial class MinecraftConnect {
    sealed partial class Install {
        internal string[] ExtraJars=new string[0];
    }
    static partial class Pcl {
        const string ExtraList="https://mc.example.com/mc?hub=addon-release";
        const string ExtraFile="https://mc.example.com/mc?hub=addon-file&hash=";
        const int ExtraLimit=196608;
        static bool ExtraUrl(string url){
            return url==ExtraList || (url.StartsWith(ExtraFile,StringComparison.Ordinal) &&
                Regex.IsMatch(url.Substring(ExtraFile.Length),@"\A[a-f0-9]{128}\z"));
        }
        sealed class Extra {
            public string Name,Id,Sha,Title;
            public bool Mod;
            public int Size;
        }
        sealed class ExtraSet {
            public int Revision;
            public byte[] Signed;
            public readonly List<Extra> Files=new List<Extra>();
        }
        static ExtraSet VerifyExtras(byte[] data){
            if(data.Length>ExtraLimit)throw new InvalidDataException("附加资源清单过大。");
            var parts=Utf.GetString(data).Split('|');
            int revision;
            if(parts.Length!=4 || parts[0]!="FriendsMC.Addons.1" || !int.TryParse(parts[1],out revision) ||
               revision<1 || revision.ToString()!=parts[1])throw new InvalidDataException("无法识别附加资源清单。");
            using(var key=new StreamReader(typeof(Pcl).Assembly.GetManifestResourceStream("AddonPublic.xml")))
            using(var rsa=new RSACryptoServiceProvider(new CspParameters(24))){
                rsa.PersistKeyInCsp=false;
                rsa.FromXmlString(key.ReadToEnd());
                if(!rsa.VerifyData(Utf.GetBytes(String.Join("|",parts,0,3)),"SHA256",Convert.FromBase64String(parts[3])))
                    throw new InvalidDataException("附加资源清单签名无效。");
            }
            var info=Json(Convert.FromBase64String(parts[2]));
            var list=(System.Collections.IList)info["files"];
            if(Value(info,"game")!="26.4" || list.Count>64)throw new InvalidDataException();
            var set=new ExtraSet{Revision=revision,Signed=data};
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long sum=0;
            foreach(Dictionary<string,object> f in list){
                string kind=Value(f,"kind");
                var x=new Extra{Mod=kind=="mod",Name=Value(f,"filename"),Id=Value(f,"id"),
                    Size=(int)f["size"],Title=Value(f,"title"),Sha=Value(f,"sha")};
                bool valid=x.Mod ? Regex.IsMatch(x.Id,@"\A[a-z][a-z0-9_-]{1,63}\z") && x.Name=="server-"+x.Id+".jar"
                  : kind=="pack" && Regex.IsMatch(x.Id,@"\A[a-f0-9]{16}\z") &&
                    Regex.IsMatch(x.Name,@"\AServerPack-[A-Za-z0-9_\u4e00-\u9fff-]{1,32}-"+x.Id+@"\.zip\z");
                if(!valid || !names.Add(x.Name) || !Regex.IsMatch(x.Sha,@"\A[a-f0-9]{128}\z") ||
                    x.Size<1 || x.Size>96*1024*1024 || (sum+=x.Size)>768L*1024*1024)
                    throw new InvalidDataException("附加资源条目无效。");
                set.Files.Add(x);
            }
            return set;
        }
        static string ExtraHome(string game){return Path.Combine(game,".server-addons");}
        static string ExtraPath(string game,Extra x){
            return Path.Combine(x.Mod?ExtraHome(game):Path.Combine(game,"resourcepacks"),x.Name);
        }
        static string ExtraIndex(string game){return Path.Combine(ExtraHome(game),"catalog.signed");}
        static void PlainFile(string path){
            Install.CheckPath(Path.GetDirectoryName(path));
            if(Directory.Exists(path)||(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0))
                throw new IOException("请检查附加资源路径 "+Path.GetFileName(path));
        }
        static bool SameExtra(string path,Extra x){
            PlainFile(path);
            if(!File.Exists(path)||new FileInfo(path).Length!=x.Size)return false;
            using(var stream=File.OpenRead(path))return Digest(stream)==x.Sha;
        }
        static ExtraSet SavedExtras(string game){
            string path=ExtraIndex(game);
            PlainFile(path);
            if(!File.Exists(path))return new ExtraSet();
            if(new FileInfo(path).Length>ExtraLimit)throw new InvalidDataException();
            return VerifyExtras(File.ReadAllBytes(path));
        }
        static string[][] ExtraRows(string game){
            return SavedExtras(game).Files.Select(x=>new[]{(x.Mod?"模组 · ":"材质包 · ")+x.Title,
              SameExtra(ExtraPath(game,x),x)?(x.Mod?"已安装":"已下载"):"已同步清单"}).ToArray();
        }
        static void SyncExtras(Install setup,Action<string,int,int> report,CancellationToken ct){
            if(!File.Exists(Profile))return;
            ct.ThrowIfCancellationRequested();
            string game=setup.Game, token=BoundToken();
            report("核对服主发布的附加资源",0,1);
            var old=SavedExtras(game);
            ExtraSet next;
            try{next=VerifyExtras(TimedMod(ExtraList,ExtraLimit,10000,n=>{},ct,token));}
            catch(WebException ex){
                ct.ThrowIfCancellationRequested();
                if(ex.Response is HttpWebResponse && ((HttpWebResponse)ex.Response).StatusCode==HttpStatusCode.Unauthorized)
                    throw new IOException("请重新验证设备后同步附加资源。");
                report("附加资源查询暂不可用，沿用上次签名清单",0,1);
                next=old;
            }
            if(next.Revision==0)return;
            ApplyExtras(setup,old,next,ct,(x,batch)=>{
                batch.Show(x.Name,x.Size,0,false,"服主资源");
                var data=TimedMod(ExtraFile+x.Sha,x.Size,45000,
                    n=>batch.Show(x.Name,x.Size,n,false,"服主资源"),ct,token);
                batch.Show(x.Name,x.Size,x.Size,true,"服主资源");
                return data;
            });
        }
        static void ApplyExtras(Install setup,ExtraSet old,ExtraSet next,CancellationToken ct,
                                Func<Extra,Install.Batch,byte[]> fetch){
            string game=setup.Game;
            if(next.Revision<old.Revision || (next.Revision==old.Revision && !next.Signed.SequenceEqual(old.Signed)))
                throw new InvalidDataException("服主资源版本回退，请稍后重试。");
            var paths=new List<string>();
            var missing=new List<Extra>();
            var previous=old.Files.ToDictionary(x=>x.Name,StringComparer.OrdinalIgnoreCase);
            CheckWritableInstance(game);
            if(next.Files.Any(x=>x.Mod) && game.Contains(";"))throw new IOException("游戏目录包含分号，无法安全加载附加模组。");
            var present=new HashSet<string>(StringComparer.Ordinal);
            string mods=Path.Combine(game,"mods");
            if(next.Files.Any(x=>x.Mod)&&Directory.Exists(mods))foreach(var local in Directory.EnumerateFiles(mods)){
                if(!Regex.IsMatch(local,@"\.jar(?:\.old|\.disabled)?\z",RegexOptions.IgnoreCase))continue;
                PlainFile(local);
                using(var s=File.OpenRead(local)){
                    var info=ModInfo(s);
                    if(info!=null)present.Add(Value(info,"id"));
                }
            }
            foreach(var x in next.Files){
                if(x.Mod&&present.Contains(x.Id))continue;
                string p=ExtraPath(game,x);
                if(x.Mod)paths.Add(p);
                if(File.Exists(p)&&!previous.ContainsKey(x.Name))
                    throw new IOException("保留了已有的同名文件，请先移走或重命名 "+x.Name);
                if(SameExtra(p,x))continue;
                Extra prior;
                if(File.Exists(p)&&(!previous.TryGetValue(x.Name,out prior)||!SameExtra(p,prior)))
                    throw new IOException("保留了与服主资源同名的个人文件，请核对 "+x.Name);
                missing.Add(x);
            }
            var batch=new Install.Batch(setup,missing.Count,missing.Sum(x=>(long)x.Size));
            var pending=new Dictionary<Extra,string>();
            var created=new List<Extra>();
            try{
                foreach(var x in missing){
                    ct.ThrowIfCancellationRequested();
                    var data=fetch(x,batch);
                    using(var stream=new MemoryStream(data)){
                        if(data.Length!=x.Size||Digest(stream)!=x.Sha)throw new InvalidDataException("校验失败 "+x.Name);
                        stream.Position=0;
                        if(x.Mod){
                            if(Value(ModInfo(stream),"id")!=x.Id)throw new InvalidDataException("模组 ID 不一致");
                        } else using(var z=new ZipArchive(stream)){
                            if(z.GetEntry("pack.mcmeta")==null)throw new InvalidDataException("材质包元数据不完整");
                        }
                    }
                    string dir=Path.GetDirectoryName(ExtraPath(game,x));
                    Install.CheckPath(dir);Directory.CreateDirectory(dir);
                    string tmp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".part");
                    using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        pending.Add(x,tmp);
                        s.Write(data,0,data.Length);
                    }
                }
                ct.ThrowIfCancellationRequested();
                CheckWritableInstance(game);
                foreach(var entry in pending){
                    var x=entry.Key;
                    var p=ExtraPath(game,x);
                    PlainFile(p);
                    if(!SameExtra(entry.Value,x))throw new InvalidDataException("附加资源校验失败");
                    if(File.Exists(p)){
                        Extra prior;
                        if(!previous.TryGetValue(x.Name,out prior)||!SameExtra(p,prior))throw new IOException("文件已变化 "+x.Name);
                        File.Replace(entry.Value,p,null);
                    }else{File.Move(entry.Value,p);created.Add(x);}
                }
                foreach(var x in old.Files){
                    if(next.Files.Any(f=>f.Name==x.Name))continue;
                    string p=ExtraPath(game,x);
                    if(SameExtra(p,x))File.Delete(p);
                }
                if(next.Revision!=old.Revision){
                    PlainFile(ExtraIndex(game));
                    Atomic(ExtraIndex(game),next.Signed,true);
                }
                setup.ExtraJars=paths.ToArray();
            }catch{
                foreach(var x in created){
                    string p=ExtraPath(game,x);
                    if(SameExtra(p,x))File.Delete(p);
                }
                throw;
            }finally{
                foreach(string tmp in pending.Values)if(File.Exists(tmp))File.Delete(tmp);
            }
        }
    }
}
