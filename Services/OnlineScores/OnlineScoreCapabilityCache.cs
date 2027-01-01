using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>只缓存成功目录的类型元数据，不含票据、谱文、设备或账户；按歌曲ID哈希查找。</summary>
    internal sealed class OnlineScoreCapabilityCache
    {
        private static readonly byte[] Entropy=Encoding.UTF8.GetBytes("CanvasCast.ScoreTypes.v1");
        private readonly object sync=new();
        private readonly string path;
        private readonly Dictionary<int,Entry> entries=new();
        private bool saving;
        private long generation;
        private sealed class Entry
        {
            public Entry() { } // 持久化DTO保持可构造，保护后的字段使用显式JSON名称。
            [JsonPropertyName("Id")] public int Id {get;set;}
            [JsonPropertyName("Expires")] public DateTimeOffset Expires {get;set;}
            [JsonPropertyName("Structured")] public bool? Structured {get;set;}
            [JsonPropertyName("Image")] public bool? Image {get;set;}
        }
        internal OnlineScoreCapabilityCache(string path)
        {
            this.path=path;
            if(path==null)return;
            try
            {
                if(!File.Exists(path)||new FileInfo(path).Length>3*1024*1024)return;
                if(!ImageColorChanger.Core.CurrentUserDataProtection.TryUnprotect(File.ReadAllBytes(path),Entropy,out byte[] clear,out _))return;
                try{foreach(var entry in JsonSerializer.Deserialize<List<Entry>>(clear)??new())
                    if(entry.Id>0&&entry.Expires>DateTimeOffset.UtcNow&&entry.Expires<=DateTimeOffset.UtcNow.AddHours(3)&&
                        (entry.Structured.HasValue||entry.Image.HasValue)&&entries.Count<8192) entries[entry.Id]=entry;}
                finally{CryptographicOperations.ZeroMemory(clear);}
            }
            catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException||ex is CryptographicException||ex is JsonException){}
        }
        internal bool TryGet(int id,out ScoreCapabilities value)
        {
            lock(sync){if(entries.TryGetValue(id,out var entry)&&entry.Expires>DateTimeOffset.UtcNow)
                {value=new(entry.Structured,entry.Image);return true;}entries.Remove(id);}
            value=null;return false;
        }
        internal void Store(IReadOnlyDictionary<int,ScoreCapabilities> values)
        {
            lock(sync)
            {
                var expires=DateTimeOffset.UtcNow.AddHours(2);
                foreach(var pair in values)if(pair.Key>0&&(pair.Value.HasStructuredNotation.HasValue||pair.Value.HasOriginalImage.HasValue))
                    entries[pair.Key]=new Entry{Id=pair.Key,Expires=expires,Structured=pair.Value.HasStructuredNotation,Image=pair.Value.HasOriginalImage};
                foreach(var id in entries.OrderByDescending(x=>x.Value.Expires).Skip(8192).Select(x=>x.Key).ToArray())entries.Remove(id);
                generation++;
                if(path==null||saving)return;saving=true;
            }
            _=Task.Run(async()=>{await Task.Delay(200).ConfigureAwait(false);Save();}); // 同一轮多歌本合并一次磁盘写入。
        }
        private void Save()
        {
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            long savedGeneration=0;
            try
            {
                byte[] clear;lock(sync){clear=JsonSerializer.SerializeToUtf8Bytes(entries.Values.ToArray());savedGeneration=generation;}
                byte[] secured;try{secured=ProtectedData.Protect(clear,Entropy,DataProtectionScope.CurrentUser);}
                finally{CryptographicOperations.ZeroMemory(clear);}
                Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllBytes(temporary,secured);File.Move(temporary,path,true);
            }
            catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException||ex is CryptographicException){}
            finally
            {
                try{if(File.Exists(temporary))File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
                bool again;lock(sync){again=generation!=savedGeneration;saving=again;}
                if(again)_=Task.Run(async()=>{await Task.Delay(200).ConfigureAwait(false);Save();});
            }
        }
    }
}
