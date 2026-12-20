using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LiveCG.Core;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace LiveCG.App;
public sealed class AssetPreview:SKElement,IDisposable
{
    private static readonly SKTypeface BadgeTypeface=SKTypeface.FromFamilyName("Arial",SKFontStyle.Bold);
    private static AssetPreview? HoveredPreview;
    private static DispatcherTimer? SharedPreviewTimer;
    private static (SKBitmap Bitmap,NormalizedRect Bounds)? SharedStage;
    private static (SKBitmap Bitmap,NormalizedRect Bounds) GetSharedStage()
    {
        if(SharedStage is { } cached)return cached;
        var stage=EffectSample.Stage(null,320,180);
        stage.Bitmap.SetImmutable();
        SharedStage=stage;
        return stage;
    }
    private void StartPreview()
    {
        if(Asset is null||!IsVisible||ReferenceEquals(HoveredPreview,this))return;
        HoveredPreview?.StopPreview();
        HoveredPreview=this;
        _startedAt=Stopwatch.GetTimestamp();
        if(SharedPreviewTimer is null)
        {
            SharedPreviewTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
            SharedPreviewTimer.Tick+=(_,_)=>HoveredPreview?.InvalidateVisual();
        }
        SharedPreviewTimer.Start();
        InvalidateVisual();
    }
    private void StopPreview()
    {
        if(!ReferenceEquals(HoveredPreview,this))return;
        HoveredPreview=null;
        SharedPreviewTimer?.Stop();
        InvalidateVisual();
    }
    public static readonly DependencyProperty AssetProperty=DependencyProperty.Register(nameof(Asset),typeof(EffectAsset),typeof(AssetPreview),new PropertyMetadata(null,(d,_)=>((AssetPreview)d).ResetAsset()));
    public EffectAsset? Asset { get=>(EffectAsset?)GetValue(AssetProperty);set=>SetValue(AssetProperty,value); }
    private EffectScene? _scene;
    private EffectRegion[]? _regions;
    private FrameworkElement? _hostRow;
    private long _startedAt;
    private double _duration;
    private string _durationLabel="";
    public AssetPreview()
    {
        Cursor=Cursors.Hand;
        PaintSurface+=Paint;
        Loaded+=(_,_)=>
        {
            if(_hostRow is not null)return;
            _hostRow=FindHostRow()??this;
            _hostRow.MouseEnter+=HostMouseEnter;
            _hostRow.MouseLeave+=HostMouseLeave;
            UpdateHover();
        };
        Unloaded+=(_,_)=>Dispose();
        IsVisibleChanged+=(_,_)=>UpdateHover();
    }
    private void HostMouseEnter(object sender,MouseEventArgs e)=>StartPreview();
    private void HostMouseLeave(object sender,MouseEventArgs e)=>StopPreview();
    private void UpdateHover()
    {
        if(IsVisible&&Asset is not null&&_hostRow?.IsMouseOver==true)StartPreview();else StopPreview();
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
    private void ResetAsset()
    {
        StopPreview();
        _scene?.Dispose();_scene=null;_regions=null;
        _duration=Asset?.Duration??0;
        _durationLabel=$"{_duration:0.#}s";
        UpdateHover();InvalidateVisual();
    }
    private void EnsureScene()
    {
        if(_scene is not null||Asset is null)return;
        var stage=GetSharedStage();
        _scene=new(stage.Bitmap);
        var travel=Asset.Clips.Any(c=>c.Route is not null);
        _regions=[new()
        {
            Bounds=travel?new(.08,.08,.84,.84):stage.Bounds,
            OverlayOnly=travel,
            Background=travel?BackgroundMode.KeepOriginal:BackgroundMode.Transparent,
            Clips=Asset.Clips.Select(c=>c.Copy(false)).ToList()
        }];
    }
    private void Paint(object? sender,SKPaintSurfaceEventArgs e)
    {
        var c=e.Surface.Canvas;
        var hovered=ReferenceEquals(HoveredPreview,this);
        c.Clear(hovered?new SKColor(29,52,66):new SKColor(22,36,49));
        EnsureScene();
        if(_scene is null||_regions is null)return;
        var time=hovered?Stopwatch.GetElapsedTime(_startedAt).TotalSeconds%Math.Max(.25,_duration+.45):Math.Max(.08,_duration*.42);
        c.Save();
        var scale=Math.Min(e.Info.Width/(float)_scene.Width,e.Info.Height/(float)_scene.Height);
        c.Translate((e.Info.Width-_scene.Width*scale)/2f,(e.Info.Height-_scene.Height*scale)/2f);
        c.Scale(scale);
        _scene.Draw(c,_regions,Math.Min(time,_duration));
        c.Restore();
        using var badgePaint=new SKPaint{IsAntialias=true,Color=new SKColor(10,18,26,185)};
        using var font=new SKFont(BadgeTypeface,Math.Clamp(e.Info.Height*.16f,8.5f,11f));
        var tw=font.MeasureText(_durationLabel);
        var pill=SKRect.Create(e.Info.Width-tw-9,e.Info.Height-15,tw+7,13);
        c.DrawRoundRect(pill,3,3,badgePaint);
        badgePaint.Color=hovered?new SKColor(109,255,208):new SKColor(190,212,226);
        c.DrawText(_durationLabel,pill.Left+3.5f,pill.Bottom-3f,font,badgePaint);
    }
    public void Dispose()
    {
        StopPreview();
        if(_hostRow is not null)
        {
            _hostRow.MouseEnter-=HostMouseEnter;
            _hostRow.MouseLeave-=HostMouseLeave;
            _hostRow=null;
        }
        _scene?.Dispose();_scene=null;_regions=null;
    }
}
public sealed class EffectThumbnail : SKElement, IDisposable
{
    private static readonly SKTypeface LabelTypeface=SKTypeface.FromFamilyName("Malgun Gothic");
    private static readonly SKTypeface AccentTypeface=SKTypeface.FromFamilyName("Arial",SKFontStyle.Bold);
    private static readonly List<EffectThumbnail> ActiveThumbnails=[];
    private static DispatcherTimer? SharedTimer;
    private static void Register(EffectThumbnail thumbnail)
    {
        if(!ActiveThumbnails.Contains(thumbnail))ActiveThumbnails.Add(thumbnail);
        if(SharedTimer is null)
        {
            SharedTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(65)};
            SharedTimer.Tick+=(_,_)=>
            {
                foreach(var item in ActiveThumbnails)
                {
                    if(!item.IsVisible||(!item.IsMouseOver&&!item.Selected))continue;
                    item._time+=.065;
                    item.InvalidateVisual();
                }
            };
        }
        if(!SharedTimer.IsEnabled)SharedTimer.Start();
    }
    private static void Unregister(EffectThumbnail thumbnail)
    {
        ActiveThumbnails.Remove(thumbnail);
        if(ActiveThumbnails.Count==0)SharedTimer?.Stop();
    }
    private readonly SKBitmap _sample;
    private readonly EffectScene _scene;
    private readonly EffectRegion _region;
    private double _time = .55;
    public EffectKind Kind { get; }
    public bool Selected { get; set; }
    public EffectThumbnail(EffectKind kind)
    {
        Kind=kind;Height=56;Margin=new Thickness(2);Cursor=System.Windows.Input.Cursors.Hand;
        _sample=new SKBitmap(280,140);
        using(var c=new SKCanvas(_sample))
        {
            c.Clear(new SKColor(30,44,60));
            using var p=new SKPaint{IsAntialias=true,Color=new SKColor(111,28,45)};c.DrawRoundRect(SKRect.Create(35,28,210,84),10,10,p);
            using var font=new SKFont(AccentTypeface,38);p.Color=SKColors.White;c.DrawText("87,070",74,82,font,p);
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
        c.Save();c.ClipRect(SKRect.Create(2,2,e.Info.Width-4,e.Info.Height*.68f));var scale=Math.Min((e.Info.Width-4)/280f,(e.Info.Height*.68f)/140f);c.Translate((e.Info.Width-280*scale)/2,2);c.Scale(scale);
        _scene.Draw(c,[_region],_time%2.25);c.Restore();
        using var p=new SKPaint{Color=SKColors.White,IsAntialias=true};
        using var font=new SKFont(LabelTypeface,Math.Clamp(e.Info.Height*.17f,9.5f,11.5f));
        c.DrawText(ProductInfo.EffectName(Kind),5,e.Info.Height-4,font,p);
        if(ProductInfo.IsNewEffect(Kind)){p.Color=new SKColor(255,255,255);using var badge=new SKPaint{Color=new SKColor(255,95,112),IsAntialias=true};var rect=SKRect.Create(e.Info.Width-33,3,30,14);c.DrawRoundRect(rect,3,3,badge);using var labelFont=new SKFont(AccentTypeface,8);c.DrawText("NEW",rect.Left+4,rect.Top+10,labelFont,p);}
    }
    public void Dispose(){Unregister(this);_scene.Dispose();_sample.Dispose();}
}
