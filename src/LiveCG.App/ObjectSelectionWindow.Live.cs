using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using LiveCG.Core;
using SkiaSharp;
namespace LiveCG.App;
public sealed partial class ObjectSelectionWindow
{
    private sealed record SeparationState(int Target,int Mode,double Tolerance,double Feather,double Shrink,bool Shadow,bool Interior,bool Clean,SKColor Background,string Ink,TextSeparationSettings Text,bool Fit,BackgroundRepairSettings Repair);
    private readonly CheckBox _live=new(){Content="실시간 미리보기",IsChecked=true};
    public ComboBox TextMethod { get; }=new();public Slider RangeTolerance { get; }=new(){Minimum=0,Maximum=150};public Slider InkTolerance { get; }=new(){Minimum=0,Maximum=150};
    private readonly ListBox _backgroundList=new(){Height=65};private List<string> _backgroundColors=[];private bool _pickingAdditional;
    private readonly DispatcherTimer _previewDelay=new(){Interval=TimeSpan.FromMilliseconds(150)};
    private bool _liveSync,_liveClosed,_dragOptions,_computing;private int _generation;private MaskState? _pendingBefore,_accepted;private short[] _manualPatch=[];private CancellationTokenSource? _calculation;private Button? _undoButton,_redoButton;private string _pendingAction="분리 설정";
    private ComboBox? _repairOptions;
    public TextSeparationSettings SelectedTextSettings=>new(){RangeMode=TextMethod.SelectedIndex==1,BackgroundColors=[.._backgroundColors],ColorTolerance=RangeTolerance.Value,InkTolerance=InkTolerance.Value};
    public bool PreviewPending=>_pendingBefore is not null||_computing;
    private string _maskSettingsKey="";
    private string SettingsKey(){var s=CaptureSettings();return FormattableString.Invariant($"{s.Target}|{s.Mode}|{s.Tolerance}|{s.Feather}|{s.Shrink}|{s.Shadow}|{s.Interior}|{s.Clean}|{s.Background}|{s.Ink}|{s.Text.RangeMode}|{s.Text.ColorTolerance}|{s.Text.InkTolerance}|{s.Fit}|")+string.Join(';',s.Text.BackgroundColors);}
    private SeparationState CaptureSettings()=>new(TargetBox.SelectedIndex,_mode.SelectedIndex,_tolerance.Value,_feather.Value,_shrink.Value,_shadow.IsChecked==true,_interior.IsChecked==true,_edgeClean.IsChecked==true,_background,_inkColor,SelectedTextSettings,FitBoundsCheck.IsChecked==true,Canvas.RepairSettings);
    private void RestoreSettings(SeparationState state)
    {
        _liveSync=true;TargetBox.SelectedIndex=state.Target;_mode.SelectedIndex=state.Mode;_tolerance.Value=state.Tolerance;_feather.Value=state.Feather;_shrink.Value=state.Shrink;_shadow.IsChecked=state.Shadow;_interior.IsChecked=state.Interior;_edgeClean.IsChecked=state.Clean;_background=state.Background;_inkColor=state.Ink;TextMethod.SelectedIndex=state.Text.RangeMode?1:0;RangeTolerance.Value=state.Text.ColorTolerance;InkTolerance.Value=state.Text.InkTolerance;_backgroundColors=[..state.Text.BackgroundColors];ShowBackgrounds();FitBoundsCheck.IsChecked=state.Fit;Canvas.ComparisonBackground=_background;Canvas.RepairSettings=state.Repair;
        if(_repairOptions is not null)_repairOptions.SelectedIndex=RepairIndex(state.Repair.Mode);
        _liveSync=false;
    }
    private static int RepairIndex(BackgroundRepairMode mode)=>mode switch{BackgroundRepairMode.Nearby=>1,BackgroundRepairMode.Solid=>2,_=>0};
    private void AddRepairOptions(Panel panel)
    {
        panel.Children.Add(new TextBlock{Text="배경 고정·내용만 · 배경 복원",Margin=new Thickness(4)});
        _repairOptions=new ComboBox{ItemsSource=new[]{"자동 · 단색/그라데이션","주변 색 이어 붙이기 · 사진/무늬","지정한 단색"},SelectedIndex=RepairIndex(Canvas.RepairSettings.Mode)};
        panel.Children.Add(_repairOptions);
        void Change(BackgroundRepairSettings settings)
        {
            if(_liveSync||settings==Canvas.RepairSettings)return;
            Record(Snapshot(),"배경 복원");Canvas.RepairSettings=settings;_accepted=Snapshot();_view.SelectedIndex=5;Canvas.Changed();
        }
        _repairOptions.SelectionChanged+=(_,_)=>Change(Canvas.RepairSettings with{Mode=_repairOptions.SelectedIndex switch{1=>BackgroundRepairMode.Nearby,2=>BackgroundRepairMode.Solid,_=>BackgroundRepairMode.Automatic}});
        var pick=new Button{Content="그라데이션 배경 두 지점 찍기"};
        var clear=new Button{Content="배경 표본 초기화"};
        panel.Children.Add(pick);panel.Children.Add(clear);
        RegionPoint? first=null;
        pick.Click+=(_,_)=>{first=null;Canvas.PickColor=false;Canvas.PaintColorSample=false;Canvas.HolePickMode=false;Canvas.PickRepairPoint=true;_info.Text="그라데이션의 첫 배경 지점을 클릭하세요.";Canvas.Focus();};
        clear.Click+=(_,_)=>Change(Canvas.RepairSettings with{First=null,Last=null});
        Canvas.RepairPointPicked+=point=>
        {
            if(first is null){first=point;Canvas.PickRepairPoint=true;_info.Text="그라데이션의 반대편 배경 지점을 클릭하세요.";return;}
            _liveSync=true;_repairOptions.SelectedIndex=0;_liveSync=false;
            Change(new(){Mode=BackgroundRepairMode.Automatic,First=first,Last=point});first=null;
        };
    }
    private void ShowBackgrounds(){_backgroundList.ItemsSource=null;_backgroundList.ItemsSource=_backgroundColors;}
    private void InitializeLivePreview(StackPanel settings,StackPanel manual,Panel actions,EffectRegion region)
    {
        _liveSync=true;_manualPatch=Enumerable.Repeat((short)-1,_crop.Width*_crop.Height).ToArray();settings.Children.Insert(0,_live);
        if(RegionRaster.ActiveCutout(region) is { } saved)
        {
            if(saved.ManualPng.Length>0){using var manualOriginal=SKBitmap.Decode(Convert.FromBase64String(saved.ManualPng));using var manualImage=new SKBitmap(_crop.Width,_crop.Height);using(var c=new SKCanvas(manualImage)){c.Clear(SKColors.Transparent);using var image=SKImage.FromBitmap(manualOriginal);c.DrawImage(image,SKRect.Create(_crop.Width,_crop.Height));}for(var y=0;y<_crop.Height;y++)for(var x=0;x<_crop.Width;x++){var c=manualImage.GetPixel(x,y);if(c.Alpha>0)_manualPatch[y*_crop.Width+x]=c.Red;}}
            else
            {
                MaskBuffer baseline;if(region.SeparationTarget==SeparationTarget.Text){using var text=TextSeparation.Extract(_crop,_background,SKColor.TryParse(_inkColor,out var ink)?ink:null,region.TextSettings);baseline=text.Mask;}else baseline=ObjectExtractor.Extract(_crop,RegionSeparation.Options(region,_background));
                Restrict(baseline);for(var i=0;i<_manualPatch.Length;i++)if(baseline.Alpha[i]!=Canvas.Buffer.Alpha[i])_manualPatch[i]=Canvas.Buffer.Alpha[i];
            }
        }
        TextMethod.Items.Add("단색 배경");TextMethod.Items.Add("색상 범위 · 무늬 배경");TextMethod.SelectedIndex=region.TextSettings.RangeMode?1:0;RangeTolerance.Value=region.TextSettings.ColorTolerance;InkTolerance.Value=region.TextSettings.InkTolerance;_backgroundColors=[..region.TextSettings.BackgroundColors];ShowBackgrounds();
        var colorOptions=new StackPanel{Margin=new Thickness(0,4,0,4)};
        settings.Children.Insert(settings.Children.IndexOf(_objectOptions),colorOptions);
        colorOptions.Children.Add(new TextBlock{Text="분리 방식"});colorOptions.Children.Add(TextMethod);
        var rangeOptions=new StackPanel();colorOptions.Children.Add(rangeOptions);
        rangeOptions.Children.Add(new TextBlock{Text="배경 색상 범위"});rangeOptions.Children.Add(RangeTolerance);rangeOptions.Children.Add(_backgroundList);
        var inkLabel=new TextBlock{Text="남길 글자색 범위"};_textOptions.Children.Add(inkLabel);_textOptions.Children.Add(InkTolerance);
        void Button(Panel host,string title,Action action){var b=new Button{Content=title};b.Click+=(_,_)=>action();host.Children.Add(b);}
        var numericPreset=new Button{Content="숫자·가격 우선 · 획 보존"};numericPreset.Click+=(_,_)=>ApplyNumericPreset();_textOptions.Children.Insert(0,numericPreset);
        _textOptions.Children.Insert(1,new TextBlock{Text="가격·할인율 권장: 보호색을 자동 추정하고 옅은 획도 남깁니다. 여러 바탕색은 배경색 추가로 지정하세요.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,5,3,5)});
        Button(rangeOptions,"배경색 추가 · 스포이드",()=>{_pickingAdditional=true;_pickingInk=false;Canvas.PaintColorSample=false;Canvas.PickRepairPoint=false;Canvas.PickColor=true;Canvas.HolePickMode=false;});
        Button(rangeOptions,"배경색 추가 · 브러시로 긋기",()=>{_pickingAdditional=false;Canvas.PickColor=false;Canvas.PickRepairPoint=false;Canvas.HolePickMode=false;Canvas.PaintColorSample=true;_info.Text="배경 위만 짧게 칠하면 색을 모읍니다.";Canvas.Focus();});
        Button(rangeOptions,"선택 배경색 삭제",()=>{if(_backgroundList.SelectedItem is string color){_backgroundColors.Remove(color);ShowBackgrounds();QueuePreview("배경색 삭제");}});
        Button(manual,"수동 보정만 초기화",()=>{Record(Snapshot());Array.Fill(_manualPatch,(short)-1);_accepted=Snapshot();QueuePreview();});
        _undoButton=actions.Children.OfType<Button>().FirstOrDefault(b=>Equals(b.Content,"되돌리기"));_redoButton=actions.Children.OfType<Button>().FirstOrDefault(b=>Equals(b.Content,"다시 실행"));
        foreach(var slider in new[]{_tolerance,_feather,_shrink,RangeTolerance,InkTolerance})
        {
            slider.ValueChanged+=(_,_)=>QueuePreview(slider==_tolerance?"배경 허용오차":slider==RangeTolerance?"배경 색상 범위":slider==InkTolerance?"글자 보호 범위":slider==_feather?"오브젝트 부드러움":"오브젝트 윤곽");slider.AddHandler(Thumb.DragStartedEvent,new DragStartedEventHandler((_,_)=>{if(_liveSync)return;_dragOptions=true;_pendingBefore??=_accepted??Snapshot();}));slider.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((_,_)=>{_dragOptions=false;_previewDelay.Stop();_ = StartPreviewAsync();}));
        }
        foreach(var combo in new[]{TargetBox,_mode,TextMethod})combo.SelectionChanged+=(_,_)=>QueuePreview();foreach(var flag in new[]{_shadow,_interior,_edgeClean,FitBoundsCheck}){flag.Checked+=(_,_)=>QueuePreview();flag.Unchecked+=(_,_)=>QueuePreview();}
        _live.Checked+=(_,_)=>QueuePreview();
        _live.Unchecked+=(_,_)=>{_generation++;_previewDelay.Stop();_calculation?.Cancel();};
        _previewDelay.Tick+=async(_,_)=>{_previewDelay.Stop();await StartPreviewAsync();};
        void AddColors(IEnumerable<SKColor> colors)
        {
            var count=_backgroundColors.Count;
            foreach(var color in colors)
            {
                var key=ColorPickerWindow.Hex(color);
                if(_backgroundColors.Count>=8)break;
                if(color.Alpha>0&&!_backgroundColors.Contains(key))_backgroundColors.Add(key);
            }
            if(_backgroundColors.Count!=count){ShowBackgrounds();QueuePreview("배경색 표본 추가");}
        }
        Canvas.ColorPicked+=color=>{if(_pickingAdditional){_pickingAdditional=false;AddColors([color]);}else QueuePreview();};
        Canvas.ColorStroke+=colors=>AddColors(Enumerable.Range(0,Math.Min(8,colors.Count))
            .Select(i=>colors[i*(colors.Count-1)/Math.Max(1,Math.Min(8,colors.Count)-1)]));
        Canvas.StrokeStarted+=()=>{_generation++;_calculation?.Cancel();_previewDelay.Stop();};
        Canvas.StrokeEnded+=()=>{if(_undo.Count>0)CaptureManual(_undo[^1].Mask);_accepted=Snapshot();if(_pendingBefore is not null)QueuePreview();};
        PreviewKeyDown+=(_,e)=>{if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.Y&&!MainWindow.IsTextEditing(Keyboard.FocusedElement as DependencyObject)){Redo();e.Handled=true;}};
        void RangeControls()
        {
            var range=TextMethod.SelectedIndex==1;
            rangeOptions.Visibility=inkLabel.Visibility=InkTolerance.Visibility=range?Visibility.Visible:Visibility.Collapsed;
            _tolerance.Visibility=_objectOptions.Children.OfType<TextBlock>().First().Visibility=range?Visibility.Collapsed:Visibility.Visible;
        }
        TextMethod.SelectionChanged+=(_,_)=>RangeControls();
        RangeControls();_view.SelectedIndex=2;Canvas.ViewMode=2;Canvas.Changed();_liveSync=false;_maskSettingsKey=SettingsKey();_accepted=Snapshot();UpdateUndoButtons();
    }
    public void ApplyNumericPreset()
    {
        _liveSync=true;TargetBox.SelectedIndex=1;TextMethod.SelectedIndex=1;_inkColor="";RangeTolerance.Value=24;InkTolerance.Value=36;_liveSync=false;QueuePreview("숫자·가격 우선 · 획 보존");
    }
    private void CaptureManual(MaskBuffer before){for(var i=0;i<_manualPatch.Length;i++)if(Canvas.Buffer.Alpha[i]!=before.Alpha[i])_manualPatch[i]=Canvas.Buffer.Alpha[i];}
    private void ApplyManual(MaskBuffer next){for(var i=0;i<Math.Min(_manualPatch.Length,next.Alpha.Length);i++)if(_manualPatch[i]>=0)next.Alpha[i]=(byte)_manualPatch[i];}
    private string EncodeManual(int left,int top,int width,int height)
    {
        using var image=new SKBitmap(width,height);image.Erase(SKColors.Transparent);for(var y=0;y<height;y++)for(var x=0;x<width;x++){var px=x+left;var py=y+top;if(px<0||py<0||px>=_crop.Width||py>=_crop.Height)continue;var value=_manualPatch[py*_crop.Width+px];if(value>=0)image.SetPixel(x,y,new SKColor((byte)value,(byte)value,(byte)value,255));}return ObjectExtractor.EncodeBitmap(image);
    }
    private void UpdateUndoButtons(){if(_undoButton is not null){_undoButton.IsEnabled=_undo.Count>0||_pendingBefore is not null;_undoButton.Content=_pendingBefore is not null?"되돌리기 · "+_pendingAction:_undo.Count>0?"되돌리기 · "+_undo[^1].Action:"되돌리기";}if(_redoButton is not null){_redoButton.IsEnabled=_redo.Count>0;_redoButton.Content=_redo.Count>0?"다시 실행 · "+_redo[^1].Action:"다시 실행";}}
    public void QueuePreview(string action="분리 설정")
    {
        if(_liveSync||_liveClosed||_manualPatch.Length==0)return;_pendingBefore??=_accepted??Snapshot();_pendingAction=action;_redo.Clear();UpdateUndoButtons();_generation++;_calculation?.Cancel();if(_live.IsChecked!=true){_info.Text="미리보기 대기 · 분리 다시 계산을 누르세요.";return;}_previewDelay.Stop();_previewDelay.Start();
    }
    public async Task FlushPreviewAsync()
    {
        _previewDelay.Stop();_dragOptions=false;
        while(_computing&&!_liveClosed)await Task.Delay(20);
        _previewDelay.Stop();
        if(_pendingBefore is null&&_maskSettingsKey!=SettingsKey())_pendingBefore=_accepted??Snapshot();
        if(_pendingBefore is not null&&!_liveClosed)await StartPreviewAsync();
    }

