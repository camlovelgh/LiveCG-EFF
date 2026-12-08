using System.Diagnostics;
using System.Text.Json;
using LiveCG.Core;
using SkiaSharp;

internal static class BackgroundRepairChecks
{
    public static async Task Run(string folder,Action<bool,string> check)
    {
        var path=Directory.CreateDirectory(Path.Combine(folder,"gradient-repair-"+Guid.NewGuid().ToString("N"))).FullName;
        var sourcePath=Path.Combine(path,"gradient.png");
        using var gradient=new SKBitmap(160,100);
        for(var y=0;y<76;y++)
            for(var x=0;x<160;x++)gradient.SetPixel(x,y,new((byte)(32+x*.8+y*.32),(byte)(50+x*.43+y*.75),(byte)(120-x*.28+y*.32)));
        using var source=gradient.Copy();
        using(var canvas=new SKCanvas(source))
        using(var font=new SKFont(SKTypeface.Default,44))
        using(var white=new SKPaint{Color=SKColors.White,IsAntialias=true})
            canvas.DrawText("802",40,59,SKTextAlign.Left,font,white);
        SourceImage.SavePng(source,sourcePath);
        var region=new EffectRegion
        {
            Bounds=new(.19,.16,.64,.54),ContentOnly=true,SeparationTarget=SeparationTarget.Text,TextInkColor="#FFFFFF",
            TextSettings=new(){RangeMode=true},BackgroundRepair=new(){Mode=BackgroundRepairMode.Automatic},
            Clips=[new(){Duration=1,Options=new(){Kind=EffectKind.ZoomIn}}]
        };
        var rect=ObjectExtractor.PixelRect(region.Bounds,source.Width,source.Height);
        using var crop=new SKBitmap();
        source.ExtractSubset(crop,rect);
        var background=RegionSeparation.Background(source,region);
        using var text=TextSeparation.Extract(crop,background,SKColors.White,region.TextSettings);
        var mask=text.Mask;
        var erase=mask.Morph(1,true);
        region.Cutout=mask.Encode() with{ForegroundPng=ObjectExtractor.EncodeBitmap(text.Foreground),ErasePng=erase.Encode().MaskPng};
        var ink=Enumerable.Range(0,mask.Alpha.Length)
            .Select(i=>(X:i%mask.Width+rect.Left,Y:i/mask.Width+rect.Top,I:i))
            .Where(p=>source.GetPixel(p.X,p.Y)==SKColors.White).ToArray();
        check(ink.Length>100&&ink.All(p=>mask.Alpha[p.I]==255)&&mask.Alpha[2]==0,"gradient text separation preserves the numeral cores and removes surrounding gradient");
        var backgroundSamples=ink.Where((_,i)=>i%(Math.Max(1,ink.Length/10))==0).Select(p=>new
        {
            x=p.X,y=p.Y,r=gradient.GetPixel(p.X,p.Y).Red,g=gradient.GetPixel(p.X,p.Y).Green,b=gradient.GetPixel(p.X,p.Y).Blue
        }).ToArray();
        using var scene=new EffectScene(source);
        using var native=scene.Render([region],new(),0);
        static bool Close(SKColor a,SKColor b,int limit)=>Math.Max(Math.Abs(a.Red-b.Red),Math.Max(Math.Abs(a.Green-b.Green),Math.Abs(a.Blue-b.Blue)))<=limit;
        check(ink.All(p=>Close(native.GetPixel(p.X,p.Y),gradient.GetPixel(p.X,p.Y),3))&&native.GetPixel(60,90).Alpha==0,"native frame restores a diagonal gradient without filling transparent pixels");
        using(var pattern=new SKBitmap(44,24))
        {
            var a=new SKColor(120,30,15);var b=new SKColor(170,65,40);
            for(var y=0;y<24;y++)for(var x=0;x<44;x++)pattern.SetPixel(x,y,(x/5+y/4)%2==0?a:b);
            using(var paint=new SKPaint{Color=SKColors.Lime})using(var canvas=new SKCanvas(pattern))canvas.DrawRect(15,6,14,12,paint);
            var separated=ObjectExtractor.Extract(pattern,new(){Mode=ExtractionMode.BackgroundColor,Background=a,BackgroundColors=["#aa4128"],RangeMode=true,Tolerance=8,Feather=0});
            check(separated.Alpha[8]==0&&separated.Alpha[10*44+22]==255,"object range separation removes both sampled pattern colors and protects the object");
        }
        var job=new ImageJob{SourcePath=sourcePath,Width=160,Height=100,Regions=[region],Playback=new(){Enabled=false}};
        var webm=Path.Combine(path,"gradient.webm");var options=new VideoOptions{Fps=30,EndHold=0,Crf=8};
        await new WebmExporter(RuntimePaths.Ffmpeg).ExportAsync(job,options,webm,true,null,default);
        using var decoded=await DecodeFrame(webm,path,0);
        check(decoded is not null&&backgroundSamples.All(p=>Close(decoded.GetPixel(p.x,p.y),new(p.r,p.g,p.b),12))
            &&decoded.GetPixel(60,90).Alpha==0,"encoded VP9 WebM preserves the restored gradient and transparency");
        var entry=LinkedOutput.SourceTarget(job,"");
        await LinkedOutput.ExportAsync(job,options,entry,default);
        File.WriteAllText(Path.Combine(folder,"gradient-repair-test.json"),JsonSerializer.Serialize(new{entry,backgroundSamples}));
        await CheckFocusWebm(job,region,path,options,check);
    }

