using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;

// Minecraft Java 26.4 stores an uncompressed, big-endian NBT root compound.
// Preserve all unedited byte ranges, including modified UTF-8, icons and mod tags.
internal sealed class FriendsMCServerList
{
    public const string Title = "FriendsMC_server";
    const int MaxFile = 16 * 1024 * 1024;
    readonly byte[] bytes;
    readonly string address;
    int pos, nodes;
    int listOffset = -1, count;
    int priority;
    Row selected;
    bool duplicate;

    sealed class Row
    {
        public int Start, End;
        public string Name, Ip;
        public bool Hidden;
        public List<int[]> Other = new List<int[]>();
    }

    static bool Local(string ip)
    {
        const string host="127.0.0.1:";
        int port;
        return ip!=null && ip.StartsWith(host,StringComparison.Ordinal)
            && int.TryParse(ip.Substring(host.Length),out port)
            && port>0 && port<=65535 && ip==host+port;
    }
    FriendsMCServerList(byte[] original,string target)
    {
        if(!Local(target) || original.Length>MaxFile)throw new InvalidDataException();
        bytes=original;
        address=target;
    }
    int Take(int length)
    {
        if(length<0 || length>bytes.Length-pos)throw new InvalidDataException();
        int start=pos;pos+=length;return start;
    }
    int ByteValue() {return bytes[Take(1)];}
    int Number()
    {
        int n=(ByteValue()<<24)|(ByteValue()<<16)|(ByteValue()<<8)|ByteValue();
        if(n<0 || n>MaxFile)throw new InvalidDataException();
        return n;
    }
    string Text()
    {
        int length=(ByteValue()<<8)|ByteValue();
        int offset=Take(length);
        // Only compared against ASCII field names, the server label and IPv4 addresses.
        return Encoding.ASCII.GetString(bytes,offset,length);
    }
    void Skip(int type,int depth)
    {
        if(depth>64 || ++nodes>250000)throw new InvalidDataException();
        switch(type){
            case 1: Take(1);break;
            case 2: Take(2);break;
            case 3: case 5: Take(4);break;
            case 4: case 6: Take(8);break;
            case 7: Take(Number());break;
            case 8: Take((ByteValue()<<8)|ByteValue());break;
            case 9:
                int element=ByteValue(), size=Number();
                if(element>12 || (element==0 && size>0))throw new InvalidDataException();
                for(int i=0;i<size;i++)Skip(element,depth+1);
                break;
            case 10:
                int tag;
                while((tag=ByteValue())!=0){
                    Take((ByteValue()<<8)|ByteValue());
                    Skip(tag,depth+1);
                }
                break;
            case 11: Take(Number()*4);break;
            case 12: Take(Number()*8);break;
            default:throw new InvalidDataException();
        }
    }
    void ReadRow()
    {
        var row=new Row{Start=pos};
        bool seenHidden=false;
        while(true){
            int start=pos;
            int type=ByteValue();
            if(type==0)break;
            if(++nodes>250000)throw new InvalidDataException();
            string key=Text();
            if(key=="name"){
                if(type!=8 || row.Name!=null)throw new InvalidDataException();
                row.Name=Text();
            }else if(key=="ip"){
                if(type!=8 || row.Ip!=null)throw new InvalidDataException();
                row.Ip=Text();
            }else if(key=="hidden"){
                if(type!=1 || seenHidden)throw new InvalidDataException();
                seenHidden=true;
                row.Hidden=ByteValue()!=0;
            }else{
                Skip(type,1);
                row.Other.Add(new[]{start,pos-start});
            }
        }
        row.End=pos;
        bool ours=row.Name==Title && Local(row.Ip);
        if(!ours && row.Ip!=address)return;
        // Do not rename an already visible manually saved address.
        int score=ours ? (row.Ip==address?6:4)+(row.Hidden?0:1) : row.Hidden?1:2;
        if(score>priority){selected=row;priority=score;}
    }
    void Parse()
    {
        if(ByteValue()!=10)throw new InvalidDataException();
        Text();
        int type;
        while((type=ByteValue())!=0){
            if(Text()!="servers"){Skip(type,0);continue;}
            if(type!=9 || listOffset!=-1)throw new InvalidDataException();
            listOffset=pos;
            int tag=ByteValue();
            count=Number();
            if(count>32768 || (tag!=10 && !(tag==0 && count==0)))throw new InvalidDataException();
            for(int i=0;i<count;i++)ReadRow();
        }
        if(pos!=bytes.Length || listOffset<0)throw new InvalidDataException();
    }
    static void WriteText(Stream s,string value)
    {
        byte[] b=Encoding.ASCII.GetBytes(value);
        s.WriteByte((byte)(b.Length>>8));s.WriteByte((byte)b.Length);
        s.Write(b,0,b.Length);
    }
    void WriteRow(Stream output)
    {
        output.WriteByte(8);WriteText(output,"name");WriteText(output,Title);
        output.WriteByte(8);WriteText(output,"ip");WriteText(output,address);
        output.WriteByte(1);WriteText(output,"hidden");output.WriteByte(0);
        if(selected!=null)foreach(var part in selected.Other)
            output.Write(bytes,part[0],part[1]);
        output.WriteByte(0);
    }
    byte[] Updated()
    {
        Parse();
        if(selected!=null && !selected.Hidden && selected.Ip==address){
            duplicate=selected.Name!=Title;
            return bytes;
        }
        using(var output=new MemoryStream()){
            if(selected!=null){
                output.Write(bytes,0,selected.Start);
                WriteRow(output);
                output.Write(bytes,selected.End,bytes.Length-selected.End);
            }else{
                output.Write(bytes,0,listOffset);
                output.WriteByte(10);
                int n=count+1;
                for(int shift=24;shift>=0;shift-=8)output.WriteByte((byte)(n>>shift));
                WriteRow(output);
                output.Write(bytes,listOffset+5,bytes.Length-(listOffset+5));
            }
            byte[] result=output.ToArray();
            var verify=new FriendsMCServerList(result,address);
            verify.Parse();
            if(verify.priority!=7 || verify.count!=count+(selected==null?1:0))throw new InvalidDataException();
            return result;
        }
    }
    static byte[] Empty()
    {
        using(var output=new MemoryStream()){
            output.WriteByte(10);WriteText(output,"");
            output.WriteByte(9);WriteText(output,"servers");
            output.WriteByte(10);output.Write(new byte[5],0,5);
            return output.ToArray();
        }
    }
    public static byte[] NewList(string address)
    {
        return new FriendsMCServerList(Empty(),address).Updated();
    }
    static byte[] ReadBounded(string path)
    {
        using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
            if(input.Length>MaxFile)throw new InvalidDataException();
            var data=new byte[(int)input.Length];
            for(int at=0;at<data.Length;){
                int n=input.Read(data,at,data.Length-at);
                if(n==0)throw new EndOfStreamException();
                at+=n;
            }
            return data;
        }
    }
    public static bool Save(string gameFolder,string target)
    {
        string path=Path.Combine(gameFolder,"servers.dat");
        bool exists=File.Exists(path);
        if(exists && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException();
        var original=exists?ReadBounded(path):Empty();
        var edit=new FriendsMCServerList(original,target);
        var next=edit.Updated();
        if(Object.ReferenceEquals(original,next))return !edit.duplicate;
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                stream.Write(next,0,next.Length);
            if(exists){
                if(!ReadBounded(path).SequenceEqual(original))throw new IOException("服务器列表已变更");
                string backup=path+".friendsmc.bak";
                if(File.Exists(backup) && (File.GetAttributes(backup)&FileAttributes.ReparsePoint)!=0)throw new IOException();
                File.Replace(tmp,path,backup);
            }else File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
        return true;
    }
}
