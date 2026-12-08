using SkiaSharp;

namespace LiveCG.Core;

/// <summary>Deterministic playback of an authored focus sequence for a media file.</summary>
internal sealed class BlurFocusVideo : IDisposable
{
    private readonly SKImage _original,_blur;
    private readonly Dictionary<BlurFocusGraphic,SKImage> _graphics=[];
    private readonly (EffectRegion Region,BlurFocusStep Step)[] _steps;
    private readonly int _transition,_stepFrames;

    public BlurFocusVideo(SKBitmap source,BlurFocus settings,IReadOnlyList<EffectRegion> regions,int fps)
    {
        _original=SKImage.FromBitmap(source);
        _transition=settings.FramesAt(fps);
        _stepFrames=_transition+fps;
        _steps=settings.Steps.Select(step=>(regions.First(region=>region.Id==step.RegionId),step)).ToArray();
        using var bitmap=new SKBitmap(source.Width,source.Height);
        bitmap.Erase(SKColors.Transparent);
        using(var canvas=new SKCanvas(bitmap))
        using(var filter=SKImageFilter.CreateBlur((float)settings.BlurPixels,(float)settings.BlurPixels,SKShaderTileMode.Decal))
        using(var paint=new SKPaint{ImageFilter=filter})
        {
            if(!settings.WholeFrame)
            {
                var area=regions.First(region=>region.Id==settings.BackgroundId);
                using var path=RegionMask.Create(area.Shape,area.Bounds.Pixels(source.Width,source.Height),area.Points);
                canvas.ClipPath(path,antialias:true);
            }
            if(settings.BlurPixels>0)canvas.DrawImage(_original,0,0,paint);
        }
        _blur=SKImage.FromBitmap(bitmap);
    }

    public SKBitmap Render(int frame)
    {
        var index=frame/_stepFrames;
        var progress=Math.Min(1,(frame%_stepFrames+1d)/_transition);
        var weight=progress*progress*(3-2*progress);
        var blur=index==0?weight:index==_steps.Length?1-weight:1;
        var result=new SKBitmap(_original.Width,_original.Height);
        using var canvas=new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawImage(_original,0,0);
        using(var overlay=new SKPaint{BlendMode=SKBlendMode.SrcATop,Color=SKColors.White.WithAlpha((byte)Math.Round(blur*255))})
            canvas.DrawImage(_blur,0,0,overlay);
        var layers=new List<(EffectRegion,BlurFocusStep,double,double)>(2);
        if(index>0&&index<=_steps.Length&&weight<1)
        {
            var (region,step)=_steps[index-1];
            layers.Add((region,step,1-weight,step.Graphic is null?0:1));
        }
        if(index<_steps.Length)
        {
            var (region,step)=_steps[index];
            layers.Add((region,step,weight,step.Graphic is null?0:weight));
        }
        BlurFocusPainter.DrawHighlights(canvas,_original,_original.Width,_original.Height,1,layers,Graphic);
        return result;
    }

    private SKImage Graphic(BlurFocusGraphic graphic)
    {
        if(_graphics.TryGetValue(graphic,out var image))return image;
        if(_graphics.Count>=4){foreach(var old in _graphics.Values)old.Dispose();_graphics.Clear();}
        using var bitmap=SKBitmap.Decode(graphic.Decode())??throw new InvalidDataException("강조 교체 이미지를 열 수 없습니다.");
        image=SKImage.FromBitmap(bitmap);_graphics.Add(graphic,image);return image;
    }

    public void Dispose()
    {
        foreach(var graphic in _graphics.Values)graphic.Dispose();
        _original.Dispose();_blur.Dispose();
    }
}
