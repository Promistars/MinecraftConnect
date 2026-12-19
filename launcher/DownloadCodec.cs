using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

partial class MinecraftConnect
{
    // One dictionary per game, shared by all paths. Only advance it on ordered delivery.
    sealed class DownloadCodec
    {
        readonly Dictionary<string,LinkedListNode<Entry>> cache=new Dictionary<string,LinkedListNode<Entry>>();
        readonly LinkedList<Entry> order=new LinkedList<Entry>();
        byte[] dictionary=new byte[0];
        int memory;
        sealed class Entry { public string Key; public byte[] Data; }
        public byte[] Decode(char kind,byte[] payload)
        {
            byte[] data=payload;
            if(kind=='R')
            {
                LinkedListNode<Entry> hit;
                if(payload.Length!=32 || !cache.TryGetValue(Convert.ToBase64String(payload),out hit))
                    throw new InvalidDataException("缓存引用失效");
                order.Remove(hit);
                order.AddLast(hit);
                data=hit.Value.Data;
            }
            else
            {
                if(kind=='Z') data=NativeZstd.Inflate(payload,dictionary);
                if(data.Length>=1024)
                {
                    string key;
                    using(var hash=SHA256.Create()) key=Convert.ToBase64String(hash.ComputeHash(data));
                    var item=new Entry {Key=key,Data=data};
                    cache.Add(key,order.AddLast(item));
                    memory+=data.Length;
                    while(memory>16*1024*1024 || cache.Count>2048)
                    {
                        var oldest=order.First.Value;
                        memory-=oldest.Data.Length;
                        cache.Remove(oldest.Key);
                        order.RemoveFirst();
                    }
                }
            }
            if(data.Length>=1024)
            {
                dictionary=new byte[Math.Min(8192,data.Length)];
                Buffer.BlockCopy(data,data.Length-dictionary.Length,dictionary,0,dictionary.Length);
            }
            return data;
        }
    }

    static class NativeZstd
    {
        const string Digest="B6B5DDE0F586616B7962EA53E47473E90F22EC800C991B23357593E9410059E0";
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr LoadLibraryEx(string path,IntPtr reserved,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
        static extern IntPtr GetProcAddress(IntPtr module,string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Create();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate UIntPtr Free(IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate UIntPtr Decompress(
            IntPtr ctx,[Out]byte[] output,UIntPtr capacity,byte[] input,UIntPtr size,byte[] dict,UIntPtr length);
        static Create create;
        static Free free;
        static Decompress decompress;
        public static readonly bool Available=Load();
        static bool Load()
        {
            if(!Environment.Is64BitProcess)return false;
            try
            {
                var assembly=Assembly.GetExecutingAssembly();
                using(var resource=assembly.GetManifestResourceStream("FriendsMC.Zstd.x64"))
                {
                    if(resource==null)return false;
                    string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "FriendsMC","MinecraftConnect","codec");
                    Directory.CreateDirectory(folder);
                    string path=Path.Combine(folder,"zstd-"+Digest+".dll");
                    if(!File.Exists(path))
                    {
                        string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
                        try
                        {
                            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                                resource.CopyTo(file);
                            File.Move(temp,path);
                        }
                        finally { if(File.Exists(temp)) File.Delete(temp); }
                    }
                    using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                    using(var hash=SHA256.Create())
                    {
                        if(BitConverter.ToString(hash.ComputeHash(f)).Replace("-","")!=Digest)return false;
                        IntPtr dll=LoadLibraryEx(path,IntPtr.Zero,0x800); // dependencies only from System32
                        if(dll==IntPtr.Zero)return false;
                        create=(Create)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"ZSTD_createDCtx"),typeof(Create));
                        free=(Free)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"ZSTD_freeDCtx"),typeof(Free));
                        decompress=(Decompress)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll,"ZSTD_decompress_usingDict"),typeof(Decompress));
                        return true;
                    }
                }
            }
            catch(Exception){return false;}
        }
        public static byte[] Inflate(byte[] input,byte[] dict)
        {
            if(!Available)throw new InvalidDataException();
            byte[] output=new byte[32768];
            var ctx=create();
            if(ctx==IntPtr.Zero)throw new InvalidDataException();
            try
            {
                ulong n=decompress(ctx,output,(UIntPtr)output.Length,input,(UIntPtr)input.Length,dict,(UIntPtr)dict.Length).ToUInt64();
                if(n==0 || n>(ulong)output.Length)throw new InvalidDataException("压缩数据异常");
                Array.Resize(ref output,(int)n);
                return output;
            }
            finally { free(ctx); }
        }
    }
}
