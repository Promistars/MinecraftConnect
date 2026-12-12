using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Windows.Forms;

partial class MinecraftConnect
{
    static partial class Pcl
    {
        static string ModConsent { get {return Path.Combine(Home,"mod-consent.txt");} }
        static string GrantFor(string dir,string folder)
        {
            return Path.GetFullPath(dir)+"\n"+Path.GetFullPath(folder);
        }
        static void AllowModSync(string dir,string folder)
        {
            Atomic(ModConsent,Utf.GetBytes(GrantFor(dir,folder)),true);
        }
        static bool HasModConsent(string dir,string folder)
        {
            return File.Exists(ModConsent) && File.ReadAllText(ModConsent,Utf)==GrantFor(dir,folder);
        }
        static void CheckWritableInstance(string folder)
        {
            if(!Directory.Exists(folder) || folder.StartsWith(@"\\") || Running())
                throw new IOException("请退出 PCL 后重试。");
            for(var d=new DirectoryInfo(Path.Combine(folder,"mods"));d!=null;d=d.Parent){
                if(d.Exists && (d.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("目录存在链接，请手动检查模组路径。");
            }
            string log=Path.Combine(folder,"logs","latest.log");
            if(File.Exists(log)){
                try{using(File.Open(log,FileMode.Open,FileAccess.Read,FileShare.None)){}}
                catch(IOException){throw new IOException("游戏日志正在使用，请先退出游戏。");}
            }
        }
        static Dictionary<string,object> ModInfo(Stream stream)
        {
            using(var z=new ZipArchive(stream,ZipArchiveMode.Read,true)){
                if(z.GetEntry("fabric.mod.json")==null)return null;
                return Json(ReadEntry(z,"fabric.mod.json",524288));
            }
        }
        static string Digest(Stream file)
        {
            file.Position=0;
            using(var sha=SHA512.Create())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","").ToLowerInvariant();
        }
        static byte[] DownloadMod(ModItem item)
        {
            return Download(item.Url,item.Size,45000);
        }
        sealed class ModPlan
        {
            public readonly List<ModItem> Missing=new List<ModItem>();
            public readonly HashSet<string> Disabled=new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> Installed=new HashSet<string>(StringComparer.Ordinal);
        }
        static ModPlan InspectMods(Catalog catalog,string mods)
        {
            var plan=new ModPlan();
            var wanted=catalog.Items.ToDictionary(i=>i.Id);
            if(Directory.Exists(mods))foreach(string path in Directory.EnumerateFiles(mods)){
                var name=Path.GetFileName(path);
                bool off=name.EndsWith(".jar.disabled",StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".jar.old",StringComparison.OrdinalIgnoreCase);
                if(!off && !name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase))continue;
                if(name.StartsWith(".",StringComparison.Ordinal))continue;
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("请手动检查模组链接 "+name);
                try{
                    using(var stream=File.OpenRead(path)){
                        var info=ModInfo(stream);
                        if(info==null)continue;
                        string id=Value(info,"id");
                        if(String.IsNullOrEmpty(id))throw new InvalidDataException();
                        if(off){plan.Disabled.Add(id);continue;}
                        if(id=="immersiveminimaps")
                            throw new IOException("请先在 PCL 禁用旧 Immersive Minimaps，再退出 PCL 并按 P。");
                        ModItem desired;
                        if(!wanted.TryGetValue(id,out desired))continue;
                        if(!plan.Installed.Add(id))
                            throw new IOException("发现重复模组 "+id+"，请先在 PCL 检查。");
                        if(stream.Length!=desired.Size || Digest(stream)!=desired.Sha)
                            throw new IOException("保留了本地文件 "+name+"。清单要求 "+desired.Name+"，请手动核对版本。");
                    }
                }catch(InvalidDataException){throw new IOException("无法识别模组 "+name+"，已保留原文件。");}
            }
            plan.Disabled.ExceptWith(plan.Installed);
            foreach(var item in catalog.Items){
                if(plan.Installed.Contains(item.Id) || plan.Disabled.Contains(item.Id))continue;
                var path=Path.Combine(mods,item.Name);
                if(File.Exists(path) || Directory.Exists(path))throw new IOException("同名文件已存在，未覆盖 "+item.Name);
                if(File.Exists(path+".disabled") || File.Exists(path+".old")){
                    plan.Disabled.Add(item.Id);continue;
                }
                plan.Missing.Add(item);
            }
            return plan;
        }
        static void ValidateJar(ModItem item,Stream stream,ModPlan plan)
        {
            if(stream.Length!=item.Size || Digest(stream)!=item.Sha)
                throw new InvalidDataException(item.Name+" 校验失败。");
            stream.Position=0;
            var info=ModInfo(stream);
            if(Value(info,"id")!=item.Id || Value(info,"environment")=="server")
                throw new InvalidDataException(item.Name+" 的模组标识不符。");
            object dependencies;
            if(info.TryGetValue("depends",out dependencies)){
                foreach(string id in ((Dictionary<string,object>)dependencies).Keys)
                    if(plan.Disabled.Contains(id))
                        throw new IOException(item.Id+" 需要已被禁用的 "+id+"。请手动确认。");
            }
        }
        static void AddMissing(Catalog catalog,ModPlan plan,string folder,Func<ModItem,byte[]> fetch)
        {
            CheckWritableInstance(folder);
            var mods=Path.Combine(folder,"mods");
            Directory.CreateDirectory(mods);
            CheckWritableInstance(folder);
            var staged=new Dictionary<ModItem,string>();
            try{
                foreach(var item in plan.Missing){
                    Console.WriteLine("正在补装 {0}/{1} · {2}",staged.Count+1,plan.Missing.Count,item.Name);
                    var bytes=fetch(item);
                    using(var input=new MemoryStream(bytes))ValidateJar(item,input,plan);
                    string path=Path.Combine(mods,".friendsmc-"+Guid.NewGuid().ToString("N")+".tmp");
                    using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        staged.Add(item,path);
                        output.Write(bytes,0,bytes.Length);
                    }
                }
                // No visible JARs until the entire batch has passed both checks.
                CheckWritableInstance(folder);
                var now=InspectMods(catalog,mods);
                if(!plan.Missing.SequenceEqual(now.Missing) || !plan.Disabled.SetEquals(now.Disabled))
                    throw new IOException("模组目录刚刚发生变化，请重新检查。");
                foreach(var pair in staged)
                    using(var file=File.OpenRead(pair.Value))ValidateJar(pair.Key,file,now);
                foreach(var item in plan.Missing)
                    File.Move(staged[item],Path.Combine(mods,item.Name));
            }finally{
                foreach(var path in staged.Values)if(File.Exists(path))File.Delete(path);
            }
        }
        static bool SyncMods(string dir,string folder,Func<ModItem,byte[]> fetch)
        {
            try{
                var catalog=LocalCatalog();
                string mods=Path.Combine(folder,"mods");
                var plan=InspectMods(catalog,mods);
                foreach(var m in catalog.Items.Where(m=>plan.Disabled.Contains(m.Id)))
                    Console.WriteLine("保留禁用状态 · "+m.Id);
                if(plan.Missing.Count!=0){
                    CheckWritableInstance(folder);
                    if(!HasModConsent(dir,folder)){
                        string warning=dir==folder?"":"\n该目录被多个实例共用，新增模组也会影响其他共用实例。";
                        var decision=Ask("允许为此实例自动补装客户端模组吗？\n"+mods+warning+
                            "\n\n本次缺少\n"+String.Join("\n",plan.Missing.Select(m=>m.Name).Take(12))+
                            (plan.Missing.Count>12?"\n共 "+plan.Missing.Count+" 个":"")+
                            "\n\n今后按服主签名的清单从 Modrinth 补装。保留个人模组、已禁用的模组和配置。按 R 可重置授权。",MessageBoxButtons.YesNo);
                        if(decision!=DialogResult.Yes){
                            Console.WriteLine("已跳过补装，保留现有游戏。");
                            return true;
                        }
                        AllowModSync(dir,folder);
                    }
                    AddMissing(catalog,plan,folder,fetch);
                    Console.WriteLine("已补装并核验 {0} 个模组。",plan.Missing.Count);
                }else Console.WriteLine("已核验 {0} 个模组，无需下载。",plan.Installed.Count);
                return true;
            }catch(Exception ex){
                Console.WriteLine("模组同步未完成："+ex.Message);
                Console.WriteLine("本次跳过自动进服。处理后请退出游戏和 PCL，按 P 重试，无需重装。");
                return false;
            }
        }
    }
}
