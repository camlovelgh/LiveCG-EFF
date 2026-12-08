using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using LiveCG.App;
using LiveCG.Core;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

internal static class BlurFocusPreviewChecks
{
    public static void Run(string folder, Action<bool, string> check)
    {
        var path = Path.Combine(folder, "preview-blur.png");
        using var image = new SKBitmap(160, 100);
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
                image.SetPixel(x, y, (x / 2 + y / 2) % 2 == 0 ? SKColors.White : SKColors.Black);
        using (var canvas = new SKCanvas(image))
        using (var paint = new SKPaint { Color = SKColors.Red }) canvas.DrawRect(20, 35, 28, 30, paint);
        SourceImage.SavePng(image, path);
        var bg = new EffectRegion { Bounds = new(.05, .1, .9, .8) };
        var first = new EffectRegion { Bounds = new(.125, .35, .175, .3) };
        var second = new EffectRegion { Bounds = new(.4, .35, .175, .3) };
        var settings = new BlurFocus { BackgroundId = bg.Id, BlurPixels = 0, Seconds = .1, Steps = [new(first.Id), new(second.Id)] };
        var job = new ImageJob { SourcePath = path, Width = 160, Height = 100, Regions = [bg, first, second], BlurFocus = settings };
        var type = typeof(MainWindow).Assembly.GetType("LiveCG.App.BlurFocusWindow")!;
        var window = (Window)Activator.CreateInstance(type, job, bg.Id, 30)!;
        var preview = type.GetField("_preview", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var previewType = preview.GetType();
        var active = previewType.GetProperty("Active")!;
        var controls = Descendants(window).ToArray();
        var steps = (List<BlurFocusStep>)type.GetField("_steps", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var element=(FrameworkElement)preview;
        element.Measure(new Size(160,100));element.Arrange(new Rect(0,0,160,100));
        object? Placement(string method, params object[] args)
        {
            var member=previewType.GetMethod(method,BindingFlags.NonPublic | BindingFlags.Instance)!;
            var values=member.GetParameters().Select((parameter,index)=>index<args.Length?args[index]:parameter.DefaultValue).ToArray();
            return member.Invoke(preview,values);
        }
        void Click(string label) => controls.OfType<Button>().Single(b => Equals(b.Content, label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SKColor Pixel(int x, int y)
        {
            var info = new SKImageInfo(160, 100);
            using var surface = SKSurface.Create(info);
            previewType.GetMethod("OnPaintSurface", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(preview, [new SKPaintSurfaceEventArgs(surface, info)]);
            using var result = surface.Snapshot();
            using var bitmap = SKBitmap.FromImage(result);
            return bitmap.GetPixel(x, y);
        }
        try
        {
            var cleanJob=job.Snapshot();cleanJob.BlurFocus=null;
            var newWindow=(Window)Activator.CreateInstance(type,cleanJob,bg.Id,30)!;
            try
            {
                var initial=Descendants(newWindow).ToArray();
                check(initial.OfType<ComboBox>().Single(box=>box.Name=="FocusPlaybackMode").SelectedItem as string=="일반 타임라인 재생" &&
                    initial.OfType<CheckBox>().Single(box=>Equals(box.Content,"교체 이미지를 강조 영역에 맞춤")).IsChecked==true,
                    "new focus settings default to ordinary timeline playback and automatic graphic matching");
                var oldWorkspace=System.Text.Json.JsonSerializer.Deserialize<WorkspaceState>("{}")!;
                var savedWorkspace=System.Text.Json.JsonSerializer.Deserialize<WorkspaceState>(
                    System.Text.Json.JsonSerializer.Serialize(new WorkspaceState{HighlightPlacementSnap=false}))!;
                type.GetProperty("SnapPlacement")!.SetValue(newWindow,savedWorkspace.HighlightPlacementSnap);
                check(oldWorkspace.HighlightPlacementSnap&&initial.OfType<CheckBox>().Single(box=>Equals(box.Content,"배치 스냅")).IsChecked==false,
                    "workspace settings restore disabled placement snapping and older settings default to enabled");
            }
            finally{newWindow.Close();}
            check((bool)previewType.GetProperty("IsClean")!.GetValue(preview)!, "dialog starts on the clean original");
            Click("다음 →");
            check(Equals(active.GetValue(preview), first.Id), "next starts the first emphasis");
            Thread.Sleep(130);
            controls.OfType<Slider>().First(slider => slider.Maximum == 64).Value = 8;
            var number = controls.OfType<TextBox>().First();
            check(number.Text == "8" && Pixel(52, 24).Red is > 50 and < 210, "blur slider immediately changes rendered pixels and numeric input");
            number.Text = "0";
            check(Pixel(52, 24).Red == image.GetPixel(52, 24).Red, "precise blur input immediately clears blur");
            Click("강조 배치 편집");
            var snap=controls.OfType<CheckBox>().Single(box=>Equals(box.Content,"배치 스냅"));
            check(snap.IsChecked==true&&snap.Visibility==Visibility.Visible,"highlight snapping is enabled by default in placement edit mode");
            snap.IsChecked=false;
            var original=steps[0].TargetBounds(first.Bounds,160,100);
            var center=new SKPoint((float)(original.X+original.Width/2),(float)(original.Y+original.Height/2));
            var grabbedHighlight=Equals(Placement("BeginPlacement",center,false),true);
            Placement("MovePlacement",new SKPoint(center.X+.25f,center.Y+.1f));Placement("EndPlacement");
            var highlight=steps[0].Placement!;
            check(grabbedHighlight&&Math.Abs(highlight.X-original.X-.25)<.001&&Math.Abs(highlight.Y-original.Y-.1)<.001&&Pixel(74,60)==SKColors.Red,
                "dragging the original highlight changes its final preview and saved position");
            var edge=new SKPoint((float)highlight.X,(float)(highlight.Y+highlight.Height/2));
            var gotEdge=Equals(Placement("BeginPlacement",edge,true),true);
            Placement("MovePlacement",new SKPoint(edge.X+.07f,edge.Y));Placement("EndPlacement");
            check(gotEdge&&steps[0].Placement==highlight&&steps[0].Crop is {Left:>.3,Right:0}&&Pixel(60,60)!=SKColors.Red&&Pixel(74,60)==SKColors.Red,
                "Alt-dragging a highlight edge crops it without changing placement or stretching pixels");
            var corner=new SKPoint((float)(highlight.X+highlight.Width),(float)(highlight.Y+highlight.Height));
            var cornerHit=Equals(Placement("BeginPlacement",corner,false),true);
            Placement("MovePlacement",new SKPoint(corner.X+.07f,corner.Y+.09f));Placement("EndPlacement");
            check(cornerHit&&steps[0].Placement!.Width>highlight.Width&&Math.Abs(steps[0].Placement!.Width/steps[0].Placement!.Height-highlight.Width/highlight.Height)<.001,
                "dragging a highlight corner scales it proportionally after cropping");
            var refresh=type.GetMethod("Refresh",BindingFlags.NonPublic | BindingFlags.Instance)!;
            void DragHighlight(double x,double y,bool bypass=false)
            {
                steps[0]=steps[0] with{Placement=new(.23,.31,.2,.25),Crop=null};
                refresh.Invoke(window,[0]);
                Placement("BeginPlacement",new SKPoint(.33f,.435f),false);
                Placement("MovePlacement",new SKPoint((float)(x+.1),(float)(y+.125)),bypass);
            }
            bool IsAt(double x,double y) => steps[0].Placement is { } bounds&&Math.Abs(bounds.X-x)<.0001&&Math.Abs(bounds.Y-y)<.0001;
            var guideColor=new SKColor(255,192,85);
            DragHighlight(.38,.2);
            check(IsAt(.38,.2),"turning placement snap off allows precise movement past the center");
            Placement("EndPlacement");
            snap.IsChecked=true;
            DragHighlight(.38,.2);
            check(IsAt(.4,.2)&&Pixel(80,80)==guideColor,"horizontal centering snaps X only and shows a vertical guide");
            Placement("EndPlacement");
            check(Pixel(80,80)!=guideColor,"the alignment guide disappears when the drag ends");
            DragHighlight(.2,.40);
            check(IsAt(.2,.375)&&Pixel(135,50)==guideColor,"vertical centering snaps Y only and shows a horizontal guide");
            Placement("EndPlacement");
            DragHighlight(.42,.40);
            check(IsAt(.4,.375),"dragging near both center lines centers both axes");
            Placement("EndPlacement");
            DragHighlight(.027,.71);
            check(IsAt(0,.75),"dragging near the left and bottom snaps both edges");
            Placement("EndPlacement");
            DragHighlight(.77,.04);
            check(IsAt(.8,0),"dragging near the right and top snaps both edges");
            Placement("EndPlacement");
            DragHighlight(.38,.40,bypass:true);
            check(IsAt(.38,.40)&&Pixel(80,80)!=guideColor,"Ctrl bypasses snapping and hides guides while held");
            Placement("EndPlacement");
            steps[0]=steps[0] with{Placement=null,Crop=null};
            refresh.Invoke(window,[0]);
            Click("재생 화면");
            check(snap.Visibility==Visibility.Collapsed,"the placement snap option is hidden during playback");
            controls.OfType<Slider>().Single(slider=>slider.Maximum==300).Value=15;
            check((int)type.GetField("_transitionFrames",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)! == 15,"transition slider stores an exact frame count");
            Click("다음 →");
            check(Equals(active.GetValue(preview), second.Id), "next previews the second area");
            Click("← 이전");
            check(Equals(active.GetValue(preview), first.Id), "previous returns to first area");
            Click("전체 블러");
            check(active.GetValue(preview) is null && settings.BlurPixels == 0 && settings.Steps[0].Strength == StrengthLevel.Medium,
                "full blur preview leaves saved settings unchanged");

            using var graphicBitmap = new SKBitmap(32, 15);
            graphicBitmap.Erase(SKColors.Magenta);
            using var graphicImage = SKImage.FromBitmap(graphicBitmap);
            using var png = graphicImage.Encode(SKEncodedImageFormat.Png, 100);
            var originalBounds = new NormalizedRect(.65, .75, .20, .15);
            steps[0] = steps[0] with { Graphic = new("교체.png", Convert.ToBase64String(png.ToArray()), originalBounds) };
            type.GetMethod("Refresh", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [0]);
            Click("처음부터");
            Click("← 이전");
            check(Equals(active.GetValue(preview), second.Id), "previous starts at the final authored region from clean");
            Click("다음 →");
            check((bool)previewType.GetProperty("IsClean")!.GetValue(preview)!, "next from the final region reverses the first step and returns to clean");
            Click("← 이전");
            Click("← 이전");
            check(Equals(active.GetValue(preview), first.Id), "previous walks backward through the authored order");
            Click("다음 →");
            check(Equals(active.GetValue(preview), second.Id), "next immediately changes direction from the current region");
            Click("← 이전");
            Click("← 이전");
            check((bool)previewType.GetProperty("IsClean")!.GetValue(preview)!, "previous from the first region returns to clean");
            Click("다음 →");
            var call = type.GetMethod("CallFocus", BindingFlags.NonPublic | BindingFlags.Instance)!;
            call.Invoke(window, [first.Id]);
            check((bool)previewType.GetProperty("IsClean")!.GetValue(preview)!, "same direct call returns to clean");
            call.Invoke(window, [first.Id]);
            check(Equals(active.GetValue(preview), first.Id), "direct call from clean activates its own region");
            call.Invoke(window, [second.Id]);
            check(Equals(active.GetValue(preview), second.Id), "different direct call switches to its own region");
            call.Invoke(window, [first.Id]);
            var scrub = previewType.GetMethod("Scrub")!;
            scrub.Invoke(preview, [first.Id, .5, 0d]);
            check(Pixel(75,64)==image.GetPixel(75,64),"the replacement is transparent at the start");
            scrub.Invoke(preview, [first.Id, .5, .5]);
            var midpoint = Pixel(75,64);
            check(midpoint.Red is >35 and <150 && midpoint.Blue is >35 and <150 && midpoint.Green<15&&Pixel(120,82)!=SKColors.Magenta,
                "replacement is already visible between the original and final placements halfway through enlargement");
            scrub.Invoke(preview, [first.Id, .5, 1d]);
            check(Pixel(120, 82) == SKColors.Magenta, "replacement reaches full opacity and size when enlargement ends");

            Click("교체 배치 편집");
            var grabbed = Equals(Placement("BeginPlacement", new SKPoint(.75f, .825f),false), true);
            Placement("MovePlacement", new SKPoint(.65f, .725f));
            Placement("EndPlacement");
            var moved = steps[0].Graphic!.Bounds;
            check(grabbed && Math.Abs(moved.X - .55) < .001 && Math.Abs(moved.Y - .65) < .001 && moved.Width == originalBounds.Width,
                "dragging the replacement on the canvas updates its saved position");
            var graphicCorner = new SKPoint((float)(moved.X + moved.Width), (float)(moved.Y + moved.Height));
            var graphicCornerGrabbed = Equals(Placement("BeginPlacement", graphicCorner,false), true);
            Placement("MovePlacement", new SKPoint(graphicCorner.X + .1f, graphicCorner.Y + .075f));
            Placement("EndPlacement");
            var resized = steps[0].Graphic!.Bounds;
            check(graphicCornerGrabbed && Math.Abs(resized.Width - .30) < .001 && Math.Abs(resized.Height - .225) < .001,
                "dragging a corner resizes the replacement proportionally");
            var graphicEdge=new SKPoint((float)resized.X,(float)(resized.Y+resized.Height/2));
            var graphicCropped=Equals(Placement("BeginPlacement",graphicEdge,true),true);
            Placement("MovePlacement",new SKPoint(graphicEdge.X+.05f,graphicEdge.Y));Placement("EndPlacement");
            check(graphicCropped&&steps[0].Graphic!.Bounds==resized&&steps[0].Graphic!.Crop is {Left:>.1},"Alt-drag also crops the replacement without resizing it");
            controls.OfType<CheckBox>().Single(box=>Equals(box.Content,"교체 이미지를 강조 영역에 맞춤")).IsChecked=true;
            var saved=steps[0];
            var target=saved.HighlightFrame(first.Bounds,160,100);
            check(saved.Graphic!.FollowFocus&&saved.GraphicFrame(target).Visible==target.Visible&&Pixel(34,50)==SKColors.Magenta,
                "automatic matching fills the exact highlight frame in the preview");
            var match=target.Visible;
            var matchedEdge=new SKPoint((float)(match.X+match.Width),(float)(match.Y+match.Height/2));
            var grabbedMatch=Equals(Placement("BeginPlacement",matchedEdge,true),true);
            Placement("MovePlacement",new SKPoint(matchedEdge.X-.04f,matchedEdge.Y));Placement("EndPlacement");
            check(grabbedMatch&&steps[0].Graphic is {FollowFocus:false,Crop.Right:>0},"editing the matched replacement switches to a manual crop");
            var originalStroke=controls.OfType<CheckBox>().Single(box=>Equals(box.Content,"강조 원본에 테두리"));
            var replacementStroke=controls.OfType<CheckBox>().Single(box=>Equals(box.Content,"교체 이미지에 테두리"));
            originalStroke.IsChecked=true;
            check(steps[0].Stroke is {Highlight:true,Graphic:false},"the original stroke can be enabled on its own");
            replacementStroke.IsChecked=true;
            check(steps[0].Stroke is {Highlight:true,Graphic:true},"both strokes can be enabled");
            originalStroke.IsChecked=false;
            check(steps[0].Stroke is {Highlight:false,Graphic:true},"the replacement stroke can remain enabled independently");
            replacementStroke.IsChecked=false;
            check(steps[0].Stroke is null,"both strokes can be turned off");

            var sequence=controls.OfType<ListBox>().Single(list=>list.ContextMenu is not null);
            void PlacementAction(string label)=>sequence.ContextMenu.Items.OfType<MenuItem>()
                .Single(item=>Equals(item.Header,label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            PlacementAction("최종 크기 복사");
            sequence.SelectedIndex=1;
            var previous=steps[1].HighlightFrame(second.Bounds,160,100).Visible;
            PlacementAction("최종 크기 붙여넣기 · 비율 유지");
            var resizedSecond=steps[1].HighlightFrame(second.Bounds,160,100).Visible;
            check(Math.Abs(resizedSecond.Width-target.Visible.Width)<.0001&&Math.Abs(resizedSecond.X+resizedSecond.Width/2-previous.X-previous.Width/2)<.0001,
                "the context menu copies the final size while preserving the receiving center");
            var selection=controls.OfType<ComboBox>().Single(box=>box.Items.Count==4&&Equals(box.Items[0],"확대"));
            selection.SelectedIndex=(int)BlurFocusEntrance.RotateZoom;
            check(steps[1].MotionAt(.5).Angle<0&&steps[1].MotionAt(1).Angle==0,"rotation zoom is stored and settles at the authored frame");
            selection.SelectedIndex=(int)BlurFocusEntrance.SlideZoom;
            check(steps[1].MotionAt(.5).Offset>0&&steps[1].MotionAt(1).Offset==0,"slide zoom is stored and settles at the authored frame");
            selection.SelectedIndex=(int)BlurFocusEntrance.FadeZoom;
            check(steps[1].MotionAt(.5).Opacity==.25&&steps[1].MotionAt(1).Opacity==1,"fade zoom fades to the same final opacity");
        }
        finally { window.Close(); }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
