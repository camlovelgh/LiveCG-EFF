using System.Text.Json;

namespace LiveCG.Core;

public sealed record RegionEffectSlot(string Name, RegionRole Role, bool HasParent, IReadOnlyList<EffectClip> Clips);

public sealed record PasteApplyResult(bool Applied, bool CreatedRegions);

public sealed class JobEffectBundle
{
    public Guid SourceBroadcastId { get; }
    public string SourceFileName { get; }
    public PlaybackSections Playback { get; }
    public IReadOnlyList<RegionEffectSlot> Slots { get; }
    public BlurFocus? BlurFocus => _templateBlurFocus?.Copy();
    private readonly List<EffectRegion> _templateRegions;
    private readonly BlurFocus? _templateBlurFocus;
    private readonly Guid[] _sourceClipSequence;
    private readonly string? _sourceFocusSignature;

    private JobEffectBundle(
        Guid sourceBroadcastId,
        string sourceFileName,
        PlaybackSections playback,
        IReadOnlyList<RegionEffectSlot> slots,
        List<EffectRegion> templateRegions,
        BlurFocus? templateBlurFocus,
        Guid[] sourceClipSequence,
        string? sourceFocusSignature)
    {
        SourceBroadcastId = sourceBroadcastId;
        SourceFileName = sourceFileName;
        Playback = playback;
        Slots = slots;
        _templateRegions = templateRegions;
        _templateBlurFocus = templateBlurFocus;
        _sourceClipSequence = sourceClipSequence;
        _sourceFocusSignature = sourceFocusSignature;
    }

    public int ClipCount => Slots.Sum(slot => slot.Clips.Count);
    public int AnimatedRegionCount => Slots.Count(slot => slot.Clips.Count > 0);
    public int FocusStepCount => _templateBlurFocus?.Steps.Count ?? 0;

    private static BlurFocus? ActiveBlurFocus(ImageJob? job) => job?.BlurFocus?.ForOutput(job.Regions);
    private static string? FocusSignature(ImageJob? job) => ActiveBlurFocus(job) is { } focus ? JsonSerializer.Serialize(focus) : null;

    public static bool CanCopy(ImageJob? job) =>
        job is not null && (job.Regions.Any(region => region.Clips.Count > 0) || ActiveBlurFocus(job) is not null);

    public static JobEffectBundle? FromJob(ImageJob? job)
    {
        if (!CanCopy(job)) return null;
        var ordered = OrderedRegions(job!.Regions);
        var slots = ordered
            .Select(region => new RegionEffectSlot(region.Name, region.Role, region.ParentId is not null, CloneClips(region.Clips)))
            .ToList();
        var templates = LayerGraph.Copy(job.Regions, out var templateMap, newIds: true);
        foreach (var region in templates)
        {
            region.Cutout = null;
            region.DigitDividers = [];
            region.Clips = CloneClips(region.Clips);
        }
        var activeFocus = ActiveBlurFocus(job);
        var templateFocus = activeFocus?.Remap(templateMap);
        var sequence = ordered.SelectMany(region => region.Clips).Select(clip => clip.Id).ToArray();
        var focusSig = activeFocus is null ? null : JsonSerializer.Serialize(activeFocus);
        return new JobEffectBundle(job.BroadcastId, job.FileName, job.Playback with { }, slots, templates, templateFocus, sequence, focusSig);
    }

    public bool IsUnchangedSource(ImageJob job) =>
        job.BroadcastId == SourceBroadcastId &&
        OrderedRegions(job.Regions).SelectMany(region => region.Clips).Select(clip => clip.Id).SequenceEqual(_sourceClipSequence) &&
        FocusSignature(job) == _sourceFocusSignature;

    public bool ApplyTo(ImageJob? target) => ApplyDetailed(target).Applied;

