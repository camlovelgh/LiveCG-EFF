using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LiveCG.Core;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace LiveCG.App;

internal sealed class BlurFocusPreview : SKElement, IDisposable
{
    private readonly SKImage _image;
    private readonly int _width,_height;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private readonly Dictionary<Guid, double> _from = new();
    private readonly Dictionary<Guid, double> _graphicFrom = new();
    private readonly Dictionary<string, SKImage> _graphics = new();
    private SKImage? _blurred;
    private double _cachedAmount = -1;
    private double _duration = .45;
    private bool _shown;
    private double _blurFrom;
    private double? _scrub;
    private int _handleX,_handleY;
    private SKPoint _dragStart;
    private NormalizedRect? _dragBounds;
    public bool WholeFrame { get; set; }
    public EffectRegion? BackgroundRegion { get; set; }
    public IReadOnlyList<(EffectRegion Region, BlurFocusStep Step)> Steps { get; set; } = [];
    public double BlurAmount { get; set; }
    public Guid? Active { get; private set; }
    public bool IsClean { get; private set; } = true;
    public bool EditPlacement { get; set; }
    public event Action<NormalizedRect>? PlacementChanged;

    public BlurFocusPreview(ImageJob job)
    {
        using var source = SourceImage.Read(job);
        _width=source.Width;_height=source.Height;
        var ratio = Math.Min(1d, 1024d / Math.Max(source.Width, source.Height));
        using var scaled = new SKBitmap(Math.Max(1, (int)Math.Round(source.Width * ratio)),
            Math.Max(1, (int)Math.Round(source.Height * ratio)), SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(scaled))
        using (var image = SKImage.FromBitmap(source))
            canvas.DrawImage(image, SKRect.Create(scaled.Width, scaled.Height), new SKSamplingOptions(SKFilterMode.Linear));
        _image = SKImage.FromBitmap(scaled);
        SourceRatio = ratio;
        _timer.Tick += (_, _) =>
        {
            if (Elapsed >= _duration) _timer.Stop();
            InvalidateVisual();
        };
        MouseLeftButtonDown+=(_,e)=>{if(BeginPlacement(Normalize(e.GetPosition(this)))){CaptureMouse();e.Handled=true;}};
        MouseMove+=(_,e)=>{if(_dragBounds is not null)MovePlacement(Normalize(e.GetPosition(this)));};
        MouseLeftButtonUp+=(_,_)=>{if(_dragBounds is not null){EndPlacement();ReleaseMouseCapture();}};
        LostMouseCapture+=(_,_)=>EndPlacement();
    }

    private double SourceRatio { get; }
    private double Elapsed => _scrub ?? (_clock.IsRunning ? _clock.Elapsed.TotalSeconds : _duration);
    private double MotionEase(double elapsed) => Ease(Math.Clamp(elapsed / _duration, 0, 1));
    private double Weight(Guid id, double eased) =>
        _from.GetValueOrDefault(id) * (1 - eased) + (Active == id ? eased : 0);
    private double GraphicWeight(BlurFocusStep step, double motionEase)
    {
        if(step.Graphic is null)return 0;
        var before=_graphicFrom.GetValueOrDefault(step.RegionId);
        return Active==step.RegionId?before+(1-before)*motionEase:before;
    }
    private static double Ease(double p) => p * p * (3 - 2 * p);
    private double BlurWeight(double eased) => _blurFrom * (1 - eased) + (IsClean ? 0 : eased);

    public void Select(Guid? next, double duration, bool animate, bool clean = false)
    {
        if (_shown && next == Active && clean == IsClean && animate) return;
        var elapsed = Elapsed;
        var eased = MotionEase(elapsed);
        _blurFrom = BlurWeight(eased);
        var previous = Steps.ToDictionary(step => step.Step.RegionId, step => (Weight(step.Step.RegionId, eased), GraphicWeight(step.Step,eased)));
        _from.Clear();
        _graphicFrom.Clear();
        foreach (var (key, state) in previous)
            if (animate && state.Item1 > 0){_from.Add(key,state.Item1);_graphicFrom.Add(key,state.Item2);}
        _scrub=null;
        Active = next;
        IsClean = clean;
        _shown = true;
        _duration = duration;
        if (animate) { _clock.Restart(); _timer.Start(); }
        else { _clock.Reset(); _timer.Stop(); }
        InvalidateVisual();
    }

    public void Scrub(Guid id, double duration, double progress)
    {
        Select(id, duration, false);
        _from.Clear();_graphicFrom.Clear();_blurFrom=0;
        _scrub = Math.Clamp(progress, 0, 1) * _duration;
        InvalidateVisual();
    }

