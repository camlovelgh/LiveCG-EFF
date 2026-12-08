using System.Numerics;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace LiveCG.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackgroundRepairMode { Default, Automatic, Nearby, Solid }

public sealed record BackgroundRepairSettings
{
    public BackgroundRepairMode Mode { get; init; }
    public RegionPoint? First { get; init; }
    public RegionPoint? Last { get; init; }

    public void Validate()
    {
        static bool Valid(RegionPoint? p) => p is null || p.X is >=0 and <=1 && p.Y is >=0 and <=1;
        if (!Enum.IsDefined(Mode) || !Valid(First) || !Valid(Last))
            throw new InvalidDataException("배경 복원 설정을 확인하세요.");
    }
}

public static class BackgroundRepair
{
    private readonly record struct Sample(float X,float Y,Vector3 Color);
    private static Vector3 Rgb(SKColor c)=>new(c.Red,c.Green,c.Blue);
    private static SKColor Color(Vector3 value)
    {
        static byte Channel(float v)=>(byte)Math.Clamp(MathF.Round(v),0,255);
        return new(Channel(value.X),Channel(value.Y),Channel(value.Z));
    }

    // A plane in source-image coordinates models straight gradients in any direction.
    internal static Func<int,int,SKColor>? Gradient(SKBitmap image,MaskBuffer? mask=null)
    {
        var samples=new List<Sample>();
        var step=Math.Max(1,(int)Math.Ceiling(Math.Sqrt((long)image.Width*image.Height/2600d)));
        var maxX=Math.Max(1,image.Width-1);
        var maxY=Math.Max(1,image.Height-1);
        void Add(int x,int y)
        {
            if(mask is not null&&mask.Alpha[y*image.Width+x]>3)return;
            var value=image.GetPixel(x,y);
            if(value.Alpha==255)samples.Add(new(x/(float)maxX,y/(float)maxY,Rgb(value)));
        }
        for(var x=0;x<image.Width;x+=step){Add(x,0);Add(x,image.Height-1);}
        for(var y=1;y<image.Height-1;y+=step){Add(0,y);Add(image.Width-1,y);}
        if(mask is not null)
            for(var y=step;y<image.Height-1;y+=step)
                for(var x=step;x<image.Width-1;x+=step)Add(x,y);
        if(samples.Count<10)return null;
        var plane=Fit(samples);
        if(plane is null)return null;
        var clean=samples.Where(s=>Vector3.Distance(s.Color,plane(s.X,s.Y))<=9).ToList();
        if(clean.Count<samples.Count*.78)return null;
        var fitted=Fit(clean);
        if(fitted is null||Vector3.Distance(fitted(0,0),fitted(1,0))+Vector3.Distance(fitted(0,0),fitted(0,1))<6)return null;
        return (x,y)=>Color(fitted(x/(float)maxX,y/(float)maxY));
    }

    private static Func<float,float,Vector3>? Fit(List<Sample> samples)
    {
        var cx=samples.Average(s=>s.X);
        var cy=samples.Average(s=>s.Y);
        var mean=Vector3.Zero;
        foreach(var s in samples)mean+=s.Color;
        mean/=samples.Count;
        float xx=0,yy=0,xy=0;
        var rx=Vector3.Zero;
        var ry=Vector3.Zero;
        foreach(var s in samples)
        {
            var x=s.X-cx;
            var y=s.Y-cy;
            xx+=x*x;yy+=y*y;xy+=x*y;
            rx+=s.Color*x;ry+=s.Color*y;
        }
        var determinant=xx*yy-xy*xy;
        if(determinant<1e-7)return null;
        var gx=(rx*yy-ry*xy)/determinant;
        var gy=(ry*xx-rx*xy)/determinant;
        return (x,y)=>mean+gx*(x-cx)+gy*(y-cy);
    }

    public static SKBitmap Reconstruct(SKBitmap source,MaskBuffer erase,SKColor fallback,BackgroundRepairSettings settings)
    {
        var result=source.Copy();
        if(erase.Width!=source.Width||erase.Height!=source.Height)return result;
        Func<int,int,SKColor>? colorAt=null;
        if(settings.Mode!=BackgroundRepairMode.Solid)
        {
            if(settings.First is { } first&&settings.Last is { } last)
            {
                var a=new Vector2((float)(first.X*(source.Width-1)),(float)(first.Y*(source.Height-1)));
                var b=new Vector2((float)(last.X*(source.Width-1)),(float)(last.Y*(source.Height-1)));
                var delta=b-a;
                if(delta.LengthSquared()>=1)
                {
                    var start=Rgb(source.GetPixel((int)a.X,(int)a.Y));
                    var end=Rgb(source.GetPixel((int)b.X,(int)b.Y));
                    colorAt=(x,y)=>Color(Vector3.Lerp(start,end,Math.Clamp(Vector2.Dot(new Vector2(x,y)-a,delta)/delta.LengthSquared(),0,1)));
                }
            }
            colorAt??=settings.Mode==BackgroundRepairMode.Nearby
                ? (x,y)=>Nearby(source,erase,x,y,fallback)
                : Gradient(source,erase);
        }
        for(var y=0;y<source.Height;y++)
        for(var x=0;x<source.Width;x++)
        {
            if(erase.Alpha[y*source.Width+x]==0)continue;
            var original=source.GetPixel(x,y);
            var fill=colorAt?.Invoke(x,y)??fallback;
            result.SetPixel(x,y,fill.WithAlpha(Math.Min(fill.Alpha,original.Alpha)));
        }
        return result;
    }

    private static SKColor Nearby(SKBitmap source,MaskBuffer erase,int x,int y,SKColor fallback)
    {
        const int reach=48;
        var total=Vector3.Zero;
        var weight=0f;
        void SampleDirection(int dx,int dy)
        {
            for(var j=1;j<=reach;j++)
            {
                var px=x+j*dx;var py=y+j*dy;
                if(px<0||py<0||px>=source.Width||py>=source.Height)return;
                if(erase.Alpha[py*source.Width+px]>3)continue;
                var sample=source.GetPixel(px,py);
                if(sample.Alpha==0)return;
                var contribution=1f/j;
                total+=Rgb(sample)*contribution;
                weight+=contribution;
                return;
            }
        }
        SampleDirection(-1,0);SampleDirection(1,0);SampleDirection(0,-1);SampleDirection(0,1);
        return weight==0?fallback:Color(total/weight);
    }
}
