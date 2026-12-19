using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

partial class MinecraftConnect {
    static string SizeText(long n){
        return n>=1048576?(n/1048576.0).ToString("0.00")+" MiB":
            n>=1024?(n/1024.0).ToString("0.0")+" KiB":n+" B";
    }
    sealed partial class Install {
        internal Action<string,string,double> Display;
        internal long Downloaded;
        internal int DownloadCount;
        internal string Summary {
            get{return DownloadCount==0?(JavaWindow==null?"模组无需下载":"游戏文件和模组无需下载"):
                "已下载 "+DownloadCount+" 个文件 · "+SizeText(Downloaded);}
        }
        Dictionary<string,string> AssetNames(){
            var index=files.Single(e=>e.Relative=="assets/indexes/36.json");
            var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(index.Path));
            var objects=(Dictionary<string,object>)data["objects"];
            var result=new Dictionary<string,string>();
            foreach(var pair in objects)result[(string)((Dictionary<string,object>)pair.Value)["hash"]]=pair.Key;
            return result;
        }
        internal sealed class Batch {
            readonly Install owner;
            readonly int count;
            readonly long total;
            readonly Dictionary<string,int> partialBytes=new Dictionary<string,int>();
            readonly Stopwatch timer=Stopwatch.StartNew();
            long done;
            int finished;
            public Batch(Install install,int files,long bytes){
                owner=install;count=files;total=bytes;
            }
            public void Show(string name,int length,int received,bool complete=false,string source=null){
                lock(partialBytes){
                    if(complete){
                        partialBytes.Remove(name);done+=length;finished++;
                        owner.DownloadCount++;owner.Downloaded+=length;
                    }else partialBytes[name]=received;
                    if(timer.ElapsedMilliseconds<100 && finished!=count && (partialBytes.Count!=1||received!=0))return;
                    timer.Restart();
                    long now=done+partialBytes.Values.Sum(x=>(long)x);
                    string title=(finished==count?"下载完成":"正在下载")+" · "+(source==null?"":source+" · ")+name;
                    string detail=SizeText(received)+" / "+SizeText(length);
                    if(count>1)detail+="    ·    本批 "+finished+"/"+count+" 个    "+SizeText(now)+" / "+SizeText(total);
                    if(owner.Display!=null)owner.Display(title,detail,100.0*now/total);
                    else owner.report(title+" · "+detail,finished,count);
                }
            }
        }
        void DownloadBatch(Entry[] missing,string label,int parallel){
            if(missing.Length==0)return;
            var names=missing.Any(x=>x.Relative.StartsWith("assets/objects/",StringComparison.Ordinal))?AssetNames():null;
            var batch=new Batch(this,missing.Length,missing.Sum(x=>(long)x.Length));
            try{
                Parallel.ForEach(missing,new ParallelOptions{MaxDegreeOfParallelism=parallel,CancellationToken=ct},e=>{
                    string name=Path.GetFileName(e.Path);
                    if(e.Relative=="runtime.zip")name="Java 25 · "+Path.GetFileName(new Uri(e.Url).AbsolutePath);
                    else if(e.Relative=="client.jar")name="Minecraft 26.4 · client.jar";
                    else if(names!=null && names.ContainsKey(e.Hash))name="游戏资源 · "+names[e.Hash];
                    else name=label+" · "+name;
                    Fetch(e,bytes=>batch.Show(name,e.Length,bytes));
                    batch.Show(name,e.Length,e.Length,true);
                });
            }catch(AggregateException ex){ct.ThrowIfCancellationRequested();throw ex.Flatten().InnerExceptions.First();}
        }
    }
}