    private static (MaskBuffer Mask,string Foreground) Calculate(SKBitmap crop,SeparationState settings,bool draft,CancellationToken cancellation)
    {
        if(settings.Target==1)
        {
            using var result=TextSeparation.Extract(crop,settings.Background,SKColor.TryParse(settings.Ink,out var ink)?ink:null,settings.Text,cancellation);
            cancellation.ThrowIfCancellationRequested();
            return (result.Mask,draft?"":ObjectExtractor.EncodeBitmap(result.Foreground));
        }
        var range=settings.Text.RangeMode&&settings.Mode!=(int)ExtractionMode.Transparency;
        var mask=ObjectExtractor.Extract(crop,new()
        {
            Mode=range?ExtractionMode.BackgroundColor:(ExtractionMode)settings.Mode,Background=settings.Background,
            Tolerance=range?settings.Text.ColorTolerance:settings.Tolerance,Feather=(int)settings.Feather,
            IncludeShadow=settings.Shadow,PreserveInterior=settings.Interior,RangeMode=range,BackgroundColors=settings.Text.BackgroundColors
        },cancellation);
        cancellation.ThrowIfCancellationRequested();
        mask=mask.Morph((int)settings.Shrink,false);
        if(settings.Clean&&!draft)return ObjectExtractor.CleanEdges(crop,mask,settings.Background);
        return (mask,"");
    }

