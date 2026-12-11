using System.Text.Json.Serialization;
using SkiaSharp;

namespace LiveCG.Core;

public sealed record BlurFocusGraphic(string Name, string Png, NormalizedRect Bounds)
{
    public const int MaxBytes = 2 * 1024 * 1024;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool FollowFocus { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public BlurFocusCrop? Crop { get; init; }

    public byte[] Decode()
    {
        if(string.IsNullOrEmpty(Png)||Png.Length>(MaxBytes+2)/3*4)
            throw new InvalidDataException("강조 교체 이미지가 너무 크거나 비어 있습니다.");
        try
        {
            var bytes=Convert.FromBase64String(Png);
            using var data=SKData.CreateCopy(bytes);
            using var codec=SKCodec.Create(data);
            if(bytes.Length>MaxBytes||codec is null||codec.EncodedFormat!=SKEncodedImageFormat.Png||
                codec.Info.Width is <1 or >4096||codec.Info.Height is <1 or >4096)
                throw new InvalidDataException("강조 교체 이미지 형식을 확인하세요.");
            return bytes;
        }
        catch(FormatException ex){throw new InvalidDataException("강조 교체 이미지가 손상되었습니다.",ex);}
    }

    public void Validate()
    {
        if(string.IsNullOrWhiteSpace(Name)||Name.Length>260||!BlurFocusFrame.ValidBounds(Bounds)||Crop is { IsValid:false })
            throw new InvalidDataException("강조 교체 이미지의 위치와 크기를 확인하세요.");
        Decode();
    }
}

public sealed record BlurFocusCrop(double Left, double Top, double Right, double Bottom)
{
    [JsonIgnore]
    public bool IsValid => Left>=0&&Top>=0&&Right>=0&&Bottom>=0&&Left+Right<=.999999&&Top+Bottom<=.999999;

    public NormalizedRect Apply(NormalizedRect bounds) => new(bounds.X+bounds.Width*Left,bounds.Y+bounds.Height*Top,
        bounds.Width*(1-Left-Right),bounds.Height*(1-Top-Bottom));

    public static BlurFocusCrop? FromBounds(NormalizedRect full,NormalizedRect visible)
    {
        static double Part(double amount,double length)=>Math.Clamp(amount/length,0,1);
        var result=new BlurFocusCrop(Part(visible.X-full.X,full.Width),Part(visible.Y-full.Y,full.Height),
            Part((full.X+full.Width)-(visible.X+visible.Width),full.Width),Part((full.Y+full.Height)-(visible.Y+visible.Height),full.Height));
        return result.Left+result.Top+result.Right+result.Bottom<1e-10?null:result;
    }
}

public readonly record struct BlurFocusFrame(NormalizedRect Bounds, NormalizedRect Visible)
{
    public static bool ValidBounds(NormalizedRect? bounds) => bounds is { Width:>=.000001 and <=100000,Height:>=.000001 and <=100000 }
        && Math.Abs(bounds.X)<=100000&&Math.Abs(bounds.Y)<=100000;

    public BlurFocusFrame At(NormalizedRect visible)
    {
        var scale=visible.Width/Visible.Width;
        return new(new(visible.X+(Bounds.X-Visible.X)*scale,visible.Y+(Bounds.Y-Visible.Y)*scale,Bounds.Width*scale,Bounds.Height*scale),visible);
    }
}

public sealed record BlurFocusStroke(double Width = 3, string Color = "#FFFFFF")
{
    public const int MaxWidth = 40;
    public bool Highlight { get; init; } = true;
    public bool Graphic { get; init; } = true;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BlurFocusEntrance { Zoom, RotateZoom, SlideZoom, FadeZoom }

public sealed record BlurFocusStep(Guid RegionId, StrengthLevel Strength = StrengthLevel.Medium)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? DirectSlot { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public BlurFocusGraphic? Graphic { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? FitPercent { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public NormalizedRect? Placement { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public BlurFocusCrop? Crop { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public BlurFocusStroke? Stroke { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public BlurFocusEntrance Entrance { get; init; }
    public double RotationDegrees { get; init; } = -24;
    public double SlideAmount { get; init; } = .65;
    [JsonIgnore]
    public double Scale => Strength switch
    {
        StrengthLevel.VeryWeak => 1.04, StrengthLevel.Weak => 1.08,
        StrengthLevel.Medium => 1.15, StrengthLevel.Strong => 1.24, _ => 1.35
    };

