using SkiaSharp;

namespace LiveCG.Core;

public static class BlurFocusPainter
{
    public static void DrawHighlights(SKCanvas canvas,SKImage image,int sourceWidth,int sourceHeight,float sourceRatio,
        IEnumerable<(EffectRegion Region,BlurFocusStep Step,double Weight,double Swap)> layers,Func<BlurFocusGraphic,SKImage> graphicImage)
    {
        SKRect Pixels(NormalizedRect bounds)=>SKRect.Create((float)(bounds.X*image.Width),(float)(bounds.Y*image.Height),
            (float)(bounds.Width*image.Width),(float)(bounds.Height*image.Height));
        foreach (var (region, step, weight, swap) in layers)
        {
            if (weight <= 0) continue;
            var highlight=step.HighlightFrame(region.Bounds,sourceWidth,sourceHeight);
            var current=Pixels(BlurFocusStep.Interpolate(region.Bounds,highlight.Bounds,weight));
            var bounds = Pixels(region.Bounds);
            var scale=current.Width/bounds.Width;
            var (angle,offset,opacity)=step.MotionAt(weight);
            void TransformMotion()
            {
                canvas.Translate(0,(float)offset*bounds.Height);
                if(angle!=0)canvas.RotateDegrees((float)angle,current.MidX,current.MidY);
            }
            var mixing = swap is > 0 and < 1;
            if (mixing) canvas.SaveLayer();
            using var paint = new SKPaint();
            if (swap < 1)
            {
                canvas.Save();
                TransformMotion();
                canvas.Translate(current.Left,current.Top);
                canvas.Scale(scale);
                canvas.Translate(-bounds.Left,-bounds.Top);
                using var path=RegionMask.Create(region.Shape,bounds,region.Points);
                var visible=Pixels(BlurFocusStep.Interpolate(region.Bounds,highlight.Visible,weight));
                var trim=SKRect.Create(bounds.Left+(visible.Left-current.Left)/scale,bounds.Top+(visible.Top-current.Top)/scale,
                    visible.Width/scale,visible.Height/scale);
                canvas.Save();
                if(step.Crop is not null)canvas.ClipRect(trim,antialias:true);
                canvas.ClipPath(path, antialias: true);
                paint.Color = SKColors.White.WithAlpha((byte)Math.Round(255 * opacity * (1 - swap)));
                canvas.DrawImage(image, 0, 0, paint);
                canvas.Restore();
                if(step.Stroke is { Highlight:true } stroke)
                {
                    using var outline=StrokePaint(stroke,opacity*(1-swap),sourceRatio/scale);
                    if(step.Crop is not null&&region.Shape==RegionShape.Rectangle)canvas.DrawRect(trim,outline);
                    else
                    {
                        if(step.Crop is not null){trim.Inflate(outline.StrokeWidth/2,outline.StrokeWidth/2);canvas.ClipRect(trim,antialias:true);}
                        canvas.DrawPath(path,outline);
                    }
                }
                canvas.Restore();
            }
            if (swap > 0 && step.Graphic is { } graphic)
            {
                canvas.Save();
                TransformMotion();
                paint.Color = SKColors.White.WithAlpha((byte)Math.Round(255 * opacity * swap));
                if (mixing) paint.BlendMode = SKBlendMode.Plus;
                var end=step.GraphicFrame(highlight);
                var start=end.At(BlurFocusStep.GraphicStartBounds(region.Bounds,highlight.Bounds,end.Visible));
                var rect=Pixels(BlurFocusStep.Interpolate(start.Bounds,end.Bounds,weight));
                var visible=Pixels(BlurFocusStep.Interpolate(start.Visible,end.Visible,weight));
                canvas.Save();
                if(end.Visible!=end.Bounds)canvas.ClipRect(visible,antialias:true);
                canvas.DrawImage(graphicImage(graphic),rect,new SKSamplingOptions(SKFilterMode.Linear),paint);
                canvas.Restore();
                if(step.Stroke is { Graphic:true } stroke)
                {
                    using var outline=StrokePaint(stroke,opacity*swap,sourceRatio);
                    if(mixing)outline.BlendMode=SKBlendMode.Plus;
                    canvas.DrawRect(visible,outline);
                }
                canvas.Restore();
            }
            if (mixing) canvas.Restore();
        }
    }

    private static SKPaint StrokePaint(BlurFocusStroke stroke,double opacity,float ratio)
    {
        var color=SKColor.Parse(stroke.Color);
        return new(){Color=color.WithAlpha((byte)Math.Round(color.Alpha*opacity)),Style=SKPaintStyle.Stroke,
            StrokeWidth=(float)(stroke.Width*ratio),IsAntialias=true};
    }
}
