using System.Text.Json.Serialization;
using SkiaSharp;

namespace LiveCG.Core;

public sealed record BlurFocusGraphic(string Name, string Png, NormalizedRect Bounds)
{
    public const int MaxBytes = 2 * 1024 * 1024;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool FollowFocus { get; init; }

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
        if(string.IsNullOrWhiteSpace(Name)||Name.Length>260||Bounds is null||Bounds!=Bounds.Clamp())
            throw new InvalidDataException("강조 교체 이미지의 위치와 크기를 확인하세요.");
        Decode();
    }
}

public sealed record BlurFocusStroke(double Width = 3, string Color = "#FFFFFF")
{
    public const int MaxWidth = 40;
}

public sealed record BlurFocusStep(Guid RegionId, StrengthLevel Strength = StrengthLevel.Medium)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? DirectSlot { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public BlurFocusGraphic? Graphic { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? FitPercent { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public BlurFocusStroke? Stroke { get; init; }
    [JsonIgnore]
    public double Scale => Strength switch
    {
        StrengthLevel.VeryWeak => 1.04, StrengthLevel.Weak => 1.08,
        StrengthLevel.Medium => 1.15, StrengthLevel.Strong => 1.24, _ => 1.35
    };

    public NormalizedRect TargetBounds(NormalizedRect bounds, int width, int height)
    {
        var cx=bounds.X+bounds.Width/2;var cy=bounds.Y+bounds.Height/2;
        var scale=Scale;
        if(FitPercent is { } percent)
        {
            var margin=Stroke?.Width??0;
            var fit=Math.Min(Math.Max(1,width-margin)/(width*bounds.Width),Math.Max(1,height-margin)/(height*bounds.Height));
            var weight=percent/100d;
            scale=1+(fit-1)*weight;
            cx+=(.5-cx)*weight;cy+=(.5-cy)*weight;
        }
        return new(cx-bounds.Width*scale/2,cy-bounds.Height*scale/2,bounds.Width*scale,bounds.Height*scale);
    }

    public NormalizedRect GraphicTargetBounds(NormalizedRect target)
    {
        var graphic=Graphic!;
        if(!graphic.FollowFocus)return graphic.Bounds;
        var aspect=graphic.Bounds;
        var factor=Math.Min(Math.Min(1,target.Width)/aspect.Width,Math.Min(1,target.Height)/aspect.Height);
        var width=aspect.Width*factor;var height=aspect.Height*factor;
        return new(Math.Clamp(target.X+(target.Width-width)/2,0,Math.Max(0,1-width)),
            Math.Clamp(target.Y+(target.Height-height)/2,0,Math.Max(0,1-height)),width,height);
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
}

public sealed record BlurFocus
{
    public const int DirectSlotCount = 9;
    public const int MaxTransitionFrames = 300;
    public const double DefaultSeconds = .45;
    public bool WholeFrame { get; init; }
    public Guid BackgroundId { get; init; }
    public double BlurPixels { get; set; } = 12;
    public bool PlayTimelineBeforeFocus { get; init; }
    public double Seconds { get; set; } = DefaultSeconds;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? TransitionFrames { get; init; }
    public List<BlurFocusStep> Steps { get; init; } = [];

    public BlurFocus Copy() => this with { Steps = [.. Steps] };
    public int FramesAt(int fps) => TransitionFrames ?? Math.Clamp((int)Math.Round(Seconds*fps,MidpointRounding.AwayFromZero),1,MaxTransitionFrames);

    public void Validate()
    {
        if ((!WholeFrame && BackgroundId == Guid.Empty) || !double.IsFinite(BlurPixels) || BlurPixels is < 0 or > 64 ||
            !double.IsFinite(Seconds) || Seconds is < .1 or > 5 || TransitionFrames is <1 or >MaxTransitionFrames || Steps is null || Steps.Count > 100 ||
            Steps.Any(step => step is null || step.RegionId == BackgroundId || !Enum.IsDefined(step.Strength) || step.DirectSlot is <0 or >DirectSlotCount ||
                step.FitPercent is <0 or >100 || step.Stroke is { } stroke && (!double.IsFinite(stroke.Width) || stroke.Width is <1 or >BlurFocusStroke.MaxWidth || !SKColor.TryParse(stroke.Color,out _))) ||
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