    public PasteApplyResult ApplyDetailed(ImageJob? target)
    {
        if (target is null) return new(false, false);

        var nextPlayback = Playback with { };
        nextPlayback.Validate();

        if (target.Regions.Count == 0)
        {
            var created = LayerGraph.Copy(_templateRegions, out var createdMap, newIds: true);
            if (created.Count == 0) return new(false, false);
            foreach (var region in created)
            {
                region.Cutout = null;
                region.DigitDividers = [];
                region.Clips = CloneClips(region.Clips);
                region.Validate();
            }
            LayerGraph.Validate(created);
            var createdFocus = _templateBlurFocus?.Remap(createdMap);
            createdFocus?.Validate();
            target.Regions = created;
            if (createdFocus is not null) target.BlurFocus = createdFocus;
            target.Playback = nextPlayback;
            return new(true, true);
        }

        var appliedClips = false;
        if (ClipCount > 0)
        {
            var targetRegions = OrderedRegions(target.Regions);
            var onlyChildAnimatedOnSource = AnimatedRegionCount == 1 &&
                                            Slots.Any(slot => slot.HasParent && slot.Clips.Count > 0) &&
                                            targetRegions.All(region => region.ParentId is null);
            var candidates = (Slots.Count > targetRegions.Count && Slots.Any(slot => slot.Clips.Count == 0)) || onlyChildAnimatedOnSource
                ? Slots.Where(slot => slot.Clips.Count > 0).ToList()
                : Slots.ToList();
            if (candidates.Count == 0 && _templateBlurFocus is null) return new(false, false);

            if (candidates.Count > 0)
            {
                var assigned = new Dictionary<Guid, List<EffectClip>>(target.Regions.Count);
                var usedCandidate = new bool[candidates.Count];

                foreach (var targetRegion in targetRegions)
                {
                    if (IsDefaultRegionName(targetRegion.Name)) continue;
                    var matchIndex = -1;
                    for (var i = 0; i < candidates.Count; i++)
                    {
                        if (usedCandidate[i] || IsDefaultRegionName(candidates[i].Name)) continue;
                        if (string.Equals(candidates[i].Name, targetRegion.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            matchIndex = i;
                            break;
                        }
                    }
                    if (matchIndex >= 0)
                    {
                        usedCandidate[matchIndex] = true;
                        assigned[targetRegion.Id] = CloneClips(candidates[matchIndex].Clips);
                    }
                }

                if (candidates.Count == 1 && assigned.Count == 0)
                {
                    var single = candidates[0];
                    var hasRoute = single.Clips.Any(clip => clip.Options.Kind == EffectKind.TravelRoute);
                    if (targetRegions.Count == 1 || hasRoute)
                    {
                        var chosen = targetRegions.FirstOrDefault(region => region.Id != target.BlurFocus?.BackgroundId) ?? targetRegions[0];
                        assigned[chosen.Id] = CloneClips(single.Clips);
                    }
                    else
                    {
                        var priorAnimatedChildren = targetRegions
                            .Where(region => region.ParentId is not null && region.Clips.Count > 0)
                            .ToList();
                        var rootAnimated = targetRegions.Any(region => region.ParentId is null && region.Clips.Count > 0);
                        if (priorAnimatedChildren.Count > 0 && !rootAnimated)
                        {
                            foreach (var child in priorAnimatedChildren)
                                assigned[child.Id] = CloneClips(single.Clips);
                        }
                        else
                        {
                            var eligibleRoots = targetRegions
                                .Where(region => region.ParentId is null &&
                                                 region.Id != target.BlurFocus?.BackgroundId &&
                                                 !(region.Masks.Count > 0 && region.Clips.Count == 0))
                                .ToList();
                            if (eligibleRoots.Count == 0)
                                eligibleRoots.Add(targetRegions.FirstOrDefault(region => region.Id != target.BlurFocus?.BackgroundId) ?? targetRegions[0]);
                            foreach (var root in eligibleRoots)
                                assigned[root.Id] = CloneClips(single.Clips);
                        }
                    }
                }
                else
                {
                    var nextIndex = 0;
                    foreach (var targetRegion in targetRegions)
                    {
                        if (assigned.ContainsKey(targetRegion.Id)) continue;
                        if (targetRegion.Id == target.BlurFocus?.BackgroundId)
                        {
                            var remainingCandidates = 0;
                            for (var i = nextIndex; i < candidates.Count; i++)
                                if (!usedCandidate[i]) remainingCandidates++;
                            var remainingNonBgTargets = targetRegions.Count(region => !assigned.ContainsKey(region.Id) && region.Id != target.BlurFocus?.BackgroundId);
                            if (remainingCandidates <= remainingNonBgTargets)
                            {
                                assigned[targetRegion.Id] = [];
                                continue;
                            }
                        }
                        while (nextIndex < candidates.Count && usedCandidate[nextIndex]) nextIndex++;
                        if (nextIndex < candidates.Count)
                        {
                            usedCandidate[nextIndex] = true;
                            assigned[targetRegion.Id] = CloneClips(candidates[nextIndex].Clips);
                            nextIndex++;
                        }
                        else
                        {
                            assigned[targetRegion.Id] = [];
                        }
                    }
                }

                foreach (var region in target.Regions)
                    if (!assigned.ContainsKey(region.Id))
                        assigned[region.Id] = [];

                foreach (var region in target.Regions)
                    (region with { Clips = assigned[region.Id] }).Validate();

                foreach (var region in target.Regions)
                    region.Clips = assigned[region.Id];
                appliedClips = true;
            }
        }

        var createdFocusRegions = false;
        var appliedFocus = false;
        if (_templateBlurFocus is not null)
        {
            appliedFocus = ApplyBlurFocusToTarget(target, out createdFocusRegions);
        }

        if (!appliedClips && !appliedFocus) return new(false, false);
        target.Playback = nextPlayback;
        return new(true, createdFocusRegions);
    }

    private bool ApplyBlurFocusToTarget(ImageJob target, out bool createdRegions)
    {
        createdRegions = false;
        if (_templateBlurFocus is null) return false;

        var orderedTemplates = OrderedRegions(_templateRegions);
        var orderedTargets = OrderedRegions(target.Regions);
        var visibleTargets = orderedTargets.Where(r => LayerGraph.Visible(r, target.Regions)).ToList();
        var usedTargetIds = new HashSet<Guid>();
        var regionMap = new Dictionary<Guid, Guid>();
        var addedRegions = new List<EffectRegion>();

        static double BoundsDelta(NormalizedRect a, NormalizedRect b) =>
            Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Width - b.Width) + Math.Abs(a.Height - b.Height);

        EffectRegion CloneStandalone(EffectRegion tmpl)
        {
            var copy = tmpl.Copy(newIds: true);
            copy.Cutout = null;
            copy.DigitDividers = [];
            copy.Clips = CloneClips(tmpl.Clips);
            copy.ParentId = null;
            if (copy.Role == RegionRole.EffectArea) copy.Role = RegionRole.Object;
            copy.Enabled = true;
            copy.Validate();
            return copy;
        }

        NormalizedRect mappedBgBounds = new(0, 0, 1, 1);
        var stepTemplates = _templateBlurFocus.Steps
            .Select(s => orderedTemplates.FirstOrDefault(r => r.Id == s.RegionId))
            .Where(r => r is not null)
            .Cast<EffectRegion>()
            .ToList();
        if (stepTemplates.Count == 0) return false;

        if (!_templateBlurFocus.WholeFrame)
        {
            var bgTemplate = orderedTemplates.FirstOrDefault(r => r.Id == _templateBlurFocus.BackgroundId);
            if (bgTemplate is null) return false;

            bool CanCoverSteps(NormalizedRect outer) =>
                stepTemplates.All(s => LiveCG.Core.BlurFocus.Inside(s.Bounds, outer));

            EffectRegion? matchedBg = null;
            if (!IsDefaultRegionName(bgTemplate.Name))
            {
                matchedBg = visibleTargets.FirstOrDefault(r =>
                    !IsDefaultRegionName(r.Name) &&
                    string.Equals(r.Name, bgTemplate.Name, StringComparison.OrdinalIgnoreCase) &&
                    CanCoverSteps(r.Bounds));
            }
            matchedBg ??= visibleTargets
                .Where(r => BoundsDelta(r.Bounds, bgTemplate.Bounds) <= 0.04 && CanCoverSteps(r.Bounds))
                .OrderBy(r => BoundsDelta(r.Bounds, bgTemplate.Bounds))
                .FirstOrDefault();
            if (matchedBg is null && orderedTemplates.Count == orderedTargets.Count)
            {
                var idx = orderedTemplates.IndexOf(bgTemplate);
                if (idx >= 0 && idx < orderedTargets.Count && LayerGraph.Visible(orderedTargets[idx], target.Regions))
                {
                    var candidateBg = orderedTargets[idx];
                    var allStepsInside = _templateBlurFocus.Steps.All(s =>
                    {
                        var sIdx = orderedTemplates.FindIndex(r => r.Id == s.RegionId);
                        return sIdx >= 0 && sIdx < orderedTargets.Count && sIdx != idx &&
                               LayerGraph.Visible(orderedTargets[sIdx], target.Regions) &&
                               LiveCG.Core.BlurFocus.Inside(orderedTargets[sIdx].Bounds, candidateBg.Bounds);
                    });
                    if (allStepsInside) matchedBg = candidateBg;
                }
            }

            if (matchedBg is not null)
            {
                usedTargetIds.Add(matchedBg.Id);
                regionMap[bgTemplate.Id] = matchedBg.Id;
                mappedBgBounds = matchedBg.Bounds;
            }
            else
            {
                var createdBg = CloneStandalone(bgTemplate);
                addedRegions.Add(createdBg);
                usedTargetIds.Add(createdBg.Id);
                regionMap[bgTemplate.Id] = createdBg.Id;
                mappedBgBounds = createdBg.Bounds;
            }
        }

        foreach (var stepTmpl in stepTemplates)
        {
            bool ValidStepCandidate(EffectRegion r) =>
                !usedTargetIds.Contains(r.Id) &&
                (_templateBlurFocus.WholeFrame || LiveCG.Core.BlurFocus.Inside(r.Bounds, mappedBgBounds));

            EffectRegion? matchedStep = null;
            if (!IsDefaultRegionName(stepTmpl.Name))
            {
                matchedStep = visibleTargets.FirstOrDefault(r =>
                    ValidStepCandidate(r) &&
                    !IsDefaultRegionName(r.Name) &&
                    string.Equals(r.Name, stepTmpl.Name, StringComparison.OrdinalIgnoreCase));
            }
            matchedStep ??= visibleTargets
                .Where(r => ValidStepCandidate(r) && BoundsDelta(r.Bounds, stepTmpl.Bounds) <= 0.04)
                .OrderBy(r => BoundsDelta(r.Bounds, stepTmpl.Bounds))
                .FirstOrDefault();
            if (matchedStep is null && orderedTemplates.Count == orderedTargets.Count)
            {
                var idx = orderedTemplates.IndexOf(stepTmpl);
                if (idx >= 0 && idx < orderedTargets.Count &&
                    LayerGraph.Visible(orderedTargets[idx], target.Regions) &&
                    ValidStepCandidate(orderedTargets[idx]))
                    matchedStep = orderedTargets[idx];
            }

            if (matchedStep is not null)
            {
                usedTargetIds.Add(matchedStep.Id);
                regionMap[stepTmpl.Id] = matchedStep.Id;
            }
            else
            {
                var createdStep = CloneStandalone(stepTmpl);
                addedRegions.Add(createdStep);
                usedTargetIds.Add(createdStep.Id);
                regionMap[stepTmpl.Id] = createdStep.Id;
            }
        }

        if (target.Regions.Count + addedRegions.Count > 100)
            throw new InvalidDataException("영역은 파일당 최대 100개입니다.");

        var nextFocus = _templateBlurFocus.Remap(regionMap);
        if (nextFocus is null) return false;

        if (addedRegions.Count > 0)
        {
            target.Regions.AddRange(addedRegions);
            LayerGraph.Validate(target.Regions);
            createdRegions = true;
        }
        target.BlurFocus = nextFocus;
        return true;
    }

