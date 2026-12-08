using LiveCG.Core;
using SkiaSharp;
using System.Text.Json;

internal static class BlurFocusChecks
{
    public static async Task Create(string folder)
    {
        var fixture = Directory.CreateDirectory(Path.Combine(folder, "blur-focus-" + Guid.NewGuid().ToString("N"))).FullName;
        var source = Path.Combine(fixture, "순차 강조.png");
        using var image = new SKBitmap(160, 100);
        for (var y = 0; y < 100; y++)
            for (var x = 0; x < 160; x++)
                image.SetPixel(x, y, (x / 2 + y / 2) % 2 == 0 ? SKColors.White : SKColors.Black);
        using (var canvas = new SKCanvas(image))
        using (var paint = new SKPaint { Color = SKColors.Red })
        {
            canvas.DrawRect(20, 35, 28, 30, paint);
            paint.Color = SKColors.Lime;
            canvas.DrawRect(66, 35, 28, 30, paint);
            paint.Color = SKColors.Blue;
            canvas.DrawRect(112, 35, 28, 30, paint);
        }
        SourceImage.SavePng(image, source);
        var background = new EffectRegion { Bounds = new(.05, .1, .9, .8) };
        EffectRegion Area(int x) => new() { Bounds = new(x / 160d, .35, 28 / 160d, .30) };
        var first = Area(20);
        var second = Area(66);
        var third = Area(112);
        var job = new ImageJob
        {
            SourcePath = source, Width = 160, Height = 100,
            Playback = PlaybackSections.NewDefault(), Regions = [background, first, second, third],
            BlurFocus = new()
            {
                BackgroundId = background.Id, BlurPixels = 8, Seconds = 1, PlayTimelineBeforeFocus = false,
                Steps = [new(first.Id, StrengthLevel.VeryStrong), new(second.Id, StrengthLevel.VeryStrong), new(third.Id)]
            }
        };
        var project = Path.Combine(fixture, "블러 검사.livecg.json");
        DocumentStore.Save(project, new ProjectDocument { Jobs = [job] });
        var restored = DocumentStore.Load<ProjectDocument>(project).Jobs.Single();
        if (restored.Snapshot().BlurFocus?.Steps.Count != 3) throw new InvalidDataException("Blur focus did not round-trip.");
        var entry = LinkedOutput.SourceTarget(restored, "");
        await LinkedOutput.ExportAsync(restored, new(), entry, default);
        var timelineFolder = Directory.CreateDirectory(Path.Combine(fixture, "timeline")).FullName;
        var timelineSource = Path.Combine(timelineFolder, "타임라인 강조.png");
        File.Copy(source, timelineSource);
        job.SourcePath = timelineSource;
        job.Playback = new() { Enabled = true, IntroEnd = 1.5, LoopEnd = 3.5, ExitEnabled = false };
        job.Regions[1].Clips.Add(new() { Duration = 1.5, Options = new() { Kind = EffectKind.ZoomIn } });
        job.Regions[2].Clips.Add(new() { Start = 1.5, Duration = 2, Options = new() { Kind = EffectKind.Glow } });
        job.BlurFocus = job.BlurFocus! with { PlayTimelineBeforeFocus = true };
        DocumentStore.Save(project, new ProjectDocument { Jobs = [job] });
        var timeline = DocumentStore.Load<ProjectDocument>(project).Jobs.Single();
        if (timeline.Snapshot().BlurFocus?.PlayTimelineBeforeFocus != true)
            throw new InvalidDataException("Timeline mode did not round-trip.");
        var timelineEntry = LinkedOutput.SourceTarget(timeline, "");
        await LinkedOutput.ExportAsync(timeline, new(), timelineEntry, default);
        using var graphicBitmap=new SKBitmap(20,10);
        BlurFocusGraphic Graphic(SKColor color)
        {
            graphicBitmap.Erase(color);
            using var graphicImage=SKImage.FromBitmap(graphicBitmap);
            using var png=graphicImage.Encode(SKEncodedImageFormat.Png,100);
            return new("외부 이미지.png", Convert.ToBase64String(png.ToArray()), new(.75,.75,.20,.2)){Crop=new(.25,0,.25,0)};
        }
        var forwardSlots=BlurFocus.AssignSlots(job.BlurFocus!.Steps);
        var enhanced=restored.Snapshot();
        var enhancedFolder=Directory.CreateDirectory(Path.Combine(fixture,"advanced")).FullName;
        enhanced.SourcePath=Path.Combine(enhancedFolder,"강조 교체.png");
        File.Copy(source,enhanced.SourcePath);
        enhanced.BlurFocus=restored.BlurFocus! with { Seconds=1.4,Steps=[forwardSlots[2] with {FitPercent=100,Stroke=new(4,"#FFFF00"),Crop=new(.2,0,0,0)},
            forwardSlots[0] with{Graphic=Graphic(SKColors.Cyan),Stroke=new(3,"#FFFF00"){Graphic=false},Entrance=BlurFocusEntrance.RotateZoom,RotationDegrees=-26},
            forwardSlots[1] with{Graphic=Graphic(SKColors.Magenta) with{FollowFocus=true,Crop=null},Stroke=new(4,"#00FF00"){Highlight=false},Entrance=BlurFocusEntrance.SlideZoom}] };
        if(enhanced.BlurFocus.Steps.Select(step=>step.DirectSlot).SequenceEqual(new int?[]{3,1,2})==false)
            throw new InvalidDataException("Direct slots changed after sorting.");
        var enhancedProject=Path.Combine(enhancedFolder,"교체.livecg.json");
        DocumentStore.Save(enhancedProject,new ProjectDocument{Jobs=[enhanced]});
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(enhancedProject))!;
        var legacyGraphic = legacy["Jobs"]![0]!["BlurFocus"]!["Steps"]![1]!["Graphic"]!.AsObject();
        legacyGraphic["MixFrames"] = 10;
        legacyGraphic["Start"] = .6;
        legacyGraphic["Fade"] = .3;
        File.WriteAllText(enhancedProject, legacy.ToJsonString());
        enhanced=DocumentStore.Load<ProjectDocument>(enhancedProject).Jobs.Single();
        var focus=enhanced.BlurFocus!;
        if(focus.Steps[1].Graphic?.Bounds!=new NormalizedRect(.75,.75,.20,.2)||focus.FramesAt(24)!=34||focus.FramesAt(30)!=42||focus.FramesAt(60)!=84)
            throw new InvalidDataException("Legacy focus graphics or transition seconds did not migrate.");
        var original=third.Bounds;
        var step=focus.Steps[0];
        var target=step.TargetBounds(original,160,100);
        if(Math.Abs(target.Y-.02)>1e-8||Math.Abs(target.Height-.96)>1e-8||Math.Abs(target.Width/target.Height-original.Width/original.Height)>1e-8)
            throw new InvalidDataException("The full-screen fit distorts the region or clips its stroke.");
        var cropped=step.HighlightFrame(original,160,100);
        var graphicStep=step with{Graphic=focus.Steps[1].Graphic! with{FollowFocus=true}};
        var matched=graphicStep.GraphicFrame(cropped);
        if(matched.Visible!=cropped.Visible||!BlurFocus.Inside(matched.Visible,matched.Bounds)||
            Math.Abs(matched.Bounds.Width/matched.Bounds.Height-1)>.00001||focus.Steps[1].Graphic?.Crop is not {Left:.25})
            throw new InvalidDataException("The saved crops or the aspect-preserving automatic graphic match are invalid.");
        enhanced.BlurFocus=focus with{TransitionFrames=42};
        if(enhanced.BlurFocus.FramesAt(24)!=42||enhanced.BlurFocus.FramesAt(60)!=42)
            throw new InvalidDataException("Authored transition frame count changes when switching FPS.");
        var enhancedEntry=LinkedOutput.SourceTarget(enhanced,"");
        enhanced.OutputPath=enhancedEntry;
        await LinkedOutput.ExportAsync(enhanced,new(),enhancedEntry,default);
        var loader=File.ReadAllText(enhancedEntry);
        enhanced.BlurFocus.Steps[1]=enhanced.BlurFocus.Steps[1] with{Graphic=Graphic(SKColors.Magenta)};
        DocumentStore.Save(enhancedProject,new ProjectDocument{Jobs=[enhanced]});
        File.WriteAllText(Path.Combine(folder, "blur-focus-test.json"), JsonSerializer.Serialize(new { entry, timelineEntry,enhancedEntry,enhancedProject,loader }));
    }

    public static async Task RefreshGraphic(string folder)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "blur-focus-test.json")));
        var project = fixture.RootElement.GetProperty("enhancedProject").GetString()!;
        var entry = fixture.RootElement.GetProperty("enhancedEntry").GetString()!;
        var job = DocumentStore.Load<ProjectDocument>(project).Jobs.Single();
        if (job.OutputPath != entry) throw new InvalidDataException("The OBS entry changed when reopening the project.");
        await LinkedOutput.ExportAsync(job, new(), job.OutputPath, default);
        if (File.ReadAllText(entry) != fixture.RootElement.GetProperty("loader").GetString())
            throw new InvalidDataException("Refreshing the replacement graphic changed the OBS entry.");
    }
}
