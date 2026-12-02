using System.Windows;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Globalization;
using System.Windows.Threading;
using LiveCG.Core;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace LiveCG.App;
public sealed class AssetThumbnailConverter:IValueConverter
{
    public object? Convert(object value,Type targetType,object parameter,CultureInfo culture)
    {
        try{if(value is not string{Length:>0} data)return null;using var stream=new MemoryStream(System.Convert.FromBase64String(data));var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();image.Freeze();return image;}catch(FormatException){return null;}catch(NotSupportedException){return null;}
    }
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
public sealed class AssetPreview:SKElement,IDisposable
{
    private static readonly List<AssetPreview> ActivePreviews=[];
    private static DispatcherTimer? SharedPreviewTimer;
    private static (SKBitmap Bitmap,NormalizedRect Bounds)? SharedStage;
    private static (SKBitmap Bitmap,NormalizedRect Bounds) GetSharedStage()=>SharedStage??=EffectSample.Stage(null,320,180);
    private static double RepresentativeTime(EffectAsset? asset)=>asset is null?0:Math.Max(.08,asset.Duration*.42);
    private static void RegisterPreview(AssetPreview preview)
    {
        if(!ActivePreviews.Contains(preview))ActivePreviews.Add(preview);
        if(SharedPreviewTimer is null)
        {
            SharedPreviewTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
            SharedPreviewTimer.Tick+=(_,_)=>
            {
                for(var i=0;i<ActivePreviews.Count;i++)
                {
                    var item=ActivePreviews[i];
                    if(!item.IsVisible||item.Asset is null)continue;
                    var hovered=item.IsMouseOver||(item._hostRow?.IsMouseOver==true);
                    if(hovered)
                    {
                        if(!item._wasHovered){item._wasHovered=true;item._time=0;}
                        else item._time=(item._time+.05)%Math.Max(.25,item.Asset.Duration+.45);
                        item.InvalidateVisual();
                    }
                    else if(item._wasHovered)
                    {
                        item._wasHovered=false;
                        item._time=RepresentativeTime(item.Asset);
                        item.InvalidateVisual();
                    }
                }
            };
        }
        if(!SharedPreviewTimer.IsEnabled)SharedPreviewTimer.Start();
    }
    private static void UnregisterPreview(AssetPreview preview)
    {
        ActivePreviews.Remove(preview);
        if(ActivePreviews.Count==0)SharedPreviewTimer?.Stop();
    }
    public static readonly DependencyProperty AssetProperty=DependencyProperty.Register(nameof(Asset),typeof(EffectAsset),typeof(AssetPreview),new PropertyMetadata(null,(d,_)=>((AssetPreview)d).ResetAsset()));
    public EffectAsset? Asset { get=>(EffectAsset?)GetValue(AssetProperty);set=>SetValue(AssetProperty,value); }
    private EffectScene? _scene;private EffectRegion? _region;private FrameworkElement? _hostRow;private double _time;private bool _wasHovered;
    public AssetPreview()
    {
        Height=115;Cursor=System.Windows.Input.Cursors.Hand;
        PaintSurface+=Paint;
        Loaded+=(_,_)=>{_hostRow=FindHostRow();RegisterPreview(this);InvalidateVisual();};
        Unloaded+=(_,_)=>Dispose();
    }
    private FrameworkElement? FindHostRow()
    {
        DependencyObject? cur=this;
        while(cur is not null)
        {
            cur=cur is System.Windows.Media.Visual?System.Windows.Media.VisualTreeHelper.GetParent(cur):LogicalTreeHelper.GetParent(cur);
            if(cur is System.Windows.Controls.ListBoxItem item)return item;
            if(cur is FrameworkElement fe&&fe.Tag as string is "Bundled" or "PresetCard")return fe;
        }
        return null;
    }
    public void RestartPreview(){_wasHovered=true;_time=0;InvalidateVisual();}
    private void ResetAsset()
    {
        _scene?.Dispose();_scene=null;_region=null;_wasHovered=false;_time=RepresentativeTime(Asset);InvalidateVisual();
    }
    private void EnsureScene()
    {
        if(_scene is not null||Asset is null)return;
        var stage=GetSharedStage();
        _scene=new(stage.Bitmap);
        var travel=Asset.Clips.Any(c=>c.Route is not null);
        _region=new()
        {
            Bounds=travel?new(.08,.08,.84,.84):stage.Bounds,
            OverlayOnly=travel,
            Background=travel?BackgroundMode.KeepOriginal:BackgroundMode.Transparent,
            Clips=Asset.Clips.Select(c=>c.Copy(false)).ToList()
        };
    }
    private void Paint(object? sender,SKPaintSurfaceEventArgs e)
    {
        var c=e.Surface.Canvas;
        c.Clear(_wasHovered?new SKColor(29,52,66):new SKColor(22,36,49));
        EnsureScene();
        if(_scene is null||_region is null||Asset is null)return;
        c.Save();
        var scale=Math.Min(e.Info.Width/320f,e.Info.Height/180f);
        c.Translate((e.Info.Width-320f*scale)/2f,(e.Info.Height-180f*scale)/2f);
        c.Scale(scale);
        _scene.Draw(c,[_region],Math.Min(_time,Asset.Duration));
        c.Restore();
        using var badgePaint=new SKPaint{IsAntialias=true,Color=new SKColor(10,18,26,185)};
        var durText=$"{Asset.Duration:0.#}s";
        using var font=new SKFont(SKTypeface.FromFamilyName("Arial",SKFontStyle.Bold),Math.Clamp(e.Info.Height*.16f,8.5f,11f));
        var tw=font.MeasureText(durText);
        var pill=SKRect.Create(e.Info.Width-tw-9,e.Info.Height-15,tw+7,13);
        c.DrawRoundRect(pill,3,3,badgePaint);
        badgePaint.Color=_wasHovered?new SKColor(109,255,208):new SKColor(190,212,226);
        c.DrawText(durText,pill.Left+3.5f,pill.Bottom-3f,font,badgePaint);
    }
    public void Dispose(){UnregisterPreview(this);_wasHovered=false;_scene?.Dispose();_scene=null;_region=null;}
}
public sealed class EffectThumbnail : SKElement, IDisposable
{
    private static readonly List<EffectThumbnail> ActiveThumbnails = [];
    private static DispatcherTimer? SharedTimer;
    private static void Register(EffectThumbnail thumb)
    {
        if (!ActiveThumbnails.Contains(thumb)) ActiveThumbnails.Add(thumb);
        if (SharedTimer is null)
        {
            SharedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
            SharedTimer.Tick += (_, _) =>
            {
                for (var i = 0; i < ActiveThumbnails.Count; i++)
                {
                    var item = ActiveThumbnails[i];
                    if (item.IsVisible && (item.IsMouseOver || item.Selected)) { item._time += .065; item.InvalidateVisual(); }
                }
            };
        }
        if (!SharedTimer.IsEnabled) SharedTimer.Start();
    }
    private static void Unregister(EffectThumbnail thumb)
    {
        ActiveThumbnails.Remove(thumb);
        if (ActiveThumbnails.Count == 0) SharedTimer?.Stop();
    }
    private readonly SKBitmap _sample;
    private readonly EffectScene _scene;
    private readonly EffectRegion _region;
    private double _time = .55;
    public EffectKind Kind { get; }
    public bool Selected { get; set; }
    public EffectThumbnail(EffectKind kind)
    {
        Kind=kind;Height=72;Margin=new Thickness(3);Cursor=System.Windows.Input.Cursors.Hand;
        _sample=new SKBitmap(280,140);
        using(var c=new SKCanvas(_sample))
        {
            c.Clear(new SKColor(30,44,60));
            using var p=new SKPaint{IsAntialias=true,Color=new SKColor(111,28,45)};c.DrawRoundRect(SKRect.Create(35,28,210,84),10,10,p);
            using var font=new SKFont(SKTypeface.FromFamilyName("Arial",SKFontStyle.Bold),38);p.Color=SKColors.White;c.DrawText("87,070",74,82,font,p);
        }
        _scene=new(_sample);
        _region=new(){Bounds=new(.14,.22,.72,.56),Clips=[new(){Duration=1.5,Options=new(){Kind=kind,Strength=StrengthLevel.Strong}}]};
        if(kind is EffectKind.PopReturn or EffectKind.Squash or EffectKind.HeartbeatPulse){_region.Clips[0].Loop=true;_region.Clips[0].LoopPeriod=.75;}else if(kind==EffectKind.Blink){_region.Clips[0].Loop=true;_region.Clips[0].LoopPeriod=1.5;}else if(kind==EffectKind.Wave){_region.Clips[0].Loop=true;_region.Clips[0].LoopPeriod=.9;}
        if(kind==EffectKind.TravelRoute){_region.Bounds=new(.05,.05,.9,.9);_region.OverlayOnly=true;_region.Background=BackgroundMode.KeepOriginal;_region.Clips[0].Route=TravelRoute.Example() with{Arrival=false,IconSize=34};_region.Clips[0].Duration=2;}
        PaintSurface+=Paint;
        MouseEnter+=(_,_)=>{_time=0;InvalidateVisual();};
        MouseLeave+=(_,_)=>{if(!Selected){_time=.55;InvalidateVisual();}};
        Loaded+=(_,_)=>Register(this);Unloaded+=(_,_)=>Unregister(this);
    }
    private void Paint(object? sender,SKPaintSurfaceEventArgs e)
    {
        var c=e.Surface.Canvas;c.Clear(Selected?new SKColor(50,140,114):new SKColor(38,54,70));
        c.Save();c.ClipRect(SKRect.Create(3,3,e.Info.Width-6,e.Info.Height*.72f));var scale=Math.Min((e.Info.Width-6)/280f,(e.Info.Height*.72f)/140f);c.Translate((e.Info.Width-280*scale)/2,3);c.Scale(scale);
        _scene.Draw(c,[_region],_time%2.25);c.Restore();
        using var p=new SKPaint{Color=SKColors.White,IsAntialias=true};
        using var font=new SKFont(SKTypeface.FromFamilyName("Malgun Gothic"),Math.Max(10,e.Info.Height*.16f));
        c.DrawText(ProductInfo.EffectName(Kind),6,e.Info.Height-5,font,p);
        if(ProductInfo.IsNewEffect(Kind)){p.Color=new SKColor(255,255,255);using var badge=new SKPaint{Color=new SKColor(255,95,112),IsAntialias=true};var rect=SKRect.Create(e.Info.Width-39,4,35,17);c.DrawRoundRect(rect,4,4,badge);using var labelFont=new SKFont(SKTypeface.FromFamilyName("Arial",SKFontStyle.Bold),9);c.DrawText("NEW",rect.Left+5,rect.Top+12,labelFont,p);}
    }
    public void Dispose(){Unregister(this);_scene.Dispose();_sample.Dispose();}
}
