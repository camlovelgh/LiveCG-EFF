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
            check((bool)previewType.GetProperty("IsClean")!.GetValue(preview)!, "dialog starts on the clean original");
            Click("다음 →");
            check(Equals(active.GetValue(preview), first.Id), "next starts the first emphasis");
            Thread.Sleep(130);
            controls.OfType<Slider>().First(slider => slider.Maximum == 64).Value = 8;
            var number = controls.OfType<TextBox>().First();
            check(number.Text == "8" && Pixel(52, 24).Red is > 50 and < 210, "blur slider immediately changes rendered pixels and numeric input");
            number.Text = "0";
            check(Pixel(52, 24).Red == image.GetPixel(52, 24).Red, "precise blur input immediately clears blur");
            var strength = (ComboBox)type.GetField("_strength", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            strength.SelectedIndex = 4;
            check(Pixel(17, 50).Red > 240 && Pixel(17, 50).Green < 15, "strength change immediately enlarges selected pixels");
            var steps = (List<BlurFocusStep>)type.GetField("_steps", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var custom=controls.OfType<CheckBox>().Single(box=>Equals(box.Content,"확대량 직접 조절"));
            var border=controls.OfType<CheckBox>().Single(box=>Equals(box.Content,"강조 영역 테두리"));
            custom.IsChecked=true;
            border.IsChecked=true;
            var top=Pixel(82,1);
            check(steps[0].FitPercent==100&&top.Red>240&&top.Green>240&&top.Blue>240&&Pixel(80,50)==SKColors.Red,"screen fit centers the original aspect and draws a visible stroke at the output boundary");
            controls.OfType<Slider>().Single(slider=>slider.Maximum==300).Value=15;
            check((int)type.GetField("_transitionFrames",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)! == 15,"transition slider stores an exact frame count");
            border.IsChecked=false;
            custom.IsChecked=false;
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

            var element = (FrameworkElement)preview;
            element.Measure(new Size(160, 100));
            element.Arrange(new Rect(0, 0, 160, 100));
            previewType.GetProperty("EditPlacement")!.SetValue(preview, true);
            object? Placement(string method, params object[] args) => previewType.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(preview, args);
            var grabbed = Equals(Placement("BeginPlacement", new SKPoint(.75f, .825f)), true);
            Placement("MovePlacement", new SKPoint(.65f, .725f));
            Placement("EndPlacement");
            var moved = steps[0].Graphic!.Bounds;
            check(grabbed && Math.Abs(moved.X - .55) < .001 && Math.Abs(moved.Y - .65) < .001 && moved.Width == originalBounds.Width,
                "dragging the replacement on the canvas updates its saved position");
            var corner = new SKPoint((float)(moved.X + moved.Width), (float)(moved.Y + moved.Height));
            var cornerGrabbed = Equals(Placement("BeginPlacement", corner), true);
            Placement("MovePlacement", new SKPoint(corner.X + .1f, corner.Y + .075f));
            Placement("EndPlacement");
            var resized = steps[0].Graphic!.Bounds;
            check(cornerGrabbed && Math.Abs(resized.Width - .30) < .001 && Math.Abs(resized.Height - .225) < .001,
                "dragging a corner resizes the replacement proportionally");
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
