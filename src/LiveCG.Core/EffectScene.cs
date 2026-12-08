using SkiaSharp;

namespace LiveCG.Core;

/// <summary>One immutable source with cached raster regions. Used by preview and encoder.</summary>
public sealed partial class EffectScene : IDisposable
{
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear);
    private static readonly byte[] SupportAlpha=Enumerable.Range(0,256).Select(i=>(byte)(i==0?0:255)).ToArray();
    private static readonly byte[] WhiteTable=Enumerable.Repeat((byte)255,256).ToArray();
    private static void MakeSupport(SKBitmap bitmap)
    {using var image=SKImage.FromBitmap(bitmap);using var filter=SKColorFilter.CreateTable(SupportAlpha,WhiteTable,WhiteTable,WhiteTable);using var paint=new SKPaint{ColorFilter=filter,BlendMode=SKBlendMode.Src};using var canvas=new SKCanvas(bitmap);canvas.DrawImage(image,0,0,paint);}
    private readonly SKBitmap _source;
    private readonly SKImage _image;
    private readonly Dictionary<Guid, Layer> _layers = [];
    public int Width => _source.Width;
    public int Height => _source.Height;
    public SKBitmap OriginalFrame()=>_source.Copy();
    public int DigitCount(EffectRegion region)=>GetLayer(region).Digits.Count;
    public IReadOnlyList<SKRect> DigitBounds(EffectRegion region)=>GetLayer(region).Digits.ToArray();
    public void DrawSource(SKCanvas canvas)=>DrawOriginal(canvas,0,0,null);
    public EffectScene(SKBitmap source) { _source = source; _image = SKImage.FromBitmap(source); }

    public void Validate(IReadOnlyList<EffectRegion> regions)
    {
        LayerGraph.Validate(regions);
        foreach (var region in regions.Where(r => LayerGraph.Visible(r,regions)))
        {
            region.Validate();
            if (region.Clips.Any(c => c.Enabled && c.Options.Kind == EffectKind.DigitRoll) && GetLayer(region).Digits.Count == 0)
                throw new InvalidDataException($"{region.Name}: 롤링할 숫자 칸을 찾을 수 없습니다. 단색 배경의 숫자만 포함하도록 영역을 다시 지정하세요.");
        }
    }

    public SKBitmap Render(IReadOnlyList<EffectRegion> regions, VideoOptions video, double time, int maxWidth = 0)
    {
        var width = maxWidth > 0 ? Math.Min(maxWidth, Width) : Width;
        var height = Math.Max(1, (int)Math.Round((double)Height * width / Width));
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent); canvas.Scale((float)width / Width);
        Draw(canvas, regions, time); return bitmap;
    }

    private static bool Identity(MotionState s)=>s.Alpha==1&&s.Scale==1&&s.ScaleX==1&&s.ScaleY==1&&s.X==0&&s.Y==0&&s.Angle==0&&!s.HasCrop&&!s.HasReveal;
    private static void ClipCrop(SKCanvas canvas,SKRect bounds,MotionState s)
    {if(s.HasCrop)canvas.ClipRect(SKRect.Create(bounds.Left+bounds.Width*s.CropLeft,bounds.Top+bounds.Height*s.CropTop,Math.Max(0,bounds.Width*(1-s.CropLeft-s.CropRight)),Math.Max(0,bounds.Height*(1-s.CropTop-s.CropBottom))));}
    private static bool NumericAt(IReadOnlyList<EffectClip> clips, Layer layer, double time) =>
        layer.Digits.Count > 0 && clips.Any(c => c.Options.Kind is EffectKind.DigitRoll or EffectKind.Bounce && time >= c.Start && time < c.End);

    private bool DrawStaticDecorations(SKCanvas canvas,IReadOnlyList<EffectRegion> regions,double time)
    {
        if(regions.Any(r=>r.ParentId is null&&!r.Enabled)||regions.Where(r=>LayerGraph.Visible(r,regions)).Any(r=>r.Masks.Any(m=>m.Enabled)))return false;
        var items=regions.Where(r=>LayerGraph.Visible(r,regions)).Select(r=>(Region:r,Layer:GetLayer(r),Clips:ClipTiming.EffectiveClips(r.Clips,time))).ToList();
        if(items.Any(x=>!Identity(Evaluate(x.Clips,time,x.Layer.Bounds,x.Layer.Digits.Count>0))||x.Clips.Any(c=>c.Options.Kind is EffectKind.DigitRoll or EffectKind.Bounce&&time>=c.Start&&time<c.End)))return false;
        DrawOriginal(canvas,0,0,null);
        foreach(var item in items.AsEnumerable().Reverse()){canvas.Save();canvas.Translate(item.Layer.Bounds.Left,item.Layer.Bounds.Top);foreach(var c in item.Clips)if(time>=c.Start&&(time<c.End||ProductInfo.HoldsDecoration(c.Options.Kind)))DrawDecoration(canvas,item.Layer.Bitmap.Width,item.Layer.Bitmap.Height,c,(float)ClipTiming.Progress(c,time),1,item.Region,item.Layer.Image);canvas.Restore();}
        Prune(regions);return true;
    }
    public void Draw(SKCanvas canvas,IReadOnlyList<EffectRegion> regions,double time,bool effects=true)
    {
        if(effects&&DrawStaticDecorations(canvas,regions,time))return;
        if(regions.Any(r=>r.Role!=RegionRole.Object||r.Masks.Count>0||RegionRaster.Custom(r))){DrawGrouped(canvas,regions,time,effects);return;}
        var prepared=regions.Select((region,i)=>
        {
            var layer=GetLayer(region);var clips=ClipTiming.EffectiveClips(region.Clips,time);
            var state=effects?Evaluate(clips,time,layer.Bounds,layer.Digits.Count>0):new MotionState();
            var numeric=effects&&NumericAt(clips,layer,time);
            var decor=effects&&clips.Any(c=>!ProductInfo.NeedsLayer(c.Options.Kind)&&time>=c.Start&&(time<c.End||ProductInfo.HoldsDecoration(c.Options.Kind)));
            return(Region:region,Layer:layer,Clips:clips,State:state,Numeric:numeric,Decor:decor);
        }).ToList();
        canvas.SaveLayer();canvas.ClipRect(SKRect.Create(Width,Height));DrawOriginal(canvas,0,0,null);
        if(regions.All(r=>r.Enabled)&&prepared.All(p=>Identity(p.State)&&!p.Numeric&&!p.Decor)){canvas.Restore();Prune(regions);return;}
        // Remove all source instances before drawing any moving layer.
        foreach(var item in prepared)
        {
            if(item.Region.OverlayOnly || item.Region.Enabled && (item.Region.Background==BackgroundMode.KeepOriginal ||
                Identity(item.State) && !item.Numeric))continue;
            var layer=item.Layer;
            DrawReplacement(canvas, layer, layer.Bounds.Left, layer.Bounds.Top, item.Numeric && item.Region.Enabled);
        }
        foreach(var item in prepared.AsEnumerable().Reverse())
        {
            if(!item.Region.Enabled||item.State.Alpha<=0)continue;
            var layer=item.Layer;var state=item.State;var clips=item.Clips;
            canvas.Save();canvas.Translate(layer.Bounds.Left+layer.Bitmap.Width*state.AnchorX+state.X,layer.Bounds.Top+layer.Bitmap.Height*state.AnchorY+state.Y);
            canvas.RotateDegrees(state.Angle);canvas.Scale(state.Scale*state.ScaleX,state.Scale*state.ScaleY);canvas.Translate(-layer.Bitmap.Width*state.AnchorX,-layer.Bitmap.Height*state.AnchorY);
            ClipCrop(canvas,SKRect.Create(layer.Bitmap.Width,layer.Bitmap.Height),state);
            using var paint=new SKPaint{IsAntialias=true,Color=SKColors.White.WithAlpha((byte)(Math.Clamp(state.Alpha,0,1)*255))};
            var roll=effects?clips.LastOrDefault(c=>c.Options.Kind==EffectKind.DigitRoll&&time>=c.Start&&time<c.End):null;
            var bounce=effects?clips.LastOrDefault(c=>c.Options.Kind==EffectKind.Bounce&&time>=c.Start&&time<c.End):null;
            var special=effects?EffectMotionRenderer.Active(clips,time):null;
            if((roll is not null||bounce is not null)&&layer.Digits.Count>0)DrawDigits(canvas,layer,roll,bounce,time,paint);
            else if(special is not null)EffectMotionRenderer.Draw(canvas,layer.Image,special,time,paint);
            else if(!Identity(state)) canvas.DrawImage(layer.Image,0,0,Sampling,paint);
            if(effects)foreach(var clip in clips)
            {
                if(time<clip.Start||(time>=clip.End&&!ProductInfo.HoldsDecoration(clip.Options.Kind)))continue;
                DrawDecoration(canvas,layer.Bitmap.Width,layer.Bitmap.Height,clip,(float)ClipTiming.Progress(clip,time),state.Alpha,item.Region,layer.Image);
            }
            canvas.Restore();
        }
        canvas.Restore();Prune(regions);
    }
    private void Prune(IReadOnlyList<EffectRegion> regions)
    {var ids=regions.Select(r=>r.Id).ToHashSet();foreach(var id in _layers.Keys.Where(id=>!ids.Contains(id)).ToArray()){_layers[id].Dispose();_layers.Remove(id);}}

    private void DrawOriginal(SKCanvas canvas, float x, float y, SKPaint? paint)
    {
        var m=canvas.TotalMatrix;
        if(Math.Abs(m.ScaleX-1)<1e-6&&Math.Abs(m.ScaleY-1)<1e-6&&Math.Abs(m.SkewX)+Math.Abs(m.SkewY)<1e-6)canvas.DrawImage(_image,x,y,paint);
        else canvas.DrawImage(_image,x,y,Sampling,paint);
    }

    public static MotionState Evaluate(IEnumerable<EffectClip> clips, double time, SKRect bounds, bool digitBounce = false)
    {
        var list = ClipTiming.EffectiveClips(clips,time);
        var firstEntry = list.FirstOrDefault(c => ProductInfo.IsEntrance(c.Options.Kind)||(c.Options.Kind==EffectKind.UserMotion&&c.Motion?.Value(MotionProperty.Opacity,0)==0));
        var state = new MotionState();
        var user=list.LastOrDefault(c=>c.Options.Kind==EffectKind.UserMotion&&c.Motion is not null&&time>=c.Start);
        if(user?.Motion is { } motion)
        {
            var frame=ClipTiming.Progress(user,time)*motion.LengthFrames;
            state.X=(float)motion.Value(MotionProperty.X,frame)*bounds.Width;state.Y=(float)motion.Value(MotionProperty.Y,frame)*bounds.Height;
            state.ScaleX=(float)motion.Value(MotionProperty.ScaleX,frame);state.ScaleY=(float)motion.Value(MotionProperty.ScaleY,frame);
            state.Angle=(float)motion.Value(MotionProperty.Rotation,frame);state.Alpha=(float)motion.Value(MotionProperty.Opacity,frame);
            state.AnchorX=(float)motion.Value(MotionProperty.AnchorX,frame);state.AnchorY=(float)motion.Value(MotionProperty.AnchorY,frame);
            state.CropTop=(float)motion.Value(MotionProperty.CropTop,frame);state.CropBottom=(float)motion.Value(MotionProperty.CropBottom,frame);state.CropLeft=(float)motion.Value(MotionProperty.CropLeft,frame);state.CropRight=(float)motion.Value(MotionProperty.CropRight,frame);
        }
        if (firstEntry is not null && time < firstEntry.Start) state.Alpha = 0;
        foreach (var clip in list.Where(c => time >= c.Start))
        {
            var p = ClipTiming.Progress(clip, time);
            var power = (float)clip.Options.Power; var speed = (float)clip.Options.Speed;
            var envelope = (float)Math.Pow(Math.Sin(Math.PI * p), 2);
            if (ProductInfo.IsEntrance(clip.Options.Kind))
            {
                var q = Math.Pow(p, 1 / speed); var ease = (float)(1 - Math.Pow(1 - q, 3));
                if(time<clip.End&&EffectMotionRenderer.IsRasterEffect(clip.Options.Kind))state.HasReveal=true;
                if(clip.Options.Kind is not (EffectKind.WipeRight or EffectKind.WipeFromRight or EffectKind.WipeFromTop or EffectKind.WipeFromBottom or EffectKind.Typewriter or EffectKind.CardFlip or EffectKind.InkSpread or EffectKind.FocusPull or EffectKind.EchoTrail or EffectKind.CenterCurtain or EffectKind.VenetianShutter or EffectKind.IrisOpen or EffectKind.CharacterRotateRise or EffectKind.SplitConverge or EffectKind.TileAssemble or EffectKind.SpringDigitDrop or EffectKind.StampImpact or EffectKind.SideTabSlide))state.Alpha *= ease;
                switch (clip.Options.Kind)
                {
                    case EffectKind.RiseIn: state.Y += (1 - ease) * bounds.Height * (.65f + .4f * power); break;
                    case EffectKind.FallIn: state.Y -= (1 - ease) * bounds.Height * (.65f + .4f * power); break;
                    case EffectKind.WipeRight: state.CropRight=Math.Max(state.CropRight,1-ease); break;
                    case EffectKind.WipeFromRight: state.CropLeft=Math.Max(state.CropLeft,1-ease); break;
                    case EffectKind.WipeFromTop: state.CropBottom=Math.Max(state.CropBottom,1-ease); break;
                    case EffectKind.WipeFromBottom: state.CropTop=Math.Max(state.CropTop,1-ease); break;
                    case EffectKind.ZoomIn: state.Scale *= .12f + .88f * ease; break;
                    case EffectKind.ZoomOutIn: state.Scale *= 1 + (1 - ease) * (.4f + .45f * power); break;
                    case EffectKind.StampImpact:
                    {
                        var fq=(float)Math.Clamp(q,0,1);
                        if(fq<.38f)
                        {
                            var t=fq/.38f;var slam=t*t*t;
                            state.Scale*=1f+(.75f+.35f*power)*(1f-slam);
                            state.Angle+=-9f*(1f-slam);
                            state.Alpha*=Math.Clamp(t*2.2f,0,1);
                        }
                        else
                        {
                            var settle=(fq-.38f)/.62f;var damp=MathF.Exp(-6f*settle);
                            state.Scale*=1f-.08f*power*MathF.Sin(settle*MathF.PI*3f)*damp;
                            state.X+=MathF.Sin(settle*MathF.PI*10f)*bounds.Width*.018f*power*damp;
                            state.Y+=MathF.Cos(settle*MathF.PI*8f)*bounds.Height*.025f*power*damp;
                        }
                        break;
                    }
                    case EffectKind.SideTabSlide:
                    {
                        var fq=(float)Math.Clamp(q,0,1);const float c1=1.70158f,c3=c1+1f;
                        var backOut=1f+c3*MathF.Pow(fq-1f,3)+c1*MathF.Pow(fq-1f,2);
                        state.X-=(1f-backOut)*bounds.Width*(.9f+.25f*power);
                        state.Alpha*=Math.Clamp(fq*2.5f,0,1);
                        break;
                    }
                }
                continue;
            }
            if (time >= clip.End) continue;
            switch (clip.Options.Kind)
            {
                case EffectKind.Zoom: state.Scale *= 1 + .23f * power * (float)Math.Pow(Math.Sin(p * Math.PI * speed), 2); break;
                case EffectKind.HeartbeatPulse:
                {
                    var cyc=(float)((p*speed)%1d);
                    var beat=cyc<.22f?.11f*MathF.Sin(cyc/.22f*MathF.PI):cyc is >=.26f and <.52f?.17f*MathF.Sin((cyc-.26f)/.26f*MathF.PI):0f;
                    state.Scale*=1f+beat*power;
                    break;
                }
                case EffectKind.PopReturn:
                    var pop=1+(MotionDefinition.BannerPopScale((p*speed)%1)-1)*power;state.ScaleX*=(float)pop;state.ScaleY*=(float)pop;break;
                case EffectKind.Squash:
                    var squash=MotionDefinition.BannerSquash((p*speed)%1);state.ScaleX*=(float)(1+(squash.X-1)*power);state.ScaleY*=(float)(1+(squash.Y-1)*power);break;
                case EffectKind.Blink:
                    state.Alpha*=.12f+.88f*(.5f+.5f*MathF.Cos((float)(p*speed*Math.PI*4)));break;
                case EffectKind.Wave:
                    state.HasReveal=true;break;
                case EffectKind.Bounce when !digitBounce: state.Y -= MathF.Abs(MathF.Sin((float)p * MathF.PI * 3 * speed)) * bounds.Height * .32f * power * envelope; break;
                case EffectKind.Shake:
                    state.Angle += MathF.Sin((float)p * MathF.PI * 14 * speed) * 8 * power * envelope;
                    state.X += MathF.Sin((float)p * MathF.PI * 20 * speed) * bounds.Width * .035f * power * envelope; break;
                case EffectKind.Float:
                    state.Y -= MathF.Sin((float)p * MathF.PI * 2 * speed) * bounds.Height * .22f * power * envelope;
                    state.Angle += MathF.Sin((float)p * MathF.PI * 2 * speed) * 2 * power * envelope; break;
            }
        }
        return state;
    }

    private static void DrawDecoration(SKCanvas canvas, float width, float height, EffectClip clip, float p, float opacity, EffectRegion region,SKImage? coverage=null)
    {
        if(clip.Options.Kind==EffectKind.TravelRoute){if(clip.Route is { } route)RouteRenderer.Draw(canvas,route,width,height,p,opacity);return;}
        var power = (float)clip.Options.Power;
        var edge = Math.Clamp(Math.Min(p, 1 - p) * 9, 0, 1);
        var amplitude = Math.Min(1, .65f * power) * opacity * edge;
        var r = SKRect.Create(width, height);
        using var outline = RegionMask.Create(region.Shape, r,region.Points);
        using var paint = new SKPaint { IsAntialias = true };
        SKColor Tint(SKColor color)=>clip.Options.Color is { } text?SKColor.Parse(text).WithAlpha((byte)(SKColor.Parse(text).Alpha*color.Alpha/255)):color;
        switch (clip.Options.Kind)
        {
            case EffectKind.Sweep:
                var x = (-.4f + 1.8f * p) * width;
                canvas.Save(); canvas.ClipPath(outline, antialias: true);canvas.SaveLayer();
                using (var shader = SKShader.CreateLinearGradient(new(x - width * .14f, 0), new(x + width * .14f, height),
                    [Tint(SKColors.White).WithAlpha(0), Tint(SKColors.White.WithAlpha((byte)(245 * amplitude))), Tint(SKColors.White).WithAlpha(0)], [0, .5f, 1], SKShaderTileMode.Clamp))
                { paint.Shader = shader; canvas.DrawRect(r, paint); }
                if(coverage is not null){using var mask=new SKPaint{BlendMode=SKBlendMode.DstIn};canvas.DrawImage(coverage,SKRect.Create(width,height),mask);}canvas.Restore();canvas.Restore(); break;
            case EffectKind.Glow:
                paint.Color = Tint(new SKColor(255, 218, 88, (byte)(240 * amplitude)));
                paint.Style = SKPaintStyle.Stroke; paint.StrokeWidth = Math.Max(3, height * .07f * power);
                using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(3, height * .15f * power)))
                { paint.MaskFilter = blur; canvas.DrawPath(outline, paint); }
                paint.MaskFilter = null; paint.StrokeWidth = Math.Max(2, height * .025f); canvas.DrawPath(outline, paint);
                break;
            case EffectKind.DrawCircle:
                var circleRect=SKRect.Create(-width*.04f,-height*.08f,width*1.08f,height*1.16f);using(var circle=new SKPath()){circle.AddArc(circleRect,-90,360*p);paint.Color=Tint(new SKColor(255,88,98,(byte)(255*opacity)));paint.Style=SKPaintStyle.Stroke;paint.StrokeCap=SKStrokeCap.Round;paint.StrokeWidth=Math.Max(2,height*.035f*power);canvas.DrawPath(circle,paint);}break;
            case EffectKind.StrikeThrough:
                paint.Color=Tint(new SKColor(255,68,82,(byte)(255*opacity)));paint.Style=SKPaintStyle.Stroke;paint.StrokeCap=SKStrokeCap.Round;paint.StrokeWidth=Math.Max(2,height*.055f*power);canvas.DrawLine(0,height*.54f,width*p,height*.54f,paint);break;
            case EffectKind.Halftone:
                paint.Color=Tint(new SKColor(255,231,89,(byte)(210*amplitude)));canvas.Save();canvas.ClipPath(outline,antialias:true);
                var spacing=Math.Clamp(height/8f,5,24);var dot=Math.Max(1,spacing*.23f*power*edge);
                for(var yy=spacing*.5f;yy<height;yy+=spacing)for(var xx=spacing*.5f;xx<width;xx+=spacing)canvas.DrawCircle(xx,yy,dot,paint);
                canvas.Restore();break;
            case EffectKind.ColorSplit:
                if(coverage is not null)
                {
                    var offset=Math.Max(2,width*.012f*power);var alpha=(byte)(150*amplitude);
                    using var redFilter=SKColorFilter.CreateBlendMode(Tint(new SKColor(255,30,112,alpha)),SKBlendMode.SrcIn);
                    using var cyanFilter=SKColorFilter.CreateBlendMode(Tint(new SKColor(22,235,255,alpha)),SKBlendMode.SrcIn);
                    using var redPaint=new SKPaint{ColorFilter=redFilter,IsAntialias=true};using var cyanPaint=new SKPaint{ColorFilter=cyanFilter,IsAntialias=true};
                    canvas.Save();canvas.ClipPath(outline,antialias:true);canvas.Save();canvas.Translate(-offset,0);canvas.DrawImage(coverage,SKRect.Create(width,height),Sampling,redPaint);canvas.Restore();canvas.Save();canvas.Translate(offset,0);canvas.DrawImage(coverage,SKRect.Create(width,height),Sampling,cyanPaint);canvas.Restore();canvas.Restore();
                }
                paint.Color=Tint(new SKColor(255,255,255,(byte)(100*amplitude)));paint.StrokeWidth=Math.Max(1,height*.012f);
                for(var band=0;band<5;band++){var y=(.18f+band*.16f)*height+(float)Math.Sin(p*18+band)*height*.025f;canvas.DrawLine(width*.06f,y,width*(.3f+.12f*(band%3)),y,paint);}break;
            case EffectKind.PaperCorner:
                var fold=Math.Max(3,Math.Min(width,height)*.32f*power*(float)(.25+.75*p));using(var back=new SKPath()){back.MoveTo(width,0);back.LineTo(width-fold,0);back.LineTo(width,fold);back.Close();paint.Color=Tint(new SKColor(20,30,44,(byte)(150*opacity)));canvas.DrawPath(back,paint);}
                using(var page=new SKPath()){page.MoveTo(width,0);page.LineTo(width-fold,0);page.LineTo(width,fold);page.Close();paint.Color=Tint(new SKColor(244,247,248,(byte)(230*opacity)));canvas.DrawPath(page,paint);}
                using(var crease=new SKPaint{Color=Tint(new SKColor(125,138,145,(byte)(190*opacity))),IsAntialias=true,Style=SKPaintStyle.Stroke,StrokeWidth=Math.Max(1,height*.012f)})canvas.DrawLine(width-fold,0,width,fold,crease);break;
            case EffectKind.Border:
                paint.Style = SKPaintStyle.Stroke; paint.StrokeWidth = Math.Max(3, height * .065f * power);
                using (var shader = SKShader.CreateSweepGradient(new(width / 2, height / 2),
                    [Tint(new SKColor(255, 211, 67, (byte)(255 * amplitude))), Tint(new SKColor(255, 255, 255, (byte)(255 * amplitude))), Tint(new SKColor(255, 211, 67, 30))],
                    [0, .3f, 1], SKShaderTileMode.Clamp, p * 360, p * 360 + 360))
                { paint.Shader = shader; canvas.DrawPath(outline, paint); }
                break;
            case EffectKind.Ripple:
                paint.Style = SKPaintStyle.Stroke; paint.StrokeWidth = Math.Max(4, Math.Min(width, height) * .10f * power);
                paint.Color = Tint(new SKColor(255, 225, 120, (byte)(240 * (1 - p) * amplitude)));
                var rippleRadius = MathF.Sqrt(width * width + height * height) * .5f + p * Math.Min(width, height) * .65f * power;
                canvas.DrawCircle(width / 2, height / 2, rippleRadius, paint);
                break;
            case EffectKind.Rays:
                paint.StrokeWidth = Math.Max(2, height * .04f * power); paint.StrokeCap = SKStrokeCap.Round;
                paint.Color = Tint(new SKColor(255, 229, 99, (byte)(255 * amplitude)));
                for (var i = 0; i < 12; i++)
                {
                    var a = i * MathF.PI / 6; var spread = .15f + p * .45f * power;
                    var inner = new SKPoint(width / 2 + MathF.Cos(a) * width * (.5f + spread), height / 2 + MathF.Sin(a) * height * (.5f + spread));
                    var outer = new SKPoint(inner.X + MathF.Cos(a) * height * .35f * power, inner.Y + MathF.Sin(a) * height * .35f * power);
                    canvas.DrawLine(inner, outer, paint);
                }
                break;
            case EffectKind.OrbitBurst:
                for (var i = 0; i < 10; i++)
                {
                    var a = i * MathF.PI / 5 + p * MathF.PI * 2 * (float)clip.Options.Speed;
                    var radius = .45f + p * .7f * power;
                    paint.Color = Tint((i % 2 == 0 ? new SKColor(255, 230, 78) : new SKColor(112, 243, 222)).WithAlpha((byte)(240 * amplitude)));
                    canvas.DrawCircle(width / 2 + MathF.Cos(a) * width * radius, height / 2 + MathF.Sin(a) * height * radius, Math.Max(2, height * .085f * power * (1 - p * .6f)), paint);
                }
                break;
            case EffectKind.Pollen:
                canvas.Save();canvas.ClipPath(outline,antialias:true);
                for(var i=0;i<18;i++)
                {
                    var seed=i*2.3999632f;var drift=(p*1.4f+i*.173f)%1f;
                    var px=(.08f+((i*37)%83)/100f+(float)Math.Sin(seed+p*4)*.035f)*width;
                    var py=(1-drift)*height+(float)Math.Sin(seed+p*7)*height*.035f;
                    var radius=Math.Max(1.5f,height*(.012f+(i%4)*.003f)*power);
                    paint.Color=Tint(i%3==0?new SKColor(255,207,76,(byte)(220*opacity)):new SKColor(255,242,177,(byte)(205*opacity)));
                    canvas.DrawCircle(px,py,radius,paint);
                }
                canvas.Restore();break;
            case EffectKind.Steam:
                canvas.Save();canvas.ClipPath(outline,antialias:true);
                for(var i=0;i<4;i++)
                {
                    using var vapor=new SKPath();var baseX=width*(.2f+i*.2f);var phase=p*2.4f+i*1.7f;var lift=(float)((p*1.3+i*.19)%1)*height*.32f;
                    vapor.MoveTo(baseX,height);vapor.CubicTo(baseX-width*.09f,height*.72f-lift,baseX+width*.09f,height*.44f-lift,baseX+MathF.Sin(phase)*width*.06f,height*.14f-lift);
                    using var blur=SKMaskFilter.CreateBlur(SKBlurStyle.Normal,Math.Max(1,height*.025f));
                    using var vaporPaint=new SKPaint{IsAntialias=true,Style=SKPaintStyle.Stroke,StrokeCap=SKStrokeCap.Round,StrokeWidth=Math.Max(2,height*.035f*power),Color=Tint(new SKColor(245,249,255,(byte)(145*opacity*(.45f+.55f*MathF.Sin(p*MathF.PI+i)*MathF.Sin(p*MathF.PI+i))))),MaskFilter=blur};
                    canvas.DrawPath(vapor,vaporPaint);
                }
                canvas.Restore();break;
            case EffectKind.StampImpact:
            {
                var q=(float)Math.Clamp(Math.Pow(p,1/clip.Options.Speed),0,1);
                if(q>=.34f&&q<.92f)
                {
                    var ring=(q-.34f)/.58f;
                    paint.Style=SKPaintStyle.Stroke;paint.StrokeWidth=Math.Max(2,Math.Min(width,height)*.055f*power*(1f-ring*.5f));
                    paint.Color=Tint(new SKColor(255,225,110,(byte)(220*(1f-ring)*opacity)));
                    var pad=ring*Math.Min(width,height)*.26f*power;
                    canvas.DrawRoundRect(SKRect.Create(-pad,-pad,width+pad*2,height+pad*2),Math.Min(width,height)*.16f+pad*.5f,Math.Min(width,height)*.16f+pad*.5f,paint);
                }
                break;
            }
            case EffectKind.HeartbeatPulse:
            {
                var cyc=(float)((p*clip.Options.Speed)%1d);
                var beat=cyc<.22f?MathF.Sin(cyc/.22f*MathF.PI):cyc is >=.26f and <.52f?MathF.Sin((cyc-.26f)/.26f*MathF.PI):0f;
                if(beat>.01f)
                {
                    paint.Style=SKPaintStyle.Stroke;paint.StrokeWidth=Math.Max(2.5f,height*.055f*power);
                    paint.Color=Tint(new SKColor(255,95,122,(byte)(200*beat*opacity)));
                    using var blur=SKMaskFilter.CreateBlur(SKBlurStyle.Normal,Math.Max(2,height*.09f*power));
                    paint.MaskFilter=blur;canvas.DrawPath(outline,paint);paint.MaskFilter=null;
                }
                break;
            }
            case EffectKind.MarkerSwipe:
            {
                var ease=1f-MathF.Pow(1f-p,3f);
                var topY=height*(.62f-.08f*Math.Clamp(power-1f,0,1.5f));var barH=Math.Max(4,height*.34f*Math.Clamp(.7f+.3f*power,.5f,1.3f));
                var fillW=width*ease;var slant=Math.Min(width*.06f,barH*.35f);
                using var marker=new SKPath();
                marker.MoveTo(0,topY+barH);marker.LineTo(slant,topY);marker.LineTo(Math.Max(slant,fillW),topY);marker.LineTo(Math.Max(0,fillW-slant),topY+barH);marker.Close();
                paint.Color=Tint(new SKColor(255,232,64,(byte)(135*opacity)));
                canvas.DrawPath(marker,paint);
                break;
            }
            case EffectKind.NeonBorderChase:
            {
                var phase=(float)((p*clip.Options.Speed)%1d);
                var strokeW=Math.Max(2.5f,Math.Min(width,height)*.055f*power);
                paint.Style=SKPaintStyle.Stroke;paint.StrokeCap=SKStrokeCap.Round;paint.StrokeJoin=SKStrokeJoin.Round;
                const int segs=22;const float tail=.24f;
                for(var comet=0;comet<2;comet++)
                {
                    var head=(phase+comet*.5f)%1f;
                    for(var s=0;s<segs;s++)
                    {
                        var f0=s/(float)segs;var f1=(s+1)/(float)segs;
                        var a0=PerimeterPoint(region,width,height,(head-tail*(1f-f0)+1f)%1f);
                        var a1=PerimeterPoint(region,width,height,(head-tail*(1f-f1)+1f)%1f);
                        paint.StrokeWidth=strokeW*(.35f+.65f*f1);
                        paint.Color=Tint(new SKColor(96,245,255,(byte)(245*f1*f1*opacity)));
                        canvas.DrawLine(a0,a1,paint);
                    }
                    var tip=PerimeterPoint(region,width,height,head);
                    paint.Style=SKPaintStyle.Fill;paint.Color=SKColors.White.WithAlpha((byte)(245*opacity));
                    canvas.DrawCircle(tip,strokeW*.65f,paint);paint.Style=SKPaintStyle.Stroke;
                }
                break;
            }
            case EffectKind.UrgencyGauge:
            {
                var ease=1f-MathF.Pow(1f-p,2.4f);
                var minH=Math.Min(4f,height);var barH=Math.Clamp(height*.15f*power,minH,Math.Max(minH,height*.36f));var barY=height-barH;var rad=barH*.5f;
                paint.Color=new SKColor(15,25,36,(byte)(175*opacity));
                canvas.DrawRoundRect(SKRect.Create(0,barY,width,barH),rad,rad,paint);
                var fillW=Math.Max(barH,width*ease);
                using(var shader=SKShader.CreateLinearGradient(new(0,barY),new(width,barY),[new SKColor(255,200,87,(byte)(245*opacity)),Tint(new SKColor(255,86,108,(byte)(250*opacity)))],null,SKShaderTileMode.Clamp))
                {paint.Shader=shader;canvas.DrawRoundRect(SKRect.Create(0,barY,Math.Min(width,fillW),barH),rad,rad,paint);paint.Shader=null;}
                if(p<.98f){paint.Color=SKColors.White.WithAlpha((byte)(240*opacity));canvas.DrawCircle(Math.Max(rad,Math.Min(width-rad,fillW)),barY+rad,rad*.75f,paint);}
                break;
            }
            case EffectKind.StarTwinkle:
            {
                (float X,float Y)[] stars=[(0.12f,0.22f),(0.88f,0.20f),(0.50f,0.14f),(0.20f,0.80f),(0.84f,0.78f)];
                var maxR=Math.Max(5f,Math.Min(width,height)*.19f*power);
                for(var i=0;i<stars.Length;i++)
                {
                    var local=(float)((p*clip.Options.Speed*1.4+i*.23)%1d);
                    var bloom=MathF.Sin(local*MathF.PI);bloom*=bloom;if(bloom<.04f)continue;
                    var sx=stars[i].X*width;var sy=stars[i].Y*height;var rad=maxR*(.35f+.65f*bloom);var inner=rad*.22f;
                    canvas.Save();canvas.Translate(sx,sy);canvas.RotateDegrees(local*45f);
                    using var star=new SKPath();
                    for(var k=0;k<8;k++){var ang=k*MathF.PI/4f;var rr=k%2==0?rad:inner;var px=MathF.Cos(ang)*rr;var py=MathF.Sin(ang)*rr;if(k==0)star.MoveTo(px,py);else star.LineTo(px,py);}
                    star.Close();
                    paint.Color=Tint(new SKColor(255,246,196,(byte)(235*bloom*opacity)));
                    canvas.DrawPath(star,paint);
                    paint.Color=SKColors.White.WithAlpha((byte)(250*bloom*opacity));
                    canvas.DrawCircle(0,0,inner*.9f,paint);
                    canvas.Restore();
                }
                break;
            }
        }
    }

    private static SKPoint PerimeterPoint(EffectRegion region,float width,float height,float t)
    {
        t=((t%1f)+1f)%1f;
        if(region.Shape==RegionShape.Ellipse){var a=t*MathF.PI*2f-MathF.PI*.5f;return new(width*.5f+MathF.Cos(a)*width*.5f,height*.5f+MathF.Sin(a)*height*.5f);}
        var perim=2f*(width+height);var d=t*perim;
        if(d<=width)return new(d,0);d-=width;
        if(d<=height)return new(width,d);d-=height;
        if(d<=width)return new(width-d,height);d-=width;
        return new(0,height-d);
    }

    private static void DrawDigits(SKCanvas canvas, Layer layer, EffectClip? roll, EffectClip? bounce, double time, SKPaint paint)
    {
        canvas.Save();
        if(roll is not null)canvas.ClipPath(layer.Path,antialias:true);
        if (!layer.Geometry.ContentOnly) canvas.DrawImage(layer.BackingImage, 0, 0, Sampling, paint);
        using var font = new SKFont(SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold), 40);
        using var textPaint = new SKPaint { Color = layer.Ink.WithAlpha(paint.Color.Alpha), IsAntialias = true };
        for (var i = 0; i < layer.Digits.Count; i++)
        {
            var cell = layer.Digits[i]; var target = cell; var offset = 0f;
            if (bounce is not null)
            {
                var p = (float)ClipTiming.Progress(bounce, time);
                var delayed = Math.Clamp((p - (float)i / layer.Digits.Count * .35f) / .65f, 0, 1);
                offset = -MathF.Sin(delayed * MathF.PI) * cell.Height * .75f * (float)bounce.Options.Power;
                target.Offset(0, offset);
            }
            if (roll is null || ClipTiming.Progress(roll, time) >= .5 + .48 * (i + 1d) / layer.Digits.Count)
            { canvas.DrawImage(layer.Image, cell, target, Sampling, paint); continue; }
            var progress = ClipTiming.Progress(roll, time);
            var turns = (1 - Math.Pow(1 - progress, 2)) * 45 * roll.Options.Speed;
            var tick = (int)Math.Floor(turns);
            var number = (int)((unchecked((uint)roll.Id.GetHashCode()) + (uint)i * 17 + (uint)tick * 71) % 10);
            var shift = (float)(turns - tick) * cell.Height;
            var slot=layer.RollSlots[i];var window=slot.Window;window.Offset(0,offset);canvas.Save();canvas.ClipRect(window);
            for (var row = -1; row <= 0; row++)
            {
                var value=(number-row+10)%10;var text=value.ToString();font.Size=slot.FontSizes[value];
                font.MeasureText(text, out var bounds);
                canvas.DrawText(text, target.MidX - bounds.MidX, target.MidY - bounds.MidY + shift + row * cell.Height, font, textPaint);
            }
            canvas.Restore();
        }
        canvas.Restore();
    }

    private Layer GetLayer(EffectRegion region,IReadOnlyList<EffectRegion>? higher=null)
    {
        higher??=[];
        var rect=RegionRaster.Rect(region,Width,Height);
        if (_layers.TryGetValue(region.Id, out var old))
        {
            if(old.Bounds==(SKRect)rect&&SameGeometry(old.Geometry,region)&&old.Higher.Count==higher.Count&&old.Higher.Zip(higher).All(p=>SameGeometry(p.First,p.Second)))return old;
            old.Dispose(); _layers.Remove(region.Id);
        }
        var background = RegionSeparation.Background(_source,region);
        if(RegionRaster.Custom(region))
        {
            using var raw=RegionRaster.Raw(_source,region,rect,background);
            using var shape=RegionRaster.Shape(region,rect,Width,Height);
            var foreground=raw.Copy();Multiply(foreground,shape);var backingCustom=foreground.Copy();
            var detectionBackground=DigitCells.DetectionBackground(foreground,background);var digitsCustom=DigitCells.Find(foreground,detectionBackground,region.DigitDividers);
            using(var c=new SKCanvas(backingCustom))using(var paint=new SKPaint{Color=region.ContentOnly?SKColors.Transparent:background,BlendMode=SKBlendMode.Src})foreach(var digit in digitsCustom)c.DrawRect(digit,paint);
            var eraseCustom=region.ContentOnly&&RegionRaster.ActiveCutout(region) is null
                ? AlphaMask(foreground).Morph(1,true).Bitmap()
                : RegionRaster.Shape(region,rect,Width,Height,false);
            SKBitmap? plate=null;
            if(region.ContentOnly&&region.Background!=BackgroundMode.Transparent)
            {
                using var original=new SKBitmap();
                if(_source.ExtractSubset(original,rect))
                    plate=BackgroundRepair.Reconstruct(original,AlphaMask(eraseCustom),background,region.BackgroundRepair);
            }
            var custom=new Layer(foreground,backingCustom,rect,region.Background,region.BackgroundColor,background,DigitCells.InkColor(foreground,detectionBackground),digitsCustom,region,higher,eraseCustom,plate)
            {RawImage=SKImage.FromBitmap(raw),ShapeImage=SKImage.FromBitmap(shape)};
            _layers.Add(region.Id,custom);return custom;
        }
        using var subset = new SKBitmap();
        if(!_source.ExtractSubset(subset,rect))throw new InvalidDataException("영역을 추출할 수 없습니다.");
        var bitmap = subset.Copy();
        using(var corrected=region.Cutout?.DecodeForeground())if(corrected is not null)using(var image=SKImage.FromBitmap(corrected))using(var c=new SKCanvas(bitmap)){c.Clear(SKColors.Transparent);c.DrawImage(image,SKRect.Create(bitmap.Width,bitmap.Height));}
        SKBitmap? maskBitmap=null;
        if(region.Cutout is { } cutout)
        {
            using var decoded=cutout.Decode();using var maskImage=SKImage.FromBitmap(decoded);
            maskBitmap=new SKBitmap(bitmap.Width,bitmap.Height);using(var mc=new SKCanvas(maskBitmap)){mc.Clear(SKColors.Transparent);mc.DrawImage(maskImage,SKRect.Create(bitmap.Width,bitmap.Height),Sampling);}
            for(var y=0;y<bitmap.Height;y++)for(var x=0;x<bitmap.Width;x++)
            {var c=bitmap.GetPixel(x,y);bitmap.SetPixel(x,y,c.WithAlpha((byte)(c.Alpha*maskBitmap.GetPixel(x,y).Alpha/255)));}
        }
        if (region.Shape != RegionShape.Rectangle)
        {
            using var originalBitmap = bitmap.Copy();
            using var original = SKImage.FromBitmap(originalBitmap);
            using var c = new SKCanvas(bitmap); c.Clear(SKColors.Transparent);
            using var path = RegionMask.Create(region.Shape, SKRect.Create(bitmap.Width, bitmap.Height),region.Points);
            c.ClipPath(path, antialias: true); c.DrawImage(original, 0, 0);
        }
        foreach(var upper in higher)
        {
            var upperRect=ObjectExtractor.PixelRect(upper.Bounds,Width,Height);
            var overlap=SKRectI.Intersect(rect,upperRect);if(overlap.IsEmpty)continue;
            using var coverage=Coverage(upper,upperRect);
            var fill=upper.Background switch{BackgroundMode.Transparent=>SKColors.Transparent,BackgroundMode.Solid=>SKColor.Parse(upper.BackgroundColor),_=>GuessBackground(upperRect)};
            for(var y=overlap.Top;y<overlap.Bottom;y++)for(var x=overlap.Left;x<overlap.Right;x++)
            {
                if(coverage.GetPixel(x-upperRect.Left,y-upperRect.Top).Alpha==0)continue;
                var current=bitmap.GetPixel(x-rect.Left,y-rect.Top);if(current.Alpha==0)continue;
                bitmap.SetPixel(x-rect.Left,y-rect.Top,fill.WithAlpha((byte)(fill.Alpha*current.Alpha/255)));
            }
        }
        var digits = DigitCells.Find(bitmap,DigitCells.Background(bitmap,background),region.DigitDividers);
        var backing = bitmap.Copy();
        using (var c = new SKCanvas(backing))
        using (var fill = new SKPaint { Color = background, BlendMode = SKBlendMode.Src })
        {
            using var shape = RegionMask.Create(region.Shape, SKRect.Create(bitmap.Width,bitmap.Height),region.Points);c.ClipPath(shape,antialias:true);
            foreach (var digit in digits) c.DrawRect(digit, fill);
        }
        var ink = DigitCells.InkColor(bitmap,DigitCells.Background(bitmap,background));
        var layer = new Layer(bitmap, backing, rect, region.Background, region.BackgroundColor, background, ink, digits, region, higher,Coverage(region,rect));
        maskBitmap?.Dispose();
        _layers.Add(region.Id, layer); return layer;
    }

    private static bool SameGeometry(EffectRegion a,EffectRegion b)=>a.Id==b.Id&&a.OverlayOnly==b.OverlayOnly&&a.Bounds==b.Bounds&&a.Shape==b.Shape&&a.Softness==b.Softness&&a.ContentOnly==b.ContentOnly&&a.ContentTolerance==b.ContentTolerance&&a.SeparationTarget==b.SeparationTarget&&a.TextInkColor==b.TextInkColor&&a.TextSettings.RangeMode==b.TextSettings.RangeMode&&a.TextSettings.ColorTolerance==b.TextSettings.ColorTolerance&&a.TextSettings.InkTolerance==b.TextSettings.InkTolerance&&a.TextSettings.BackgroundColors.SequenceEqual(b.TextSettings.BackgroundColors)&&a.DigitDividers.SequenceEqual(b.DigitDividers)&&a.Background==b.Background&&a.BackgroundColor==b.BackgroundColor&&a.BackgroundRepair==b.BackgroundRepair&&a.CutoutEnabled==b.CutoutEnabled&&a.Points.SequenceEqual(b.Points)&&a.Cutout?.MaskPng==b.Cutout?.MaskPng&&a.Cutout?.ForegroundPng==b.Cutout?.ForegroundPng&&a.Cutout?.ErasePng==b.Cutout?.ErasePng;
    private static EffectRegion Geometry(EffectRegion r)=>new(){Id=r.Id,OverlayOnly=r.OverlayOnly,Bounds=r.Bounds,Shape=r.Shape,Softness=r.Softness with{},ContentOnly=r.ContentOnly,ContentTolerance=r.ContentTolerance,SeparationTarget=r.SeparationTarget,TextInkColor=r.TextInkColor,TextSettings=r.TextSettings.Copy(),DigitDividers=[..r.DigitDividers],CutoutEnabled=r.CutoutEnabled,Points=r.Points.Select(p=>p with{}).ToList(),Background=r.Background,BackgroundColor=r.BackgroundColor,BackgroundRepair=r.BackgroundRepair,Cutout=r.Cutout is null?null:r.Cutout with{}};
    private static MaskBuffer AlphaMask(SKBitmap bitmap)
    {
        var pixels=new byte[bitmap.Width*bitmap.Height];
        for(var y=0;y<bitmap.Height;y++)
            for(var x=0;x<bitmap.Width;x++)pixels[y*bitmap.Width+x]=bitmap.GetPixel(x,y).Alpha;
        return new(bitmap.Width,bitmap.Height,pixels);
    }

    private static SKBitmap Coverage(EffectRegion region,SKRectI rect)
    {
        var bitmap=new SKBitmap(rect.Width,rect.Height);bitmap.Erase(SKColors.Transparent);
        using var c=new SKCanvas(bitmap);using var path=RegionMask.Create(region.Shape,SKRect.Create(rect.Width,rect.Height),region.Points);c.ClipPath(path,antialias:true);
        using var white=new SKPaint{Color=SKColors.White};c.DrawRect(SKRect.Create(rect.Width,rect.Height),white);
        if(region.Cutout is { } cutout)
        {
            using var mask=string.IsNullOrEmpty(cutout.ErasePng)?cutout.Decode():SKBitmap.Decode(Convert.FromBase64String(cutout.ErasePng))!;
            using var binary=mask.Copy();for(var y=0;y<binary.Height;y++)for(var x=0;x<binary.Width;x++)binary.SetPixel(x,y,SKColors.White.WithAlpha((byte)(mask.GetPixel(x,y).Alpha>0?255:0)));
            using var image=SKImage.FromBitmap(binary);using var paint=new SKPaint{BlendMode=SKBlendMode.DstIn};c.DrawImage(image,SKRect.Create(rect.Width,rect.Height),paint);
        }
        return bitmap;
    }

    private SKColor GuessBackground(SKRectI rect)
    {
        var colors = new List<SKColor>();
        var step = Math.Max(1, Math.Max(rect.Width, rect.Height) / 100);
        for (var x = rect.Left; x < rect.Right; x += step)
        { colors.Add(_source.GetPixel(x, Math.Clamp(rect.Top - 1, 0, Height - 1))); colors.Add(_source.GetPixel(x, Math.Clamp(rect.Bottom, 0, Height - 1))); }
        for (var y = rect.Top; y < rect.Bottom; y += step)
        { colors.Add(_source.GetPixel(Math.Clamp(rect.Left - 1, 0, Width - 1), y)); colors.Add(_source.GetPixel(Math.Clamp(rect.Right, 0, Width - 1), y)); }
        if (colors.Count(c => c.Alpha < 32) > colors.Count / 2) return SKColors.Transparent;
        var opaque = colors.Where(c => c.Alpha >= 32).ToList();
        byte Median(Func<SKColor, byte> component) => opaque.Select(component).Order().ElementAt(opaque.Count / 2);
        return new(Median(c => c.Red), Median(c => c.Green), Median(c => c.Blue), Median(c => c.Alpha));
    }

    public void Dispose() { foreach (var layer in _layers.Values) layer.Dispose(); _layers.Clear();_maskRenderer.Dispose(); _image.Dispose(); }

    private static void DrawReplacement(SKCanvas canvas, Layer layer, float x, float y, bool numeric)
    {
        if (numeric) layer.PrepareDigitReplacement();
        using var erase = new SKPaint { BlendMode = SKBlendMode.DstOut };
        canvas.DrawImage(numeric ? layer.DigitErase ?? layer.EraseImage! : layer.EraseImage!, x, y, erase);
        canvas.DrawImage(numeric ? layer.DigitFill ?? layer.FillImage! : layer.FillImage!, x, y);
    }

    private sealed class Layer : IDisposable
    {
        private readonly SKBitmap bitmap,backing;
        private readonly SKBitmap? backgroundPlate;
        public EffectRegion Geometry { get; }
        public List<EffectRegion> Higher { get; }
        public Layer(SKBitmap bitmap,SKBitmap backing,SKRect bounds,BackgroundMode mode,string color,SKColor background,SKColor ink,List<SKRect> digits,EffectRegion region,IReadOnlyList<EffectRegion> higher,SKBitmap coverage,SKBitmap? backgroundPlate=null)
        {
            this.bitmap=bitmap;this.backing=backing;Bitmap=bitmap;Image=SKImage.FromBitmap(bitmap);BackingImage=SKImage.FromBitmap(backing);Bounds=bounds;Mode=mode;Color=color;Background=background;Ink=ink;Shape=region.Shape;Digits=digits;RollSlots=DigitRollLayout.Create(digits,bitmap.Width,region.DigitDividers);MaskData=region.Cutout?.MaskPng;
            this.backgroundPlate=backgroundPlate;
            Geometry=EffectScene.Geometry(region);Higher=higher.Select(EffectScene.Geometry).ToList();Path=RegionMask.Create(region.Shape,SKRect.Create(bitmap.Width,bitmap.Height),region.Points);
            using(coverage)using(var fillBitmap=new SKBitmap(coverage.Width,coverage.Height))
            {
                MakeSupport(coverage);
                fillBitmap.Erase(SKColors.Transparent);
                FillBackground(fillBitmap,coverage);
                EraseImage=SKImage.FromBitmap(coverage);FillImage=SKImage.FromBitmap(fillBitmap);
            }
        }
        public SKBitmap Bitmap { get; }
        public SKImage Image { get; }
        public SKImage BackingImage { get; }
        public SKImage? RawImage { get; init; }
        public SKImage? ShapeImage { get; init; }
        public SKImage? NumericShapeImage { get; set; }
        public SKImage? EraseImage { get; }
        public SKImage? FillImage { get; }
        public SKImage? DigitErase { get; private set; }
        public SKImage? DigitFill { get; private set; }
        public void PrepareDigitReplacement()
        {
            if (!Geometry.ContentOnly || Digits.Count == 0 || DigitErase is not null) return;
            using var mask = new SKBitmap(Bitmap.Width, Bitmap.Height);
            mask.Erase(SKColors.Transparent);
            using (var canvas = new SKCanvas(mask))
                foreach (var cell in Digits)
                    canvas.DrawImage(Image, cell, cell);
            MakeSupport(mask);
            using var fill=new SKBitmap(mask.Width,mask.Height);
            FillBackground(fill,mask);
            DigitErase = SKImage.FromBitmap(mask);
            DigitFill = SKImage.FromBitmap(fill);
        }
        private void FillBackground(SKBitmap fill,SKBitmap coverage)
        {
            for(var y=0;y<coverage.Height;y++)
            for(var x=0;x<coverage.Width;x++)
            {
                var alpha=coverage.GetPixel(x,y).Alpha;
                var color=alpha==0?SKColors.Transparent:backgroundPlate?.GetPixel(x,y)??Background;
                fill.SetPixel(x,y,color.WithAlpha((byte)(color.Alpha*alpha/255)));
            }
        }
        public string? MaskData { get; }
        public SKRect Bounds { get; }
        public BackgroundMode Mode { get; }
        public string Color { get; }
        public SKColor Background { get; }
        public SKColor Ink { get; }
        public RegionShape Shape { get; }
        public SKPath Path { get; }
        public List<SKRect> Digits { get; }
        public List<DigitRollSlot> RollSlots { get; }
        public void Dispose() { RawImage?.Dispose();ShapeImage?.Dispose();NumericShapeImage?.Dispose();EraseImage?.Dispose();FillImage?.Dispose();DigitErase?.Dispose();DigitFill?.Dispose();backgroundPlate?.Dispose();Path.Dispose();Image.Dispose();BackingImage.Dispose();bitmap.Dispose();backing.Dispose(); }
    }
}

