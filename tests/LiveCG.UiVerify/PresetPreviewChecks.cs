using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveCG.App;
using LiveCG.Core;
using SkiaSharp;

internal static class PresetPreviewChecks
{
    public static void Run(MainWindow window,string folder,Action<bool,string> check)
    {
        var tabs=(TabControl)window.FindName("EffectsTabs");
        var list=(ListBox)window.FindName("BundledPresets");
        var includeSingle=(CheckBox)window.FindName("IncludeSinglePresetsCheck");
        tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(tab=>Equals(tab.Header,"모션 프리셋"));
        includeSingle.IsChecked=true;
        Pump();
        try
        {

        var names=new[]{"3D 카드 뒤집기","고무줄처럼 늘어나기","글자별 회전 상승"};
        var rows=new List<FrameworkElement>();
        for(var i=0;i<names.Length;i++)
        {
            var asset=list.Items.OfType<EffectAsset>().Single(item=>item.Name==names[i]);
            list.ScrollIntoView(asset);Pump();
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(asset);
            var preview=Descendants<AssetPreview>(row).Single();
            rows.Add(Descendants<Border>(row).Single(border=>Equals(border.Tag,"Bundled")));
            preview.BringIntoView();Pump();
            var width=(int)Math.Ceiling(preview.ActualWidth);
            var height=(int)Math.Ceiling(preview.ActualHeight);
            if(width==0||height==0){check(false,$"{asset.Name} thumbnail is visible");continue;}
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            var visual=new DrawingVisual();
            using(var drawing=visual.RenderOpen())drawing.DrawRectangle(new VisualBrush(preview),null,new Rect(0,0,width,height));
            bitmap.Render(visual);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var path=Path.Combine(folder,$"preset-{i+1}.png");
            using(var file=File.Create(path))encoder.Save(file);
            using var decoded=SKBitmap.Decode(path);
            var green=Enumerable.Range(0,height).SelectMany(y=>Enumerable.Range(0,width).Select(x=>(x,y)))
                .Where(p=>{var c=decoded.GetPixel(p.x,p.y);return c.Green>115&&c.Green-c.Red>34&&c.Green-c.Blue>15;}).ToArray();
            var bounds=green.Length==0?SKRect.Empty:new SKRect(green.Min(p=>p.x),green.Min(p=>p.y),green.Max(p=>p.x)+1,green.Max(p=>p.y)+1);
            check(width==102&&height==56&&green.Length>60&&Math.Abs(bounds.MidX-width/2f)<=5&&Math.Abs(bounds.MidY-height/2f)<=5,
                $"{asset.Name} preview is centered in its {width}×{height} thumbnail (object {bounds}, DPI {VisualTreeHelper.GetDpi(preview).DpiScaleX:0.##})");
        }

        bool TimerRunning()=>typeof(AssetPreview).GetField("SharedPreviewTimer",BindingFlags.NonPublic|BindingFlags.Static)?.GetValue(null) is DispatcherTimer{IsEnabled:true};
        void RaiseHover(FrameworkElement row,RoutedEvent routedEvent)=>row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=routedEvent});
        check(!TimerRunning(),"preset cards leave the preview timer stopped when idle");
        RaiseHover(rows[^1],Mouse.MouseEnterEvent);
        check(TimerRunning(),"hovering a preset row starts preview playback");
        RaiseHover(rows[^1],Mouse.MouseLeaveEvent);
        check(!TimerRunning(),"leaving the row stops preview playback");
        RaiseHover(rows[^1],Mouse.MouseEnterEvent);
        tabs.SelectedIndex=0;Pump();
        check(!TimerRunning(),"switching the effect tab stops the previous preset playback");
        }
        finally{includeSingle.IsChecked=false;Pump();}

        void Pump(){window.UpdateLayout();Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);}
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject item) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)
        {
            var child=VisualTreeHelper.GetChild(item,i);
            if(child is T value)yield return value;
            foreach(var descendant in Descendants<T>(child))yield return descendant;
        }
    }
}
