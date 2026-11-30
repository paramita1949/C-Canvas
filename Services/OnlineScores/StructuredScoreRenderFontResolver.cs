using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SkiaSharp;
using ImageColorChanger.Core;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>复用已登记资源。字体由单次作业拥有；全局清缓存不会释放在用Typeface。</summary>
    public static class StructuredScoreRenderFontResolver
    {
        private static readonly object CatalogGate=new();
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
            public SKTypeface Face { get; }
            public string Fingerprint { get; }
            public string Notice { get; }
            internal Lease(SKTypeface face,string fingerprint,string notice){Face=face;Fingerprint=fingerprint;Notice=notice;}
            public void Dispose(){if(Face!=SKTypeface.Default)Face.Dispose();}
        }
        public static Lease Acquire(StructuredScoreFontRole role,string sample="")
        {
            role??=new();role.Validate();SKTypeface face=null;string fingerprint=null,notice=null;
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
            var style=role.Weight switch {"Bold"=>SKFontStyle.Bold,"SemiBold"=>new SKFontStyle(600,5,SKFontStyleSlant.Upright),"Light"=>new SKFontStyle(300,5,SKFontStyleSlant.Upright),_=>SKFontStyle.Normal};
            face??=SKTypeface.FromFamilyName(notice==null?role.Family:"Microsoft YaHei",style)??SKTypeface.Default;
            // 整个角色采用同一个实际回退，量字与绘制绝不选择不同字体。
            if(sample.Length>0&&face.GetGlyphs(sample).Any(g=>g==0))
            {
                var fallback=SKTypeface.FromFamilyName("Microsoft YaHei",style);
                if(fallback!=null&&fallback.GetGlyphs(sample).Count(g=>g==0)<face.GetGlyphs(sample).Count(g=>g==0))
                {if(face!=SKTypeface.Default)face.Dispose();face=fallback;fingerprint=null;notice="所选字体缺少字形，本角色使用微软雅黑回退。";}
                else fallback?.Dispose();
            }
            return new(face,fingerprint??$"system:{face.FamilyName}:{face.FontStyle.Weight}:{role.FaceIndex}",notice);
        }
    }
}