    private static async Task CheckFocusWebm(ImageJob job,EffectRegion region,string path,VideoOptions options,Action<bool,string> check)
    {
        using var graphic=new SKBitmap(48,24);
        graphic.Erase(SKColors.Cyan);
        var step=new BlurFocusStep(region.Id)
        {
            Entrance=BlurFocusEntrance.RotateZoom,RotationDegrees=-42,Placement=new(.04,.1,.7,.59),
            Graphic=new("replacement.png",ObjectExtractor.EncodeBitmap(graphic),new(.5,.25,.4,.32)),
            Stroke=new(4,"#FFFF00"){Highlight=false}
        };
        job.BlurFocus=new(){WholeFrame=true,IncludeInWebm=true,BlurPixels=4,TransitionFrames=15,Steps=[step]};
        var plan=PlaybackPlan.Create(job,options);
        check(plan.WebmFrameCount-plan.TimelineWebmFrameCount==90,"WebM includes the authored transition, one-second holds and clean return when enabled");
        var webm=Path.Combine(path,"focus-motion.webm");
        await new WebmExporter(RuntimePaths.Ffmpeg).ExportAsync(job,options,webm,true,null,default);
        using var held=await DecodeFrame(webm,path,plan.TimelineWebmFrameCount+20);
        using var clean=await DecodeFrame(webm,path,plan.WebmFrameCount-1);
        using var original=SourceImage.Read(job);
        static bool Cyan(SKColor pixel)=>pixel.Red<45&&pixel.Green>210&&pixel.Blue>210;
        check(held is not null&&Cyan(held.GetPixel(112,40))&&held.GetPixel(79,40).Red>210&&held.GetPixel(79,40).Green>200
            &&clean is not null&&Math.Abs(clean.GetPixel(10,15).Green-original.GetPixel(10,15).Green)<12&&clean.GetPixel(60,90).Alpha==0,
            "encoded focus WebM holds the replacement-only outline and returns to the clean original");
    }

    private static async Task<SKBitmap?> DecodeFrame(string webm,string path,int frame)
    {
        var extracted=Path.Combine(path,$"{Path.GetFileNameWithoutExtension(webm)}-{frame}.png");
        var start=new ProcessStartInfo(RuntimePaths.Ffmpeg){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in new[]{"-v","error","-y","-c:v","libvpx-vp9","-i",webm,"-vf",$"select=eq(n\\,{frame})","-frames:v","1",extracted})
            start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;
        await process.WaitForExitAsync();
        return process.ExitCode==0?SKBitmap.Decode(extracted):null;
    }
}