    public NormalizedRect TargetBounds(NormalizedRect bounds, int width, int height)
    {
        if(Placement is { } manual)return manual;
        var cx=bounds.X+bounds.Width/2;var cy=bounds.Y+bounds.Height/2;
        var scale=Scale;
        if(FitPercent is { } percent)
        {
            var margin=Stroke is {Highlight:true} outline?outline.Width:0;
            var fit=Math.Min(Math.Max(1,width-margin)/(width*bounds.Width),Math.Max(1,height-margin)/(height*bounds.Height));
            var weight=percent/100d;
            scale=1+(fit-1)*weight;
            cx+=(.5-cx)*weight;cy+=(.5-cy)*weight;
        }
        return new(cx-bounds.Width*scale/2,cy-bounds.Height*scale/2,bounds.Width*scale,bounds.Height*scale);
    }

    public BlurFocusFrame HighlightFrame(NormalizedRect original,int width,int height)
    {
        var bounds=TargetBounds(original,width,height);
        return new(bounds,Crop?.Apply(bounds)??bounds);
    }

    public BlurFocusFrame GraphicFrame(BlurFocusFrame target)
    {
        var graphic=Graphic!;
        var visible=graphic.Crop?.Apply(graphic.Bounds)??graphic.Bounds;
        var frame=new BlurFocusFrame(graphic.Bounds,visible);
        if(!graphic.FollowFocus)return frame;
        var match=target.Visible;
        var scale=Math.Max(match.Width/visible.Width,match.Height/visible.Height);
        var width=visible.Width*scale;var height=visible.Height*scale;
        var cover=new NormalizedRect(match.X+(match.Width-width)/2,match.Y+(match.Height-height)/2,width,height);
        return new(frame.At(cover).Bounds,match);
    }

    public static NormalizedRect GraphicStartBounds(NormalizedRect original, NormalizedRect target, NormalizedRect end)
    {
        var ratio=Math.Min(Math.Min(original.Width/end.Width,original.Height/end.Height),Math.Min(1,original.Width/target.Width));
        var width=end.Width*ratio;var height=end.Height*ratio;
        return new(original.X+(original.Width-width)/2,original.Y+(original.Height-height)/2,width,height);
    }

    public static NormalizedRect Interpolate(NormalizedRect start, NormalizedRect end, double progress) =>
        new(start.X+(end.X-start.X)*progress,start.Y+(end.Y-start.Y)*progress,
            start.Width+(end.Width-start.Width)*progress,start.Height+(end.Height-start.Height)*progress);

    public (double Angle,double Offset,double Opacity) MotionAt(double weight) => (
        Entrance==BlurFocusEntrance.RotateZoom?RotationDegrees*(1-weight):0,
        Entrance==BlurFocusEntrance.SlideZoom?SlideAmount*(1-weight):0,
        Entrance==BlurFocusEntrance.FadeZoom?weight*weight:weight);

    public BlurFocusStep MatchPlacement(BlurFocusFrame current,NormalizedRect reference,bool copyPosition,bool fill)
    {
        var x=copyPosition?reference.X+reference.Width/2:current.Visible.X+current.Visible.Width/2;
        var y=copyPosition?reference.Y+reference.Height/2:current.Visible.Y+current.Visible.Height/2;
        var widthRatio=reference.Width/current.Visible.Width;
        var heightRatio=reference.Height/current.Visible.Height;
        var ratio=fill?Math.Max(widthRatio,heightRatio):Math.Min(widthRatio,heightRatio);
        var width=current.Visible.Width*ratio;
        var height=current.Visible.Height*ratio;
        var viewWidth=fill?reference.Width:width;
        var viewHeight=fill?reference.Height:height;
        x=Math.Clamp(x,Math.Min(.5,viewWidth/2),Math.Max(.5,1-viewWidth/2));
        y=Math.Clamp(y,Math.Min(.5,viewHeight/2),Math.Max(.5,1-viewHeight/2));
        var scaled=current.At(new(x-width/2,y-height/2,width,height));
        var visible=new NormalizedRect(x-viewWidth/2,y-viewHeight/2,viewWidth,viewHeight);
        return this with{Placement=scaled.Bounds,Crop=BlurFocusCrop.FromBounds(scaled.Bounds,visible)};
    }
}

public sealed record BlurFocus
{
    public const int DirectSlotCount = 9;
    public const int MaxTransitionFrames = 300;
    public const double DefaultSeconds = .45;
    public bool WholeFrame { get; init; }
    public Guid BackgroundId { get; init; }
    public double BlurPixels { get; set; } = 12;
    public bool PlayTimelineBeforeFocus { get; init; } = true;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludeInWebm { get; init; }
    public double Seconds { get; set; } = DefaultSeconds;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? TransitionFrames { get; init; }
    public List<BlurFocusStep> Steps { get; init; } = [];