    private SKPoint Normalize(Point point)
    {
        var fit=Math.Max(.001,Math.Min(ActualWidth/_image.Width,ActualHeight/_image.Height));
        var width=_image.Width*fit;var height=_image.Height*fit;
        return new((float)((point.X-(ActualWidth-width)/2)/width),(float)((point.Y-(ActualHeight-height)/2)/height));
    }

    private NormalizedRect? ActiveGraphicBounds()
    {
        var (region,step)=Steps.FirstOrDefault(item=>item.Step.RegionId==Active);
        return step?.Graphic is null?null:step.GraphicTargetBounds(step.TargetBounds(region.Bounds,_width,_height));
    }

    internal bool BeginPlacement(SKPoint point)
    {
        if(!EditPlacement||ActiveGraphicBounds() is not { } b)return false;
        var fit=Math.Min(ActualWidth/_image.Width,ActualHeight/_image.Height);
        var marginX=Math.Min(b.Width/3,8/Math.Max(1,_image.Width*fit));
        var marginY=Math.Min(b.Height/3,8/Math.Max(1,_image.Height*fit));
        _handleX=Math.Abs(point.X-b.X)<marginX?-1:Math.Abs(point.X-b.X-b.Width)<marginX?1:0;
        _handleY=Math.Abs(point.Y-b.Y)<marginY?-1:Math.Abs(point.Y-b.Y-b.Height)<marginY?1:0;
        if((_handleX==0||_handleY==0)&&(point.X<b.X||point.Y<b.Y||point.X>b.X+b.Width||point.Y>b.Y+b.Height))return false;
        _dragStart=point;
        _dragBounds=b;
        return true;
    }

    internal void MovePlacement(SKPoint point)
    {
        if(_dragBounds is not { } b)return;
        var dx=point.X-_dragStart.X;var dy=point.Y-_dragStart.Y;
        if(_handleX==0||_handleY==0)
        {
            PlacementChanged?.Invoke(new NormalizedRect(Math.Clamp(b.X+dx,0,1-b.Width),Math.Clamp(b.Y+dy,0,1-b.Height),b.Width,b.Height).Clamp());
            return;
        }
        var baseX=_handleX>0?b.X:b.X+b.Width;
        var baseY=_handleY>0?b.Y:b.Y+b.Height;
        var max=Math.Min((_handleX>0?1-baseX:baseX)/b.Width,(_handleY>0?1-baseY:baseY)/b.Height);
        var sx=_handleX*dx/b.Width;var sy=_handleY*dy/b.Height;
        var scale=Math.Clamp(1+(Math.Abs(sx)>Math.Abs(sy)?sx:sy),Math.Min(max,Math.Max(.001/b.Width,.001/b.Height)),max);
        var w=b.Width*scale;var h=b.Height*scale;
        PlacementChanged?.Invoke(new NormalizedRect(_handleX>0?baseX:baseX-w,_handleY>0?baseY:baseY-h,w,h).Clamp());
    }

