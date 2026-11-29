using System.Text.Json.Serialization;
using SkiaSharp;

namespace LiveCG.Core;

public sealed record BlurFocusGraphic(string Name, string Png, NormalizedRect Bounds, int MixFrames = 10)
{
    public const int DefaultMixFrames = 10;
    public const int MaxMixFrames = 120;
    public const int MaxBytes = 2 * 1024 * 1024;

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
        if(string.IsNullOrWhiteSpace(Name)||Name.Length>260||Bounds is null||Bounds!=Bounds.Clamp()||
            MixFrames is < 1 or > MaxMixFrames)
            throw new InvalidDataException("강조 교체 이미지의 위치·크기와 전환 구간을 확인하세요.");
        Decode();
    }

    public double MixSeconds(int fps) => (double)MixFrames / fps;

    public double BlendAt(double elapsed, double zoomSeconds, int fps)
    {
        var p = Math.Clamp((elapsed - zoomSeconds) / MixSeconds(fps), 0, 1);
        return p*p*(3-2*p);
    }
}

public sealed record BlurFocusStep(Guid RegionId, StrengthLevel Strength = StrengthLevel.Medium)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? DirectSlot { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public BlurFocusGraphic? Graphic { get; init; }
    public double Scale => Strength switch
    {
        StrengthLevel.VeryWeak => 1.04, StrengthLevel.Weak => 1.08,
        StrengthLevel.Medium => 1.15, StrengthLevel.Strong => 1.24, _ => 1.35
    };
}

public sealed record BlurFocus
{
    public const int DirectSlotCount = 9;
    public bool WholeFrame { get; init; }
    public Guid BackgroundId { get; init; }
    public double BlurPixels { get; set; } = 12;
    public bool PlayTimelineBeforeFocus { get; init; }
    public double Seconds { get; set; } = .45;
    public List<BlurFocusStep> Steps { get; init; } = [];

    public BlurFocus Copy() => this with { Steps = [.. Steps] };

    public void Validate()
    {
        if ((!WholeFrame && BackgroundId == Guid.Empty) || !double.IsFinite(BlurPixels) || BlurPixels is < 0 or > 64 ||
            !double.IsFinite(Seconds) || Seconds is < .1 or > 5 || Steps is null || Steps.Count > 100 ||
            Steps.Any(step => step is null || step.RegionId == BackgroundId || !Enum.IsDefined(step.Strength) || step.DirectSlot is <0 or >DirectSlotCount) ||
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