public sealed class MotionState
{
    public float CropTop { get; set; }public float CropBottom { get; set; }public float CropLeft { get; set; }public float CropRight { get; set; }
    public bool HasCrop=>CropTop>0||CropBottom>0||CropLeft>0||CropRight>0;
    public float Alpha { get; set; } = 1;
    public float Scale { get; set; } = 1;
    public float ScaleX { get; set; }=1;
    public float ScaleY { get; set; }=1;
    public float AnchorX { get; set; }=.5f;
    public float AnchorY { get; set; }=.5f;
    public float X { get; set; }
    public float Y { get; set; }
    public float Angle { get; set; }
    public bool HasReveal { get; set; }
}

public static class DigitCells
{
    public static SKColor DetectionBackground(SKBitmap image,SKColor sourceBackground)=>sourceBackground.Alpha==255?sourceBackground:Background(image,sourceBackground);
    public static SKColor Background(SKBitmap image,SKColor fallback)
    {
        var samples=new List<SKColor>();for(var x=0;x<image.Width;x++){samples.Add(image.GetPixel(x,0));samples.Add(image.GetPixel(x,image.Height-1));}for(var y=0;y<image.Height;y++){samples.Add(image.GetPixel(0,y));samples.Add(image.GetPixel(image.Width-1,y));}
        if(samples.Count(c=>c.Alpha<32)>samples.Count*.4)return SKColors.Transparent;
        var dominant=samples.Where(c=>c.Alpha>80).GroupBy(c=>(c.Red/8,c.Green/8,c.Blue/8)).OrderByDescending(g=>g.Count()).FirstOrDefault();return dominant is null?fallback:dominant.First();
    }
    private static bool IsInk(SKColor c, SKColor background) => c.Alpha > 80 && (background.Alpha < 32 || Math.Max(Math.Abs(c.Red - background.Red), Math.Max(Math.Abs(c.Green - background.Green), Math.Abs(c.Blue - background.Blue))) > 65);
    public static List<SKRect> Find(SKBitmap image, SKColor background,IReadOnlyList<double>? dividers=null)
    {
        var runs = new List<SKRect>(); var start = -1; var top = image.Height; var bottom = 0;
        for (var x = 0; x <= image.Width; x++)
        {
            var count = 0; var min = image.Height; var max = 0;
            if (x < image.Width) for (var y = 0; y < image.Height; y++) if (IsInk(image.GetPixel(x, y), background)) { count++; min = Math.Min(min, y); max = Math.Max(max, y + 1); }
            if (count >= Math.Max(1, image.Height * .025))
            { if (start < 0) { start = x; top = min; bottom = max; } else { top = Math.Min(top, min); bottom = Math.Max(bottom, max); } }
            else if (start >= 0) { runs.Add(SKRect.Create(start, top, x - start, bottom - top)); start = -1; }
        }
        var height = runs.Select(r => r.Height).DefaultIfEmpty(0).Max();
        if(dividers?.Count>0)
        {
            // A manual stripe may also contain a comma. Only tall source runs define its animated digit.
            var tall=runs.Where(r=>r.Height>=Math.Max(7,height*.68)).ToArray();runs=[];var bounds=dividers.Append(0).Append(1).Distinct().Order().Select(v=>(int)Math.Round(v*image.Width)).ToArray();
            for(var i=1;i<bounds.Length;i++){int topY=image.Height,bottomY=0,left=image.Width,right=0;foreach(var span in tall)for(var x=Math.Max(bounds[i-1],(int)span.Left);x<Math.Min(bounds[i],span.Right);x++)for(var y=(int)span.Top;y<span.Bottom;y++)if(IsInk(image.GetPixel(x,y),background)){left=Math.Min(left,x);right=Math.Max(right,x+1);topY=Math.Min(topY,y);bottomY=Math.Max(bottomY,y+1);}if(bottomY>topY)runs.Add(new(left,topY,right,bottomY));}
        }
        else
        {
            var separated=new List<SKRect>();foreach(var run in runs)
            {
                if(run.Width<=height*1.15){separated.Add(run);continue;}
                var cuts=new List<int>{(int)run.Left};var inValley=false;var valleyStart=0;
                for(var x=(int)run.Left+1;x<run.Right;x++){var count=0;for(var y=(int)run.Top;y<run.Bottom;y++)if(IsInk(image.GetPixel(x,y),background))count++;var low=count<=Math.Max(1,height*.06);if(low&&!inValley){valleyStart=x;inValley=true;}else if(!low&&inValley){var cut=(valleyStart+x)/2;if(cut-cuts[^1]>=height*.22&&run.Right-cut>=height*.22)cuts.Add(cut);inValley=false;}}
                if(cuts.Count==1){var n=Math.Clamp((int)Math.Round(run.Width/Math.Max(1,height*.65)),2,20);for(var i=1;i<n;i++)cuts.Add((int)(run.Left+run.Width*i/n));}cuts.Add((int)run.Right);for(var i=1;i<cuts.Count;i++)separated.Add(new(cuts[i-1],run.Top,cuts[i],run.Bottom));
            }runs=separated;
        }
        return runs.Where(r => r.Height >= Math.Max(7, height * .68) && r.Width >= r.Height * .17 && r.Width <= r.Height * 1.15)
            .Select(r=>SKRect.Intersect(SKRect.Create(0,0,image.Width,image.Height),new SKRect(r.Left-2,r.Top-2,r.Right+2,r.Bottom+2))).ToList();
    }
    public static SKColor InkColor(SKBitmap image, SKColor background)
    {
        var colors = new List<SKColor>();
        for (var y = 0; y < image.Height; y += 2) for (var x = 0; x < image.Width; x += 2)
            if (IsInk(image.GetPixel(x, y), background)) colors.Add(image.GetPixel(x, y));
        if (colors.Count == 0) return SKColors.White;
        return new(colors.Select(c => c.Red).Order().ElementAt(colors.Count / 2), colors.Select(c => c.Green).Order().ElementAt(colors.Count / 2), colors.Select(c => c.Blue).Order().ElementAt(colors.Count / 2));
    }
}
