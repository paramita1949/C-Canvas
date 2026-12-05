using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using SkiaSharp;
using ImageColorChanger.Core;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>按需复用实际字体；预热和正式绘制共享资源，租约保护仍在使用的Typeface。</summary>
    public static class StructuredScoreRenderFontResolver
    {
        private static readonly object CatalogGate=new();
        private static readonly object FontGate=new();
        private readonly record struct FontKey(string Source,string File,string Family,string Weight,int FaceIndex);
        private readonly record struct ResourceStamp(bool Packed,long PakLength,long PakWrite,long FileLength,long FileWrite);
        private static readonly Dictionary<FontKey,(ResourceStamp Stamp,FontResource Resource)> Fonts=new();
        internal sealed class FontResource
        {
            internal readonly SKTypeface Face;
            internal readonly string Fingerprint,Notice;
            private int references=1; // 缓存持有一份；每个作业另持有一份。
            internal FontResource(SKTypeface face,string fingerprint,string notice){Face=face;Fingerprint=fingerprint;Notice=notice;}
            internal void Retain()=>Interlocked.Increment(ref references);
            internal void Release(){if(Interlocked.Decrement(ref references)==0&&Face!=SKTypeface.Default)Face.Dispose();}
        }
        public sealed record FontChoice(string Name, StructuredScoreFontRole Role)
        { public override string ToString()=>Name; }
        public static IReadOnlyList<FontChoice> Choices()
        {
            lock(CatalogGate)
            {
                var config=FontService.Instance.GetFontConfig();
                var choices=new List<FontChoice>();
                if(config!=null) foreach(var font in config.FontCategories.SelectMany(c=>c.Fonts))
                    if(font.File=="system"||ResourceLoader.ResourceExists("Fonts/"+font.File))
                        choices.Add(new(font.File=="system"?font.Name:font.Name+" · "+font.Weight,new(){Source=font.File=="system"?"system":"catalog",File=font.File,Family=font.Family,Weight=font.Weight is "Bold" or "SemiBold" or "Light"?font.Weight:"Regular"}));
                if(!choices.Any(c=>c.Role.Family=="Arial")) choices.Add(new("Arial",new(){Family="Arial",Weight="Bold"}));
                return choices;
            }
        }
        public sealed class Lease:IDisposable
        {
            private FontResource resource;
            public SKTypeface Face { get; }
            public string Fingerprint { get; }
            public string Notice { get; internal set; }
            internal Lease(FontResource value){resource=value;Face=value.Face;Fingerprint=value.Fingerprint;Notice=value.Notice;}
            public void Dispose()=>Interlocked.Exchange(ref resource,null)?.Release();
        }
        /// <summary>清除缓存持有权；旧作业仍可使用其租约，新作业重新取得资源。</summary>
        public static void ClearCache()
        {
            FontResource[] previous;
            lock(FontGate){previous=Fonts.Values.Select(x=>x.Resource).ToArray();Fonts.Clear();}
            foreach(var resource in previous)resource.Release();
        }
        private static ResourceStamp Stamp(StructuredScoreFontRole role)
        {
            if(role.Source!="catalog")return default;
            ResourceLoader.Initialize();
            var file=new FileInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Fonts",role.File));
            var pak=ResourceLoader.UsePak?new FileInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Resources.pak")):null;
            return new(ResourceLoader.UsePak,pak?.Exists==true?pak.Length:0,pak?.Exists==true?pak.LastWriteTimeUtc.Ticks:0,
                file.Exists?file.Length:0,file.Exists?file.LastWriteTimeUtc.Ticks:0);
        }
        private static Lease Borrow(StructuredScoreFontRole role)
        {
            var key=new FontKey(role.Source,role.File,role.Family,role.Weight,role.FaceIndex);
            var stamp=Stamp(role);
            lock(FontGate)
            {
                if(!Fonts.TryGetValue(key,out var cached)||cached.Stamp!=stamp)
                {
                    var resource=CreateResource(role);
                    Fonts[key]=(stamp,resource);
                    cached.Resource?.Release(); // 已借出的旧字体直到最后一个租约归还才释放。
                    cached=(stamp,resource);
                }
                cached.Resource.Retain();
                return new Lease(cached.Resource);
            }
        }
        private static SKFontStyle Style(string weight)=>weight switch
        {"Bold"=>SKFontStyle.Bold,"SemiBold"=>new SKFontStyle(600,5,SKFontStyleSlant.Upright),"Light"=>new SKFontStyle(300,5,SKFontStyleSlant.Upright),_=>SKFontStyle.Normal};
        private static FontResource CreateResource(StructuredScoreFontRole role)
        {
            SKTypeface face=null;string fingerprint=null,notice=null;
            if(role.Source=="catalog")
            {
                bool registered=Choices().Any(c=>c.Role.Source=="catalog"&&c.Role.File==role.File&&c.Role.Family==role.Family);
                if(registered)
                {
                    var bytes=ResourceLoader.LoadBinaryFile("Fonts/"+role.File);
                    if(bytes?.Length>0){using var data=SKData.CreateCopy(bytes);face=SKTypeface.FromData(data,role.FaceIndex);fingerprint=Convert.ToHexString(SHA256.HashData(bytes))+":"+role.FaceIndex;
                        int desired=role.Weight switch{"Bold"=>700,"SemiBold"=>600,"Light"=>300,_=>400};
                        if(face!=null&&face.FontStyle.Weight!=desired)notice=$"登记字重{role.Weight}，实际文件字重{face.FontStyle.Weight}；按文件真实字形绘制。";}
                }
                if(face==null)notice="字体资源缺失，使用微软雅黑回退："+role.Family;
            }
            face??=SKTypeface.FromFamilyName(notice==null?role.Family:"Microsoft YaHei",Style(role.Weight))??SKTypeface.Default;
            return new(face,fingerprint??$"system:{face.FamilyName}:{face.FontStyle.Weight}:{role.FaceIndex}",notice);
        }
        public static Lease Acquire(StructuredScoreFontRole role,string sample="")
        {
            role??=new();role.Validate();sample??="";
            var lease=Borrow(role);
            // 整个角色采用同一个实际回退，量字与绘制绝不选择不同字体。
            // 缺字取决于实际文字，不能把小谱预热的回退结论缓存到其它歌谱。
            try
            {
                int missing=sample.Length==0?0:lease.Face.GetGlyphs(sample).Count(g=>g==0);
                if(missing>0)
                {
                    var fallback=Borrow(new(){Family="Microsoft YaHei",Weight=role.Weight,FaceIndex=role.FaceIndex});
                    try
                    {
                        if(fallback.Face.GetGlyphs(sample).Count(g=>g==0)<missing)
                        {
                            lease.Dispose();
                            fallback.Notice="所选字体缺少字形，本角色使用微软雅黑回退。";
                            return fallback;
                        }
                    }
                    catch{fallback.Dispose();throw;}
                    fallback.Dispose();
                }
                return lease;
            }
            catch{lease.Dispose();throw;}
        }
    }
}