    internal void EndPlacement()=>_dragBounds=null;

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        var canvas = e.Surface.Canvas;
        canvas.Clear(new SKColor(22, 27, 34));
        var fit = Math.Min((float)e.Info.Width / _image.Width, (float)e.Info.Height / _image.Height);
        canvas.Translate((e.Info.Width - _image.Width * fit) / 2, (e.Info.Height - _image.Height * fit) / 2);
        canvas.Scale(fit);
        canvas.SaveLayer();
        canvas.DrawImage(_image, 0, 0);
        var elapsed = Elapsed;
        if ((!WholeFrame && BackgroundRegion is null) || !_shown || (IsClean && elapsed >= _duration))
        {
            canvas.Restore();
            return;
        }
        var eased = MotionEase(elapsed);
        var amount = BlurAmount * BlurWeight(eased);
        if (amount > 0)
        {
            canvas.Save();
            if (!WholeFrame && BackgroundRegion is { } background)
            {
                using var path = PathFor(background);
                canvas.ClipPath(path, antialias: true);
            }
            using var blend = new SKPaint { BlendMode = SKBlendMode.SrcATop };
            canvas.DrawImage(BlurredImage(amount), 0, 0, blend);
            canvas.Restore();
        }
        foreach (var (region, step) in Steps.OrderBy(step => step.Step.RegionId == Active))
        {
            var weight = Weight(step.RegionId, eased);
            if (weight <= 0) continue;
            var target=step.TargetBounds(region.Bounds,_width,_height);
            var current=Pixels(BlurFocusStep.Interpolate(region.Bounds,target,weight));
            var swap = GraphicWeight(step,eased);
            var bounds = Bounds(region);
            var scale=current.Width/bounds.Width;
            var mixing = swap is > 0 and < 1;
            if (mixing) canvas.SaveLayer();
            using var paint = new SKPaint();
            if (swap < 1)
            {
                canvas.Save();
                canvas.Translate(current.Left,current.Top);
                canvas.Scale(scale);
                canvas.Translate(-bounds.Left,-bounds.Top);
                using var path = PathFor(region);
                canvas.Save();
                canvas.ClipPath(path, antialias: true);
                paint.Color = SKColors.White.WithAlpha((byte)Math.Round(255 * weight * (1 - swap)));
                canvas.DrawImage(_image, 0, 0, paint);
                canvas.Restore();
                if(step.Stroke is { } stroke)
                {
                    using var outline=StrokePaint(stroke,weight*(1-swap),(float)SourceRatio/scale);
                    canvas.DrawPath(path,outline);
                }
                canvas.Restore();
            }
            if (swap > 0 && step.Graphic is { } graphic)
            {
                paint.Color = SKColors.White.WithAlpha((byte)Math.Round(255 * weight * swap));
                if (mixing) paint.BlendMode = SKBlendMode.Plus;
                var end=step.GraphicTargetBounds(target);
                var rect=Pixels(BlurFocusStep.Interpolate(BlurFocusStep.GraphicStartBounds(region.Bounds,target,end),end,weight));
                canvas.DrawImage(GraphicImage(graphic),rect,new SKSamplingOptions(SKFilterMode.Linear),paint);
                if(step.Stroke is { } stroke)
                {
                    using var outline=StrokePaint(stroke,weight*swap,(float)SourceRatio);
                    if(mixing)outline.BlendMode=SKBlendMode.Plus;
                    canvas.DrawRect(rect,outline);
                }
            }
            if (mixing) canvas.Restore();
        }
        canvas.Restore();
        if(EditPlacement&&ActiveGraphicBounds() is { } selected)
        {
            var box=Pixels(selected);
            using var outline=new SKPaint{Color=new SKColor(84,230,185),IsAntialias=true,Style=SKPaintStyle.Stroke,StrokeWidth=2/fit};
            canvas.DrawRect(box,outline);
            outline.Style=SKPaintStyle.Fill;
            foreach(var x in new[]{box.Left,box.Right})
                foreach(var y in new[]{box.Top,box.Bottom})canvas.DrawRect(SKRect.Create(x-4/fit,y-4/fit,8/fit,8/fit),outline);
        }
    }

    private SKImage GraphicImage(BlurFocusGraphic graphic)
    {
        if(_graphics.TryGetValue(graphic.Png,out var image))return image;
        if(_graphics.Count>=4){foreach(var cached in _graphics.Values)cached.Dispose();_graphics.Clear();}
        using var bitmap=SKBitmap.Decode(graphic.Decode())??throw new InvalidDataException("강조 교체 이미지를 열 수 없습니다.");
        image=SKImage.FromBitmap(bitmap);
        _graphics.Add(graphic.Png,image);
        return image;
    }

    private SKRect Bounds(EffectRegion region) => region.Bounds.Pixels(_image.Width, _image.Height);
    private SKRect Pixels(NormalizedRect bounds)=>SKRect.Create((float)(bounds.X*_image.Width),(float)(bounds.Y*_image.Height),
        (float)(bounds.Width*_image.Width),(float)(bounds.Height*_image.Height));
    private static SKPaint StrokePaint(BlurFocusStroke stroke,double opacity,float ratio)
    {
        var color=SKColor.Parse(stroke.Color);
        return new(){Color=color.WithAlpha((byte)Math.Round(color.Alpha*opacity)),Style=SKPaintStyle.Stroke,
            StrokeWidth=(float)(stroke.Width*ratio),IsAntialias=true};
    }
    private SKPath PathFor(EffectRegion region) => RegionMask.Create(region.Shape, Bounds(region), region.Points);

    private SKImage BlurredImage(double amount)
    {
        if (_blurred is not null && _cachedAmount == amount) return _blurred;
        using var surface = SKSurface.Create(new SKImageInfo(_image.Width, _image.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        var sigma = (float)(amount * SourceRatio);
        using var blur = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Decal);
        using var paint = new SKPaint { ImageFilter = blur };
        surface.Canvas.DrawImage(_image, 0, 0, paint);
        var replacement = surface.Snapshot();
        _blurred?.Dispose();
        _blurred = replacement;
        _cachedAmount = amount;
        return replacement;
    }

    public void Dispose()
    {
        _timer.Stop();
        _blurred?.Dispose();
        foreach(var graphic in _graphics.Values)graphic.Dispose();
        _image.Dispose();
    }
}