    public BlurFocus Copy() => this with { Steps = [.. Steps] };
    public BlurFocus? Remap(IReadOnlyDictionary<Guid, Guid> regionMap)
    {
        var backgroundId = Guid.Empty;
        if (!WholeFrame && !regionMap.TryGetValue(BackgroundId, out backgroundId))
            return null;
        var steps = new List<BlurFocusStep>(Steps.Count);
        var seen = new HashSet<Guid>();
        foreach (var step in Steps)
        {
            if (regionMap.TryGetValue(step.RegionId, out var targetId) &&
                (WholeFrame || targetId != backgroundId) &&
                seen.Add(targetId))
                steps.Add(step with { RegionId = targetId });
        }
        if (steps.Count == 0) return null;
        var remapped = this with { BackgroundId = backgroundId, Steps = steps };
        remapped.Validate();
        return remapped;
    }
    public int FramesAt(int fps) => TransitionFrames ?? Math.Clamp((int)Math.Round(Seconds*fps,MidpointRounding.AwayFromZero),1,MaxTransitionFrames);
    public int WebmFramesAt(int fps) => IncludeInWebm ? checked((Steps.Count+1)*(FramesAt(fps)+fps)) : 0;

    public void Validate()
    {
        if ((!WholeFrame && BackgroundId == Guid.Empty) || !double.IsFinite(BlurPixels) || BlurPixels is < 0 or > 64 ||
            !double.IsFinite(Seconds) || Seconds is < .1 or > 5 || TransitionFrames is <1 or >MaxTransitionFrames || Steps is null || Steps.Count > 100 ||
            Steps.Any(step => step is null || step.RegionId == BackgroundId || !Enum.IsDefined(step.Strength) || !Enum.IsDefined(step.Entrance)
                || step.RotationDegrees is not (>=-180 and <=180) || step.SlideAmount is not (>=-2 and <=2) || step.DirectSlot is <0 or >DirectSlotCount ||
                step.FitPercent is <0 or >100 || step.Placement is { } placement&&!BlurFocusFrame.ValidBounds(placement) || step.Crop is { IsValid:false } ||
                step.Stroke is { } stroke && (!double.IsFinite(stroke.Width) || stroke.Width is <1 or >BlurFocusStroke.MaxWidth || !SKColor.TryParse(stroke.Color,out _))) ||
            Steps.Select(step => step.RegionId).Distinct().Count() != Steps.Count ||
            Steps.Where(step=>step.DirectSlot>0).GroupBy(step=>step.DirectSlot).Any(group=>group.Count()>1))
            throw new InvalidDataException("순차 블러 강조 설정을 확인하세요.");
        foreach(var step in Steps)step.Graphic?.Validate();
    }

    public static List<BlurFocusStep> AssignSlots(IEnumerable<BlurFocusStep> source)
    {
        var steps=source.ToList();
        var used=steps.Where(step=>step.DirectSlot>0).Select(step=>step.DirectSlot!.Value).ToHashSet();
        return steps.Select(step=>step.DirectSlot is not null?step:
            step with{DirectSlot=Enumerable.Range(1,DirectSlotCount).FirstOrDefault(used.Add)}).ToList();
    }

    public static bool Inside(NormalizedRect inner, NormalizedRect outer) =>
        inner.X >= outer.X - 1e-7 && inner.Y >= outer.Y - 1e-7 &&
        inner.X + inner.Width <= outer.X + outer.Width + 1e-7 &&
        inner.Y + inner.Height <= outer.Y + outer.Height + 1e-7;

    public BlurFocus? ForOutput(IReadOnlyList<EffectRegion> regions)
    {
        var background = regions.FirstOrDefault(region => region.Id == BackgroundId && LayerGraph.Visible(region, regions));
        if (background is null && !WholeFrame) return null;
        var available = regions.Where(region => LayerGraph.Visible(region, regions) && (WholeFrame || Inside(region.Bounds, background!.Bounds)))
            .Select(region => region.Id).ToHashSet();
        var steps = AssignSlots(Steps).Where(step => available.Contains(step.RegionId)).ToList();
        return steps.Count == 0 ? null : this with { Steps = steps };
    }
}