    private async Task StartPreviewAsync()
    {
        if(_computing||_liveClosed||_pendingBefore is null)return;
        _computing=true;var generation=_generation;var settings=CaptureSettings();var draft=_dragOptions;
        using var cancellation=new CancellationTokenSource();_calculation=cancellation;
        using var crop=_crop.Copy();var patch=(short[])_manualPatch.Clone();_info.Text="미리보기 계산 중…";
        try
        {
            var result=await Task.Run(()=>
            {
                var ratio=draft?Math.Min(1,Math.Sqrt(420_000d/((long)crop.Width*crop.Height))):1;
                using var small=ratio<1?new SKBitmap(Math.Max(1,(int)(crop.Width*ratio)),Math.Max(1,(int)(crop.Height*ratio))):null;
                if(small is not null)
                {
                    using var canvas=new SKCanvas(small);using var image=SKImage.FromBitmap(crop);
                    canvas.DrawImage(image,SKRect.Create(small.Width,small.Height),new SKSamplingOptions(SKFilterMode.Linear));
                }
                var (output,foreground)=Calculate(small??crop,settings,draft,cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                var mask=small is null?output:output.Resize(crop.Width,crop.Height);
                Restrict(mask);
                for(var i=0;i<patch.Length;i++)if(patch[i]>=0)mask.Alpha[i]=(byte)patch[i];
                return (mask,foreground);
            },cancellation.Token);
            if(_liveClosed||generation!=_generation)return;
            Canvas.Buffer=result.mask;_foregroundPng=result.foreground;Canvas.ComparisonBackground=settings.Background;Canvas.SetForeground(result.foreground);
            if(!draft)
            {
                _erase=result.mask.Morph(1,true);_maskSettingsKey=SettingsKey();
                Record(_pendingBefore,_pendingAction);_pendingBefore=null;_accepted=Snapshot();UpdateUndoButtons();
            }
            _info.Text=draft?"빠른 미리보기 · 놓으면 원본 해상도로 계산":"원본 해상도 적용 · 수동 보정 유지";
        }
        catch(OperationCanceledException) when(cancellation.IsCancellationRequested){}
        catch(Exception ex){if(!_liveClosed)_info.Text=ex.Message;}
        finally
        {
            _computing=false;_calculation=null;
            if(!_liveClosed&&_pendingBefore is not null&&(generation!=_generation||draft&&!_dragOptions)&&_live.IsChecked==true)
            {_previewDelay.Stop();_previewDelay.Start();}
        }
    }
    private void CancelLivePreview(){_generation++;_calculation?.Cancel();_previewDelay.Stop();_pendingBefore=null;}
    private void CloseLivePreview(){_liveClosed=true;CancelLivePreview();}
}
