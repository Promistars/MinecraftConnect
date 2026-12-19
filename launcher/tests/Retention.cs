using System;
using System.IO;
using System.Linq;
using System.Reflection;

class Retention {
    static void Check(bool ok){if(!ok)throw new Exception("unexpected retention");}
    static void Main(string[] args){
        string app=Path.GetFullPath(args[0]);
        var type=Assembly.LoadFrom(app).GetType("MinecraftConnect+OriginalLauncher",true);
        var fn=type.GetMethod("TrimBackups", BindingFlags.NonPublic|BindingFlags.Static);
        string dir=Directory.CreateDirectory("retention-"+Guid.NewGuid().ToString("N")).FullName;
        string path=Path.Combine(dir,"旧版启动器 (1).exe");
        File.Copy(app,path);
        string old=path+".1.7.0.0.bak", prior=path+".2.0.8.0.bak", duplicate=path+".1.7.0.0-"+Guid.NewGuid().ToString("N")+".bak";
        File.Copy(args[1],old);File.Copy(args[1],duplicate);File.Copy(args[2],prior);
        string wrong=path+".1.8.0.0.bak",custom=path+".1.6.0.0.bak",other=path+".other.exe.1.7.0.0.bak",text=path+".notes.bak";
        File.Copy(args[1],wrong);File.Copy(args[1],other);File.WriteAllText(custom,"private");File.WriteAllText(text,"private");
        fn.Invoke(null,new object[]{path,custom});
        Check(File.Exists(old)&&File.Exists(duplicate)&&File.Exists(prior));
        using(var locked=File.Open(old,FileMode.Open,FileAccess.Read,FileShare.Read)){
            fn.Invoke(null,new object[]{path,prior});
            Check(File.Exists(old)&&!File.Exists(duplicate)&&File.Exists(prior));
        }
        fn.Invoke(null,new object[]{path,null});
        Check(!File.Exists(old)&&File.ReadAllBytes(prior).SequenceEqual(File.ReadAllBytes(args[2])));
        Check(File.Exists(wrong)&&File.Exists(other)&&File.ReadAllText(custom)=="private"&&File.ReadAllText(text)=="private");
        Console.WriteLine("PASS previous only, duplicate suffix, locked retry, invalid backup, unrelated and changed files");
    }
}