    public static List<EffectClip> CloneClips(IEnumerable<EffectClip> clips)
    {
        var instances = new Dictionary<Guid, Guid>();
        var sequences = new Dictionary<Guid, Guid>();
        var result = new List<EffectClip>();
        foreach (var item in clips)
        {
            var copy = item.Copy(newId: true);
            if (copy.Motion is { } motion)
            {
                copy.Motion = motion with
                {
                    Tracks = motion.Tracks.Select(track => track with
                    {
                        Keys = track.Keys.Select(key => key with { Id = Guid.NewGuid() }).ToList()
                    }).ToList()
                };
            }
            if (copy.AssetInstanceId is { } instanceId)
            {
                if (!instances.TryGetValue(instanceId, out var nextInstance))
                    instances[instanceId] = nextInstance = Guid.NewGuid();
                copy.AssetInstanceId = nextInstance;
            }
            if (copy.SequenceId is { } sequenceId)
            {
                if (!sequences.TryGetValue(sequenceId, out var nextSequence))
                    sequences[sequenceId] = nextSequence = Guid.NewGuid();
                copy.SequenceId = nextSequence;
            }
            copy.Validate();
            result.Add(copy);
        }
        return result;
    }

    public static List<EffectRegion> OrderedRegions(IReadOnlyList<EffectRegion> regions)
    {
        var result = new List<EffectRegion>(regions.Count);
        void Visit(EffectRegion region)
        {
            result.Add(region);
            if (region.Role == RegionRole.Group)
            {
                foreach (var child in regions.Where(candidate => candidate.ParentId == region.Id))
                    Visit(child);
            }
        }
        foreach (var root in regions.Where(region => region.ParentId is null))
            Visit(root);
        foreach (var orphan in regions.Where(region => !result.Contains(region)))
            result.Add(orphan);
        return result;
    }

    private static bool IsDefaultRegionName(string? name) =>
        string.IsNullOrWhiteSpace(name) || string.Equals(name.Trim(), "영역", StringComparison.Ordinal);
}
