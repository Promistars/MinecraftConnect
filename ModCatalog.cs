using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

partial class MinecraftConnect
{
    static partial class Pcl
    {
        const string InstanceName="FriendsMC 26.4 Xaero";
        static bool HasCatalog
        {
            get { return UpdatesEnabled && typeof(Pcl).Assembly.GetManifestResourceInfo(CatalogName)!=null; }
        }
        const string CatalogName="clientmods.manifest";
        const string CatalogUrl="https://mc.example.com/mc/download?mode=mods";
        const int CatalogLimit=262144;
        sealed class ModItem {
            public string Id, Name, Url, Sha;
            public int Size;
        }
        sealed class Catalog {
            public int Revision;
            public byte[] PackData;
            public string SignedText;
            public List<ModItem> Items=new List<ModItem>();
        }
        static readonly object CatalogLock=new object();
        static Catalog activeCatalog;
        static string CatalogPath { get {return Path.Combine(Home,CatalogName);} }

        // Verify the envelope before decoding the pack, filenames, or URLs. The
        // distinct prefix keeps executable and client-pack signatures separate.
        static Catalog VerifyCatalog(byte[] data)
        {
            if(data.Length>CatalogLimit)throw new InvalidDataException();
            string text=Utf.GetString(data).TrimEnd('\r','\n');
            var parts=text.Split('|');
            int rev;
            if(parts.Length!=5 || parts[0]!="FriendsMC.ClientMods.1" ||
               !Int32.TryParse(parts[1],out rev) || rev<1 || parts[1]!=rev.ToString())
                throw new InvalidDataException("清单格式错误");
            using(var key=new StreamReader(typeof(Pcl).Assembly.GetManifestResourceStream("UpdatePublic.xml")))
            using(var rsa=new RSACryptoServiceProvider(new CspParameters(24))){
                rsa.PersistKeyInCsp=false;
                rsa.FromXmlString(key.ReadToEnd());
                if(!rsa.VerifyData(Utf.GetBytes(String.Join("|",parts,0,4)),"SHA256",Convert.FromBase64String(parts[4])))
                    throw new CryptographicException();
            }
            var catalog=new Catalog{Revision=rev,PackData=Convert.FromBase64String(parts[2]),SignedText=text};
            var names=Json(Convert.FromBase64String(parts[3]));
            var ids=new HashSet<string>(StringComparer.Ordinal);
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using(var z=new ZipArchive(new MemoryStream(catalog.PackData))){
                const string config="overrides/xaero/minimap/Multiplayer_127.0.0.1/config.txt";
                if(z.Entries.Count!=2 || Utf.GetString(ReadEntry(z,config,1024))!="teleportationEnabled:false\n")
                    throw new InvalidDataException();
                var index=Json(ReadEntry(z,"modrinth.index.json",131072));
                var dependencies=(Dictionary<string,object>)index["dependencies"];
                if(Value(index,"name")!=InstanceName || Value(index,"game")!="minecraft" ||
                   (int)index["formatVersion"]!=1 || Value(dependencies,"minecraft")!="26.4" ||
                   Value(dependencies,"fabric-loader")!="0.20.1")throw new InvalidDataException();
                foreach(Dictionary<string,object> file in (System.Collections.IList)index["files"]){
                    string path=Value(file,"path");
                    var urls=(System.Collections.IList)file["downloads"];
                    if(!Regex.IsMatch(path,@"\Amods/[A-Za-z0-9_][A-Za-z0-9._+ -]{0,150}\.jar\z") ||
                       !paths.Add(path) || urls.Count!=1 ||
                       Value((Dictionary<string,object>)file["env"],"client")!="required")
                        throw new InvalidDataException();
                    var item=new ModItem{
                        Id=Value(names,path), Name=path.Substring(5), Size=(int)file["fileSize"],
                        Url=(string)urls[0], Sha=Value((Dictionary<string,object>)file["hashes"],"sha512")
                    };
                    var url=new Uri(item.Url,UriKind.Absolute);
                    if(!item.Url.StartsWith("https://cdn.modrinth.com/data/",StringComparison.Ordinal) ||
                       url.Host!="cdn.modrinth.com" || url.Query!="" || url.Fragment!="" ||
                       !Regex.IsMatch(item.Sha,@"\A[a-f0-9]{128}\z") || item.Size<1 || item.Size>67108864 ||
                       !Regex.IsMatch(item.Id,@"\A[a-z][a-z0-9_-]{1,63}\z") || !ids.Add(item.Id))
                        throw new InvalidDataException();
                    catalog.Items.Add(item);
                }
            }
            if(ids.Count!=names.Count || ids.Count>128 || !ids.Contains("fabric-api") ||
               !ids.Contains("xaerominimap") || ids.Contains("immersiveminimaps"))
                throw new InvalidDataException();
            return catalog;
        }
        static Catalog LocalCatalog()
        {
            lock(CatalogLock){
                if(!HasCatalog)throw new InvalidOperationException("服主未配置签名整合包，请手动安装所需模组。");
                if(activeCatalog!=null)return activeCatalog;
                using(var stream=typeof(Pcl).Assembly.GetManifestResourceStream(CatalogName))
                using(var buffer=new MemoryStream()){
                    stream.CopyTo(buffer);
                    activeCatalog=VerifyCatalog(buffer.ToArray());
                }
                try{
                    if(File.Exists(CatalogPath) && new FileInfo(CatalogPath).Length<=CatalogLimit){
                        var saved=VerifyCatalog(File.ReadAllBytes(CatalogPath));
                        if(saved.Revision>activeCatalog.Revision)activeCatalog=saved;
                    }
                }catch(Exception){Console.WriteLine("本地模组清单校验失败，已使用内置清单。");}
                return activeCatalog;
            }
        }
        static void RefreshCatalog()
        {
            lock(CatalogLock){
                if(!HasCatalog)return;
                var local=LocalCatalog();
                try{
                    var bytes=Download(CatalogUrl,CatalogLimit,6000);
                    var fresh=VerifyCatalog(bytes);
                    if(fresh.Revision<local.Revision ||
                       (fresh.Revision==local.Revision && fresh.SignedText!=local.SignedText))
                        throw new InvalidDataException();
                    if(fresh.Revision>local.Revision){
                        Atomic(CatalogPath,bytes,true);
                        activeCatalog=fresh;
                    }
                    Console.WriteLine("已核对客户端模组清单 v{0} · {1} 个模组。",fresh.Revision,fresh.Items.Count);
                }catch(Exception){
                    Console.WriteLine("未获得有效的新清单，使用已验证的 v{0}。退出 PCL 后按 P 可重新检查。",local.Revision);
                }
            }
        }
        public static byte[] PackBytes() {return LocalCatalog().PackData;}
    }
}
