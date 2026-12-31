using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LiveCG.Core;
using Microsoft.Win32;
using SkiaSharp;

namespace LiveCG.App;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ImageJob> _jobs=[];
    private readonly List<EffectThumbnail> _thumbnails=[];
    private readonly DispatcherTimer _clock=new(){Interval=TimeSpan.FromMilliseconds(33)};
    private readonly Stopwatch _playClock=new();
    private VideoOptions _video=new();
    private EffectOptions _defaultEffect=new();
    private double _defaultClipDuration=1,_time,_playStart;
    private ImageJob? _current;
    private EffectRegion? _region;
    private EffectClip? _clip;
    private CancellationTokenSource? _workCts;
    private bool _loading=true,_busy,_dirty,_playing;
    private int _selectionEpoch;
    private string? _projectPath;
    public MainWindow()
    {
        InitializeComponent();Title=$"{ProductInfo.DisplayName} · {ProductInfo.Credit}";CreditText.Text=ProductInfo.Credit;FileList.ItemsSource=_jobs;
        ContentRendered += CheckForUpdateOnStartup;
        var area=SystemParameters.WorkArea;MinWidth=Math.Min(MinWidth,area.Width*.9);MinHeight=Math.Min(MinHeight,area.Height*.9);
        Width=Math.Min(Width,area.Width*.95);Height=Math.Min(Height,area.Height*.95);
        Choices(FpsBox,[VideoOptions.DefaultFps.ToString(),"24","60"]);foreach(var quality in Qualities)QualityBox.Items.Add(quality);
        Choices(ShapeBox,["사각형","원 / 타원","둥근 사각형","자유손","포인트 펜"]);Choices(ExportScopeBox,["전체 파일","선택 파일","현재 파일"]);ExportScopeBox.SelectedIndex=0;
        Choices(LoopPeriodBox,["0.25","0.5","1","1.5","2","3","5"]);
        Choices(EndHoldBox,["0","0.5","1","2","3"]);Choices(ClipDurationBox,["0.5","0.8","1","1.5","2","3","5"]);
        Choices(EffectSpeedBox,["0.25","0.5","1","1.5","2","4"]);Choices(StrengthBox,ProductInfo.Strengths.Select(ProductInfo.StrengthName).ToArray());
        Choices(QuickSpeedBox,["0.25","0.5","1","1.5","2","4"]);Choices(QuickStrengthBox,ProductInfo.Strengths.Select(ProductInfo.StrengthName).ToArray());
        Choices(BackgroundBox,["테두리색 추정","투명","직접 색상","원본 유지"]);
        foreach(var kind in ProductInfo.SelectableEffects.Where(k=>k!=EffectKind.UserMotion))
        {
            var thumbnail=new EffectThumbnail(kind);thumbnail.MouseLeftButtonDown+=(_,_)=>SelectEffectThumbnail(kind);
            thumbnail.ContextMenu=CreateFavoriteMenu(new(ProductInfo.EffectName(kind),Kind:kind));
            _thumbnails.Add(thumbnail);(ProductInfo.IsNewEffect(kind)?NewEffectsGrid:EffectsGrid).Children.Add(thumbnail);
        }
        Preview.RegionSelected+=region=>SelectRegion(region);
        Preview.RegionEdited+=()=>{MarkEdited();RefreshRegionList();RefreshTimeline();UpdateSelectionLabel();};
        Preview.GestureStarted+=BeginGesture;Preview.GestureEnded+=EndGesture;
        Preview.ViewChanged+=UpdateViewLabel;Preview.Message+=Notify;
        Preview.DeleteRequested+=()=>DeleteRegion(this,new RoutedEventArgs());
        TimelineEditor.SelectionChanged+=(region,clip)=>{Preview.CancelGesture();StopPlayback();SelectRegion(region,clip,false);};
        TimelineEditor.Seeked+=time=>{StopPlayback();Seek(time,true);};
        TimelineEditor.Edited+=()=>{MarkEdited();RefreshTimeline();LoadClipFields();LoadMaskFields();};
        TimelineEditor.GestureStarted+=BeginGesture;TimelineEditor.GestureEnded+=EndGesture;AddTimelineMenu();
        TimelineEditor.DeleteRequested+=()=>DeleteClip(this,new RoutedEventArgs());TimelineEditor.Message+=Notify;
        TimelineEditor.MoveLayerRequested+=MoveLayer;TimelineEditor.ToggleLayerRequested+=ToggleLayer;
        _clock.Tick+=(_,_)=>TickPlayback();
        InitializePlayback();InitializeGroups();InitializeMouseProperties();InitializeSoftness();InitializeLayerPanel();LoadUserDefaults();_loading=false;ShowVideo();ShowEditorOptions();SelectRegion(null);TimelineEditor.SetJob(null,_video);ResetHistory();InitializeWorkspace();_clock.Start();
        Loaded+=async(_,_)=>{StartRecovery();var paths=Environment.GetCommandLineArgs().Skip(1).Where(SourceImage.Supported).ToArray();if(paths.Length>0)await ImportAsync(paths);};
    }
    private VideoOptions ResolvedVideo=>_current is null?TimelineRules.Resolve([], _video):TimelineRules.Resolve(_current,_video);
    private static void Choices(ComboBox box,string[] values){foreach(var value in values)box.Items.Add(value);}
    private static string F(double value)=>value.ToString("0.###",CultureInfo.InvariantCulture);
    private static double Number(string text,string label)
    {if(double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)&&double.IsFinite(value))return value;throw new InvalidDataException(label+"에 올바른 숫자를 입력하세요.");}
    private void Notify(string text)=>StatusText.Text=text;
    private void MarkEdited(bool allFiles=false,EditorState? snapshot=null)
    {
        _dirty=true;Preview.ModelChanged();
        foreach(var job in allFiles?_jobs:_current is null?Enumerable.Empty<ImageJob>():new[]{_current})
        {job.Progress=0;job.Status=!File.Exists(job.SourcePath)?"원본 다시 연결 필요":job.Regions.Count==0?"영역 지정 대기":$"편집 중 · 영역 {job.Regions.Count}개";job.Detail=string.IsNullOrEmpty(job.OutputPath)?"":"연결된 출력 · "+job.OutputPath;}
        RecordEdit(snapshot);
    }
    private void Error(Exception ex){Notify(ex.Message);MessageBox.Show(this,ex.Message,"SJ-LiveCG · 확인",MessageBoxButton.OK,MessageBoxImage.Warning);}
    private void SetBusy(bool busy){_busy=busy;TimelinePanel.IsEnabled=!busy;FileList.IsEnabled=!busy;ExportButton.IsEnabled=!busy;RetryButton.IsEnabled=!busy;CancelButton.IsEnabled=busy;OutputKindBox.IsEnabled=!busy;OutputFolderBox.IsEnabled=!busy;ExportScopeBox.IsEnabled=!busy;FpsBox.IsEnabled=!busy;QualityBox.IsEnabled=!busy;EndHoldBox.IsEnabled=!busy;if(MouseProperties.TryGetValue("EndHoldBox",out var mouse))mouse.IsEnabled=!busy;SetWorkspaceBusy(busy);RefreshOutputSettings();UpdateHistoryButtons();UpdateJobEffectButtons();UpdateHeaderActionButtons();}
    private void RefreshFiles()=>CountText.Text=$"{_jobs.Count}개 이미지 · 직접 지정 / 파일별 진행 바";
    private List<ImageJob> SelectedJobs()=>FileList.SelectedItems.Cast<ImageJob>().ToList();
    private void QueueEdit(Action action)
    {
        if(_loading)return;var epoch=_selectionEpoch;
        Dispatcher.BeginInvoke(()=>{if(!_loading&&epoch==_selectionEpoch)action();},DispatcherPriority.Background);
    }

    private async void AddFiles(object sender,RoutedEventArgs e)
    {if(_busy)return;var dialog=new OpenFileDialog{Filter=SourceImage.Filter,Multiselect=true};if(dialog.ShowDialog(this)==true)await ImportAsync(dialog.FileNames);}
    private async void AddFolder(object sender,RoutedEventArgs e)
    {if(_busy)return;var dialog=new OpenFolderDialog{Title="이미지 폴더"};if(dialog.ShowDialog(this)==true)try{await ImportAsync(Directory.EnumerateFiles(dialog.FolderName).Where(SourceImage.Supported));}catch(Exception ex){Error(ex);}}
    private void FilesDragOver(object sender,DragEventArgs e){e.Effects=!_busy&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;}
    private async void FilesDropped(object sender,DragEventArgs e)
    {
        if(_busy||!e.Data.GetDataPresent(DataFormats.FileDrop))return;
        try{await ImportAsync(((string[])e.Data.GetData(DataFormats.FileDrop)).SelectMany(p=>Directory.Exists(p)?Directory.EnumerateFiles(p).Where(SourceImage.Supported):[p]));}catch(Exception ex){Error(ex);}
    }
    private async Task ImportAsync(IEnumerable<string> paths)
    {
        if(_busy)return;
        var files=paths.Where(SourceImage.Supported).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(p=>!_jobs.Any(j=>j.SourcePath.Equals(p,StringComparison.OrdinalIgnoreCase))).ToArray();
        if(_jobs.Count+files.Length>1000){Notify("한 작업에 최대 1,000개까지 등록할 수 있습니다.");return;}
        if(files.Length==0){Notify("추가할 새 이미지가 없습니다.");return;}
        SetBusy(true);StopPlayback();_workCts=new();var token=_workCts.Token;var failures=new List<string>();
        try
        {
            foreach(var path in files)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var job=await Task.Run(()=>{using var image=SourceImage.Read(path)??throw new InvalidDataException("이미지를 읽을 수 없습니다.");return new ImageJob{SourcePath=path,Width=image.Width,Height=image.Height,Playback=_defaultPlayback with{}};},token);
                    _jobs.Add(job);_dirty=true;RefreshFiles();ResetHistory();
                }catch(Exception ex)when(ex is not OperationCanceledException){failures.Add(Path.GetFileName(path)+": "+ex.Message);}
            }
            Notify(failures.Count==0?"이미지 등록 완료 · 원하는 곳을 마우스로 드래그해 지정하세요.":string.Join(" / ",failures));
        }
        catch(OperationCanceledException){Notify("등록을 취소했습니다. 이미 추가한 파일은 유지됩니다.");}
        finally
        {
            _workCts.Dispose();_workCts=null;SetBusy(false);
            if(_current is null&&_jobs.Count>0)FileList.SelectedItem=_jobs[0];
            ResetHistory();
        }
    }
    private void FileSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_loading||_busy)return;
        if(FileList.SelectedItems.Count>1&&_current is not null&&FileList.SelectedItems.Contains(_current))return;
        var next=e.AddedItems.Cast<ImageJob>().LastOrDefault()??FileList.SelectedItem as ImageJob;
        if(next is not null&&next!=_current)DisplayJob(next);
    }
    private void DisplayJob(ImageJob? job)
    {
        if(_clip is not null)CommitClip(false);CommitRegion(false);CommitMask(false);ClearMaskSelection();StopPlayback();
        _loading=true;_current=job;_region=null;_clip=null;_time=0;
        StartGuide.Visibility=job is null?Visibility.Visible:Visibility.Collapsed;
        try{Preview.SetJob(job);}catch(Exception ex){Error(ex);}
        Preview.ShowEffects=false;EffectsPreviewCheck.IsChecked=false;RegionList.ItemsSource=job?.Regions;
        TimelineEditor.SetJob(job,_video);_loading=false;SelectRegion(LayerGraph.Rows(job?.Regions??[]).FirstOrDefault()?.Region);RefreshRegionList();
        ImageSizeText.Text=job is null?"":$"{job.Width} × {job.Height}";RefreshTimeline();UpdateViewLabel();
    }
    private void RemoveFiles(object sender,RoutedEventArgs e)
    {
        if(_busy)return;var removed=SelectedJobs();foreach(var job in removed)_jobs.Remove(job);
        if(_current is not null&&removed.Contains(_current)){_region=null;_clip=null;_current=null;DisplayJob(_jobs.FirstOrDefault());}
        _dirty=true;RefreshFiles();
    }
    private void SelectAllFiles(object sender,RoutedEventArgs e){if(!_busy)FileList.SelectAll();}

    private void RefreshRegionList()
    {
        var previous=_loading;_loading=true;
        var multiIds=RegionList.SelectedItems.Cast<EffectRegion>().Select(r=>r.Id).ToHashSet();
        RegionList.Tag=_current?.SourcePath??"";
        var items=LayerGraph.Rows(_current?.Regions??[]).Where(r=>r.Mask is null).Select(r=>r.Region).ToList();
        RegionList.ItemsSource=items;
        if(multiIds.Count>1&&items.Count(r=>multiIds.Contains(r.Id))>1)
        {
            RegionList.SelectedItems.Clear();
            foreach(var r in items.Where(r=>multiIds.Contains(r.Id)))RegionList.SelectedItems.Add(r);
        }
        else RegionList.SelectedItem=_region;
        var selCount=RegionList.SelectedItems.Count;
        LayerCountText.Text=selCount>1?$"선택 {selCount} / {_current?.Regions.Count??0}개":(_current?.Regions.Count??0)+"개";
        _loading=previous;
    }
    private void SelectRegion(EffectRegion? region,EffectClip? clip=null,bool chooseFirst=true,bool preserveMultiSelection=false)
    {
        if(_clip is not null)CommitClip(false);CommitRegion(false);
        CommitMask(false);ClearMaskSelection();
        _region=region;
        _clip=clip??(region?.Clips.Contains(_clip!)==true?_clip:chooseFirst?region?.Clips.OrderBy(c=>c.Start).FirstOrDefault():null);
        _selectionEpoch++;_loading=true;
        if(region is not null&&!RegionList.Items.Contains(region))
            RegionList.ItemsSource=LayerGraph.Rows(_current?.Regions??[]).Where(r=>r.Mask is null).Select(r=>r.Region).ToList();
        if(!preserveMultiSelection)
        {
            RegionList.SelectedItems.Clear();
            if(region is not null&&RegionList.Items.Contains(region))RegionList.SelectedItem=region;
        }
        var selCount=RegionList.SelectedItems.Count;
        LayerCountText.Text=selCount>1?$"선택 {selCount} / {_current?.Regions.Count??0}개":(_current?.Regions.Count??0)+"개";
        RegionNameBox.Text=region?.Name??"";
        RegionLockCheck.IsChecked=region?.Locked??false;BackgroundBox.SelectedIndex=(int)(region?.Background??BackgroundMode.Auto);
        BackgroundColorBox.Text=region?.BackgroundColor??"#FFFFFF";BackgroundColorBox.IsEnabled=region?.Background==BackgroundMode.Solid;
        if(SKColor.TryParse(region?.BackgroundColor??"#FFFFFF",out var swatch))ColorSwatch.Background=new SolidColorBrush(Color.FromArgb(swatch.Alpha,swatch.Red,swatch.Green,swatch.Blue));
        ShapeBox.SelectedIndex=(int)_editor.NewShape;
        Preview.SelectedRegion=region;TimelineEditor.SelectedRegion=region;TimelineEditor.SelectedClip=_clip;
        _loading=false;LoadClipFields();LoadGroupFields();UpdateSelectionLabel();TimelineEditor.InvalidateVisual();Preview.InvalidateVisual();
        if(!_restoring&&!_gestureActive&&_history.Current is { } history)_history.UpdateSelection(history with{File=_current?.SourcePath,Region=_region?.Id,Clip=_clip?.Id,Time=_time,SelectedClips=TimelineEditor.SelectedClipIds.ToArray(),Mask=_selectedMask?.Id});
    }
    private void RegionSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_loading)return;
        Preview.CancelGesture();
        var active=e.AddedItems.Cast<EffectRegion>().LastOrDefault()
            ??(_region is not null&&RegionList.SelectedItems.Contains(_region)?_region:RegionList.SelectedItem as EffectRegion);
        SelectRegion(active,preserveMultiSelection:RegionList.SelectedItems.Count>1);
    }
    private void LoadClipFields()
    {
        var previous=_loading;_loading=true;
        var options=_clip?.Options??_defaultEffect;
        ClipStartBox.Text=F(_clip?.Start??_time);ClipDurationBox.Text=F(_clip?.Duration??_defaultClipDuration);
        StrengthBox.SelectedIndex=ProductInfo.StrengthIndex(options.Strength);EffectSpeedBox.Text=F(options.Speed);ClipEnabledCheck.IsChecked=_clip?.Enabled??true;
        StrengthScaleBox.Text = F((options.StrengthScale ?? 1) * 100);
        ClipLoopCheck.IsChecked=_clip?.Loop??_defaultLoop;LoopPeriodBox.Text=F(_clip?.LoopPeriod??_defaultLoopPeriod);
        EffectLabel.Text=_clip is null?$"{ProductInfo.EffectName(options.Kind)} · ＋버튼으로 클립 추가":$"{ProductInfo.EffectName(options.Kind)} · 선택 클립";
        QuickClipTitle.Text=_clip is null?"빠른 조정 · 클립을 선택하세요":$"{ProductInfo.EffectName(options.Kind)} · {ProductInfo.StrengthName(options.Strength)} · {F(options.Speed)}x · {F(_clip.Duration)}초";
        QuickClipBar.IsEnabled=_clip is not null&&!_busy;
        QuickStrengthBox.SelectedIndex=ProductInfo.StrengthIndex(options.Strength);QuickSpeedBox.Text=F(options.Speed);QuickLoopCheck.IsChecked=_clip?.Loop??_defaultLoop;
        var strengthIndex = ProductInfo.StrengthIndex(options.Strength);
        var durationValue = _clip?.Duration ?? _defaultClipDuration;
        if (QuickStrengthSlider is not null) QuickStrengthSlider.Value = strengthIndex;
        if (ClipStrengthSlider is not null) ClipStrengthSlider.Value = strengthIndex;
        var clampedSpeed = Math.Clamp(options.Speed, 0.25, 4);
        if (QuickSpeedSlider is not null) QuickSpeedSlider.Value = clampedSpeed;
        if (ClipSpeedSlider is not null) ClipSpeedSlider.Value = clampedSpeed;
        var clampedDuration = Math.Clamp(durationValue, 0.2, 10);
        if (QuickDurationSlider is not null) QuickDurationSlider.Value = clampedDuration;
        if (ClipDurationSlider is not null) ClipDurationSlider.Value = clampedDuration;
        var durationLabel = F(durationValue) + "초";
        if (QuickDurationValueText is not null) QuickDurationValueText.Text = durationLabel;
        if (ClipDurationValueText is not null) ClipDurationValueText.Text = durationLabel;
        TravelRouteButton.Visibility=options.Kind==EffectKind.TravelRoute?Visibility.Visible:Visibility.Collapsed;
        DigitCellButton.Visibility=options.Kind is EffectKind.DigitRoll or EffectKind.Bounce?Visibility.Visible:Visibility.Collapsed;
        ShowEffectColor();
        if(options.Kind==EffectKind.DigitRoll&&_region is not null){var count=Preview.DigitCount(_region);EffectLabel.Text+=count>0?$" · 숫자 {count}칸":" · 숫자 칸을 못 찾았습니다. 아래 숫자 칸 편집을 사용하세요.";}
        LoadSoftnessFields();
        RefreshEffectThumbnails();
        _loading=previous;
    }
    private void RefreshEffectThumbnails()
    {
        var kind = _clip?.Options.Kind ?? _defaultEffect.Kind;
        var presetSelected = BundledPresets?.SelectedItem is EffectAsset;
        foreach (var thumbnail in _thumbnails)
        {
            var selected = thumbnail.Kind == kind && !(presetSelected && ProductInfo.IsNewEffect(thumbnail.Kind));
            if(thumbnail.Selected==selected)continue;
            thumbnail.Selected=selected;
            thumbnail.InvalidateVisual();
        }
    }
    private void UpdateSelectionLabel()
    {
        SelectedRegionText.Text=_region?.Name??"영역 선택";var index=_region is null?-1:_current?.Regions.IndexOf(_region)??-1;
        var selCount=RegionList.SelectedItems.Count;
        LayerCountText.Text=selCount>1?$"선택 {selCount} / {_current?.Regions.Count??0}개":(_current?.Regions.Count??0)+"개";
        var multiLayers=selCount>1?$" · {selCount}개 레이어 선택됨":"";
        UpdateLayerActions();
        SelectedRegionText.ToolTip=index<0?"선택 영역 없음 · 직접 지정 후 효과를 추가하세요":$"✓ {index+1:00}  {_region!.Name} 선택됨 · {_region.Clips.Count}개 효과{(_region.Locked?" · 위치 잠금":"")}{multiLayers}{(TimelineEditor.SelectedClipIds.Count>1?$" · {TimelineEditor.SelectedClipIds.Count}개 클립 선택":"")}";
    }
    private bool CommitRegion(bool report)
    {
        if(_loading||_region is null)return true;
        try
        {
            _region.Name=string.IsNullOrWhiteSpace(RegionNameBox.Text)?"영역":RegionNameBox.Text.Trim();
            _region.Locked=RegionLockCheck.IsChecked==true;
            if(BackgroundBox.SelectedIndex>=0)_region.Background=(BackgroundMode)BackgroundBox.SelectedIndex;
            if(_region.Background==BackgroundMode.Solid)
            {if(!SKColor.TryParse(BackgroundColorBox.Text.Trim(),out _))throw new InvalidDataException("배경색은 #RRGGBB 형식으로 입력하세요.");_region.BackgroundColor=BackgroundColorBox.Text.Trim();}
            return true;
        }catch(Exception ex){if(report)Error(ex);return false;}
    }
    private void RegionPropertiesChanged(object sender,RoutedEventArgs e)
    {if(_loading)return;if(CommitRegion(true)){MarkEdited();RefreshRegionList();UpdateSelectionLabel();TimelineEditor.InvalidateVisual();Preview.InvalidateVisual();}}
    private void BackgroundChanged(object sender,RoutedEventArgs e)
    {if(_loading)return;BackgroundColorBox.IsEnabled=BackgroundBox.SelectedIndex==(int)BackgroundMode.Solid;RegionPropertiesChanged(sender,e);}
    private bool CommitClip(bool report)
    {
        if(_loading)return true;
        try
        {
            var previousOptions = _clip?.Options ?? _defaultEffect;
            var percent = Number(StrengthScaleBox.Text, "미세 강도");
            double? strengthScale = StrengthScaleBox.Text == F((previousOptions.StrengthScale ?? 1) * 100)
                ? previousOptions.StrengthScale : percent == 100 ? null : percent / 100;
            var options = previousOptions with { Strength = ProductInfo.StrengthAt(StrengthBox.SelectedIndex),
                Speed = Number(EffectSpeedBox.Text, "속도"), StrengthScale = strengthScale };
            options.Validate();var duration=Number(ClipDurationBox.Text,"클립 길이");if(duration is <.016 or >300)throw new InvalidDataException("클립 길이는 0.016~300초입니다.");
            var loop=ClipLoopCheck.IsChecked==true;var period=Number(LoopPeriodBox.Text,"반복 주기");
            new EffectClip{Loop=loop,LoopPeriod=period}.Validate();
            if(_clip is not null)
            {
                var start=Number(ClipStartBox.Text,"시작 시간");if(start<0)throw new InvalidDataException("시작 시간은 0 이상이어야 합니다.");
                var startChanged=Math.Abs(start-Number(F(_clip.Start),"시작 시간"))>1e-8;
                var durationChanged=Math.Abs(duration-Number(F(_clip.Duration),"클립 길이"))>1e-8;
                var candidate=_clip with{Start=startChanged?TimelineRules.Snap(start,_video.Fps):_clip.Start,
                    Duration=durationChanged?Math.Max(1d/_video.Fps,TimelineRules.Snap(duration,_video.Fps)):_clip.Duration,Options=options,Loop=loop,LoopPeriod=period};
                candidate.Validate();
                if(durationChanged&&_region is not null)TimelineRules.SetTimingWithFollowers(_region,_clip,candidate.Start,candidate.Duration,_video.Fps,_editor.Ripple,_editor.FollowMagnet);
                else{_clip.Start=candidate.Start;_clip.Duration=candidate.Duration;}
                _clip.Options=options;_clip.Enabled=ClipEnabledCheck.IsChecked==true;_clip.Loop=loop;_clip.LoopPeriod=period;
            }
            else{_defaultEffect=options;_defaultClipDuration=duration;_defaultLoop=loop;_defaultLoopPeriod=period;}
            return true;
        }catch(Exception ex){if(report)Error(ex);return false;}
    }
    private void ClipOptionsChanged(object sender,RoutedEventArgs e)
    {if(_loading||_busy)return;if(CommitClip(true)){MarkEdited();if(!_gestureActive)LoadClipFields();RefreshTimeline();}}
    private void ClipComboChanged(object sender,SelectionChangedEventArgs e)=>QueueEdit(()=>ClipOptionsChanged(sender,e));
    private Window? _clipPropertiesWindow;
    public Window? DetachedClipPropertiesWindow => _clipPropertiesWindow;
    private void ToggleQuickAdjust(object sender,RoutedEventArgs e)=>SetQuickAdjustOpen(QuickSlidersPanel.Visibility!=Visibility.Visible);
    private void SetQuickAdjustOpen(bool open)
    {
        if(QuickSlidersPanel is null)return;
        QuickSlidersPanel.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        if(QuickAdjustToggleButton is not null)QuickAdjustToggleButton.Content=open?"조정 ▾":"조정 ▸";
        ApplyPanelSizes();
    }
    private void OpenQuickAndDetails()
    {
        if(_busy)return;
        if(_clipPropertiesWindow is not null){_clipPropertiesWindow.Activate();return;}
        if(QuickClipHost is null||QuickClipBar is null)return;
        QuickClipHost.Children.Remove(QuickClipBar);
        QuickClipBar.Visibility=Visibility.Visible;
        if(QuickSlidersPanel is not null)QuickSlidersPanel.Visibility=Visibility.Visible;
        if(QuickAdjustToggleButton is not null)QuickAdjustToggleButton.Content="조정 ▾";
        if(ClipPropertiesDrawer is not null){ClipPropertiesDrawer.Visibility=Visibility.Visible;ClipPropertiesDrawer.MaxHeight=double.PositiveInfinity;}
        if(ClipDetailsToggleButton is not null)ClipDetailsToggleButton.Content="세부 ▾";
        var popup=new Window
        {
            Title="빠른 조정 / 세부 속성 · "+ProductInfo.Credit,
            Content=QuickClipBar,
            Width=420,Height=560,MinWidth=340,MinHeight=360,
            ResizeMode=ResizeMode.CanResize,
            Owner=_effectsWindow??this,
            Background=Background,Foreground=Foreground,
            WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        popup.PreviewKeyDown+=EditorKeyDown;
        popup.PreviewKeyUp+=EditorKeyUp;
        popup.Deactivated+=WindowDeactivated;
        popup.Closed+=(_,_)=>
        {
            popup.Content=null;
            _clipPropertiesWindow=null;
            QuickClipBar.Visibility=Visibility.Collapsed;
            if(QuickSlidersPanel is not null)QuickSlidersPanel.Visibility=Visibility.Collapsed;
            if(QuickAdjustToggleButton is not null)QuickAdjustToggleButton.Content="조정 ▸";
            if(ClipPropertiesDrawer is not null){ClipPropertiesDrawer.Visibility=Visibility.Collapsed;ClipPropertiesDrawer.MaxHeight=250;}
            if(ClipDetailsToggleButton is not null)ClipDetailsToggleButton.Content="세부 ▸";
            if(!QuickClipHost.Children.Contains(QuickClipBar))QuickClipHost.Children.Add(QuickClipBar);
            ApplyPanelSizes();
        };
        if(Environment.GetEnvironmentVariable("LIVECG_DISABLE_WORKSPACE_RESTORE")=="1")
        {
            popup.WindowStartupLocation=WindowStartupLocation.Manual;
            popup.Left=-16000;popup.Top=-16000;popup.ShowInTaskbar=false;popup.ShowActivated=false;
        }
        _clipPropertiesWindow=popup;
        popup.Show();
        ApplyPanelSizes();
    }
    private void CloseClipPropertiesWindow()
    {
        if(_clipPropertiesWindow is { } popup)popup.Close();
    }
    private void AddSpecificEffect(EffectKind kind,bool atCursor)
    {
        if(kind==EffectKind.TravelRoute){OpenTravelRoute(this,new RoutedEventArgs());return;}
        if(_busy||_region is null){Notify("먼저 효과를 적용할 영역을 선택하세요.");return;}
        if(!CommitClip(true))return;
        var options=(_clip?.Options??_defaultEffect).Current() with{Kind=kind};
        var clip=TimelineRules.Append(_region,options,_clip?.Duration??_defaultClipDuration,_video.Fps);
        clip.Loop=_clip?.Loop??_defaultLoop;clip.LoopPeriod=_clip?.LoopPeriod??_defaultLoopPeriod;
        if(atCursor)TimelineRules.SetTiming(clip,_time,clip.Duration,_video.Fps);
        _clip=clip;_selectionEpoch++;LoadClipFields();TimelineEditor.SelectedClip=clip;MarkEdited();RefreshRegionList();UpdateSelectionLabel();RefreshTimeline();
        Seek(clip.Start+clip.Duration*.45,true);
    }
    private void OpenClipPropertiesTab(object sender,RoutedEventArgs e)=>SetClipPropertiesDrawerOpen(ClipPropertiesDrawer.Visibility!=Visibility.Visible);
    private void SetClipPropertiesDrawerOpen(bool open)
    {
        if(ClipPropertiesDrawer is null)return;
        if(open&&_clipPropertiesWindow is null){OpenQuickAndDetails();return;}
        if(!open&&_clipPropertiesWindow is not null){CloseClipPropertiesWindow();return;}
        ClipPropertiesDrawer.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        if(ClipDetailsToggleButton is not null)ClipDetailsToggleButton.Content=open?"세부 ▾":"세부 ▸";
        ApplyPanelSizes();
    }
    private void QuickStrengthChanged(object sender,SelectionChangedEventArgs e)
    {if(!_loading&&QuickStrengthBox.SelectedIndex>=0&&QuickStrengthBox.SelectedIndex!=StrengthBox.SelectedIndex)ApplyQuickClip(()=>StrengthBox.SelectedIndex=QuickStrengthBox.SelectedIndex);}
    private void QuickSpeedEdited(object sender,RoutedEventArgs e)
    {if(!_loading&&QuickSpeedBox.Text!=EffectSpeedBox.Text)ApplyQuickClip(()=>EffectSpeedBox.Text=QuickSpeedBox.Text);}
    private void QuickSpeedChanged(object sender,SelectionChangedEventArgs e)=>QueueEdit(()=>QuickSpeedEdited(sender,e));
    private void QuickLoopChanged(object sender,RoutedEventArgs e)
    {if(!_loading&&ClipLoopCheck.IsChecked!=QuickLoopCheck.IsChecked)ApplyQuickClip(()=>ClipLoopCheck.IsChecked=QuickLoopCheck.IsChecked);}
    private void StrengthSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _busy) return;
        var index = Math.Clamp((int)Math.Round(e.NewValue), 0, ProductInfo.Strengths.Length - 1);
        if (index == StrengthBox.SelectedIndex) return;
        ApplyCorePropertyEdit(() => StrengthBox.SelectedIndex = index);
    }
    private void SpeedSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _busy) return;
        var text = F(Math.Round(Math.Clamp(e.NewValue, 0.25, 4), 2));
        if (text == EffectSpeedBox.Text) return;
        ApplyCorePropertyEdit(() => EffectSpeedBox.Text = text);
    }
    private void DurationSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _busy) return;
        var text = F(Math.Round(Math.Clamp(e.NewValue, 0.2, 10), 2));
        if (text == ClipDurationBox.Text) return;
        ApplyCorePropertyEdit(() => ClipDurationBox.Text = text);
    }
    private void ResetStrengthSlider(object sender, MouseButtonEventArgs e)
    {
        if (_busy) return;
        e.Handled = true;
        var defaultIndex = ProductInfo.StrengthIndex(StrengthLevel.Medium);
        ApplyCorePropertyEdit(() => StrengthBox.SelectedIndex = defaultIndex);
        Notify("강도 기본값(중) 복원");
    }
    private void ResetSpeedSlider(object sender, MouseButtonEventArgs e)
    {
        if (_busy) return;
        e.Handled = true;
        ApplyCorePropertyEdit(() => EffectSpeedBox.Text = "1");
        Notify("속도 기본값(1x) 복원");
    }
    private void ResetDurationSlider(object sender, MouseButtonEventArgs e)
    {
        if (_busy) return;
        e.Handled = true;
        ApplyCorePropertyEdit(() => ClipDurationBox.Text = "1");
        Notify("시간 기본값(1초) 복원");
    }
    private void ApplyCorePropertyEdit(Action updateFields)
    {
        if (_busy) return;
        if (_clip is not null) { ApplyQuickClip(updateFields); return; }
        _loading = true;
        try { updateFields(); }
        finally { _loading = false; }
        CommitClip(true);
        LoadClipFields();
    }
    private void ApplyQuickClip(Action updateFields)
    {
        if(_busy||_clip is null)return;
        _loading=true;
        try{updateFields();}
        finally{_loading=false;}
        if(CommitClip(true)){MarkEdited();RefreshTimeline();PeekActiveClip();}
        LoadClipFields();
    }
    private void SelectEffect(EffectKind kind)
    {
        if(kind==EffectKind.TravelRoute){OpenTravelRoute(this,new RoutedEventArgs());return;}
        if(_busy||!CommitClip(true))return;
        if (_region is { } region && _clip is { AssetInstanceId: not null } current)
        {
            var group = EffectInstance(region, current);
            var replacement = current with
            {
                Start = group.Min(clip => clip.Start), Options = current.Options with { Kind = kind },
                AssetId = null, AssetInstanceId = null, AssetName = null, AllowTransparentMotion = false,
                Route = null, Motion = null, SourceOffset = 0, SourceDuration = null, SequenceId = null
            };
            region.Clips.RemoveAll(group.Contains);
            region.Clips.Add(replacement);
            SelectAppliedEffect(region, replacement);
            return;
        }
        if(_clip is not null)_clip.Options=_clip.Options with {Kind=kind};
        else _defaultEffect=_defaultEffect with {Kind=kind};
        if(_region is not null&&_clip is null)AddNewClip(false);
        else{MarkEdited();LoadClipFields();RefreshTimeline();if(_clip is not null)Seek(_clip.Start+_clip.Duration*.45,true);}
    }
    private void SelectEffectThumbnail(EffectKind kind)
    {
        if (!_busy && ProductInfo.IsNewEffect(kind)) BundledPresets.SelectedItem = null;
        SelectEffect(kind);
    }
    private void AddRegion(object sender,RoutedEventArgs e)
    {
        if(_busy||_current is null){Notify("먼저 이미지를 추가하세요.");return;}
        SetDrawMode(!Preview.AddMode);
    }
    private void DuplicateRegion(object sender,RoutedEventArgs e)
    {
        if(_busy||_region is null||_current is null||!CommitClip(true)||!CommitRegion(true))return;
        if(_current.Regions.Count>=100){Notify("영역은 파일당 최대 100개입니다.");return;}
        var multi=SelectedRegions();
        if(multi.Count>1)
        {
            var includeIds=multi.Select(r=>r.Id).ToHashSet();
            foreach(var g in multi.Where(r=>r.Role==RegionRole.Group))foreach(var c in _current.Regions.Where(c=>c.ParentId==g.Id))includeIds.Add(c.Id);
            var sourceList=_current.Regions.Where(r=>includeIds.Contains(r.Id)).ToList();
            if(_current.Regions.Count+sourceList.Count>100){Notify("영역은 파일당 최대 100개입니다.");return;}
            var multiCopies=CloneLayerSelection(sourceList);
            foreach(var (orig,dup) in sourceList.Zip(multiCopies))
            {
                if(orig.Role==RegionRole.EffectArea&&orig.ParentId is { } pid&&!includeIds.Contains(pid)){dup.Role=RegionRole.EffectArea;dup.ParentId=pid;}
                if(dup.ParentId is null||!includeIds.Contains(orig.ParentId??Guid.Empty))dup.Name=dup.Name[..Math.Min(dup.Name.Length,95)]+" 복사";
                dup.Locked=false;
                Preview.RegisterCopiedRegion(dup.Id,orig.Id,orig.Bounds.Y);
            }
            _current.Regions.InsertRange(0,multiCopies);RefreshRegionList();SelectRegionsInPanel(multiCopies);MarkEdited();RefreshTimeline();return;
        }
        var source=_current.Regions.Where(r=>r.Id==_region.Id||r.ParentId==_region.Id).ToList();if(_current.Regions.Count+source.Count>100){Notify("영역은 파일당 최대100개입니다.");return;}var copies=LayerGraph.Copy(source);var copy=copies[source.IndexOf(_region)];if(_region.Role==RegionRole.EffectArea){copy.Role=_region.Role;copy.ParentId=_region.ParentId;}copy.Name+=" 복사";copy.Locked=false;
        for(var i=0;i<copies.Count;i++)Preview.RegisterCopiedRegion(copies[i].Id,source[i].Id,source[i].Bounds.Y);
        _current.Regions.InsertRange(0,copies);RefreshRegionList();SelectRegion(copy);MarkEdited();RefreshTimeline();
        Notify("영역 복제 완료 · Shift를 누른 채 드래그하면 원본 영역과 같은 Y(수평선)로 이동합니다.");
    }
    private void DeleteRegion(object sender,RoutedEventArgs e)
    {
        if(_busy||_current is null||_region is null)return;Preview.CancelGesture();TimelineEditor.CancelGesture();
        var ids=SelectedRegions().Select(r=>r.Id).ToHashSet();if(ids.Count==0)ids.Add(_region.Id);
        _current.Regions.RemoveAll(r=>ids.Contains(r.Id)||(r.ParentId is { } pid&&ids.Contains(pid)));_region=null;_clip=null;
        RegionList.SelectedItems.Clear();
        SelectRegion(_current.Regions.FirstOrDefault());RefreshRegionList();MarkEdited();RefreshTimeline();
    }
    private void AddClip(object sender,RoutedEventArgs e)=>AddNewClip(false);
    private void AddClipAtCursor(object sender,RoutedEventArgs e)=>AddNewClip(true);
    private void AddNewClip(bool atCursor)
    {
        if(_busy||_region is null){Notify("먼저 효과를 적용할 영역을 선택하세요.");return;}
        if(!CommitClip(true))return;
        if (_clip is { AssetInstanceId: not null } instance)
        {
            AppendEffectInstance(_region, instance, atCursor);
            return;
        }
        var options = (_clip?.Options ?? _defaultEffect).Current();
        if(ProductInfo.IsRetiredEffect(options.Kind)){Notify("삭제된 효과입니다. 추가할 다른 효과를 먼저 선택하세요.");return;}
        if(options.Kind==EffectKind.TravelRoute&&_clip?.Route is null){OpenRouteEditor(null,null);return;}
        var clip=TimelineRules.Append(_region,options,_clip?.Duration??_defaultClipDuration,_video.Fps);
        clip.Loop=_clip?.Loop??_defaultLoop;clip.LoopPeriod=_clip?.LoopPeriod??_defaultLoopPeriod;
        if(clip.Options.Kind==EffectKind.UserMotion)clip.Motion=_clip?.Motion?.Copy()??_defaultMotion?.Copy()??MotionDefinition.Example();
        if(clip.Options.Kind==EffectKind.TravelRoute){clip.Route=_clip!.Route!.Copy();clip.Duration=clip.Route.Duration;}
        if(atCursor)TimelineRules.SetTiming(clip,_time,clip.Duration,_video.Fps);
        _clip=clip;_selectionEpoch++;LoadClipFields();TimelineEditor.SelectedClip=clip;MarkEdited();RefreshRegionList();UpdateSelectionLabel();RefreshTimeline();
        Seek(clip.Start+clip.Duration*.45,true);
    }
    private void DuplicateClip(object sender,RoutedEventArgs e)
    {
        if(_busy||_region is null||_clip is null||!CommitClip(true))return;
        if(ProductInfo.IsRetiredEffect(_clip.Options.Kind)){Notify("삭제된 효과는 복제할 수 없습니다.");return;}
        var clone=_clip.Copy();if(clone.SequenceId is not null)clone.SequenceId=Guid.NewGuid();clone.Start=_region.Clips.Select(c=>c.End).DefaultIfEmpty(0).Max();clone.Validate();
        _region.Clips.Add(clone);_clip=clone;_selectionEpoch++;LoadClipFields();TimelineEditor.SelectedClip=clone;MarkEdited();RefreshRegionList();RefreshTimeline();
    }
    private void DeleteClip(object sender,RoutedEventArgs e)
    {
        if(_selectedMask is not null){DeleteMask(sender,e);return;}
        if(_busy||_region is null||_clip is null)return;TimelineEditor.CancelGesture();var selected=TimelineEditor.SelectedClips.ToList();if(selected.Count==0)selected.Add((_region,_clip));foreach(var item in selected)item.Region.Clips.Remove(item.Clip);_clip=_region.Clips.OrderBy(c=>c.Start).FirstOrDefault();_selectionEpoch++;
        LoadClipFields();TimelineEditor.SelectedClip=_clip;MarkEdited();RefreshRegionList();UpdateSelectionLabel();RefreshTimeline();
    }
    private void ApplyRegions(object sender,RoutedEventArgs e)
    {
        if(_busy||_current is null||!CommitClip(true)||!CommitRegion(true))return;
        var targets=SelectedJobs().Where(j=>j!=_current).ToList();if(targets.Count==0){Notify("Ctrl/Shift로 적용 대상 파일을 함께 선택하세요.");return;}
        if(MessageBox.Show(this,$"선택한 {targets.Count}개 파일의 기존 영역과 타임라인을 교체할까요?","일괄 적용",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        foreach(var job in targets)
        {
            (job.Regions,job.BlurFocus)=LayerGraph.CopyWithFocus(_current.Regions,_current.BlurFocus);
            job.Playback=_current.Playback with{};
            job.Status="영역·클립 적용";
            job.Progress=0;
        }
        MarkEdited(true);Notify("선택 파일에 영역·타임라인·순차 블러 강조를 비율 좌표로 적용했습니다.");
    }

    private void RefreshTimeline()
    {
        var previousLoading=_loading;_loading=true;SectionModeBox.SelectedIndex=_current?.Playback.ByEffects==false?1:0;_loading=previousLoading;var resolved=ResolvedVideo;var plan=_current is null?null:PlaybackPlan.Create(_current,_video);AutoDurationText.Text=$"{resolved.ActualDuration:0.00}초 · {resolved.FrameCount:N0}프레임"+(plan?.Enabled==true?$"\nWebM {plan.WebmDuration:0.##}초 · {plan.Repeats}회 / OBS 무한":"");
        if(BlurFocusButton is not null){var activeFocus=_current?.BlurFocus?.ForOutput(_current.Regions);BlurFocusButton.Content=activeFocus is null?"순차 블러 강조":$"순차 블러 강조 · {activeFocus.Steps.Count}단계 적용됨";}
        Preview.OutputOpacity=plan?.Opacity(_time)??1;
        ExitPlaybackButton.IsEnabled=!_busy&&_current?.Playback.Enabled==true&&_current.Playback.ExitEnabled!=false;
        RefreshOutputSettings();TimelineEditor.SetVideo(_video);TimelineEditor.CursorTime=_time;TimelineEditor.InvalidateVisual();
        UpdateTimeText();LoadContextLabels();Preview.InvalidateVisual();
    }
    private void ShowVideo()
    {
        var previous=_loading;_loading=true;
        var fps = _video.Fps.ToString();
        FpsBox.SelectedItem = FpsBox.Items.Contains(fps) ? fps : null;
        FpsBox.Text = fps;
        ShowQuality();EndHoldBox.Text=F(_video.EndHold);OutputKindBox.SelectedIndex=_video.Output switch{OutputKind.Browser=>0,OutputKind.Webm=>1,_=>2};_loading=previous;RefreshTimeline();
    }
    private bool CommitVideo(bool report)
    {
        if(_loading)return true;
        try
        {
            var fps=Number(FpsBox.Text,"fps");var crf=(QualityBox.SelectedItem as QualityChoice)?.Crf??_video.Crf;if(fps!=Math.Truncate(fps))throw new InvalidDataException("fps에는 정수를 입력하세요.");
            var next=_video with {Fps=checked((int)fps),Crf=checked((int)crf),EndHold=Number(EndHoldBox.Text,"끝 여유")};next.Validate();_video=next;return true;
        }catch(Exception ex){if(report)Error(ex);return false;}
    }
    private void VideoOptionsChanged(object sender,RoutedEventArgs e){if(!_loading&&!_busy&&CommitVideo(true)){MarkEdited(true);RefreshTimeline();}}
    private void VideoComboChanged(object sender,SelectionChangedEventArgs e)=>QueueEdit(()=>VideoOptionsChanged(sender,e));
    private void Seek(double time,bool effects)
    {
        Preview.RestDisplay=null;_time=Math.Max(0,time);Preview.Time=_time;Preview.OutputOpacity=_current is null?1:PlaybackPlan.Create(_current,_video).Opacity(_time);TimelineEditor.CursorTime=_time;
        if(effects){EffectsPreviewCheck.IsChecked=true;Preview.ShowEffects=true;}
        UpdateTimeText();Preview.InvalidateVisual();TimelineEditor.InvalidateVisual();
    }
    private void UpdateTimeText()
    {
        var frame = Math.Round(_time * _video.Fps, MidpointRounding.AwayFromZero);
        TimeText.Text = $"{frame:0}프레임 / {frame / _video.Fps:0.00}초";
    }
    private void TogglePlayback(object sender,RoutedEventArgs e)
    {
        if(_current is null)return;if(_playing){StopPlayback(true);return;}
        if(!CommitClip(true)||!CommitRegion(true)||!CommitMask(true)||!CommitVideo(true))return;
        if(_time>=ResolvedVideo.ActualDuration)_time=0;
        if(BroadcastPreviewCheck.IsChecked==true&&_current.Playback.Enabled){if(_broadcastClock is null){_broadcastClock=new(PlaybackPlan.Create(_current,_video),_current.Playback.ExitAtLoopEnd);_broadcastElapsed=0;}_playStart=_broadcastElapsed;}
        else{_broadcastClock=null;_playStart=_time;}
        _playing=true;_playClock.Restart();PlayButton.Content="Ⅱ 일시정지";EffectsPreviewCheck.IsChecked=true;Preview.ShowEffects=true;
    }
    private void StopPlayback(bool keepBroadcast=false){if(_playing&&_broadcastClock is not null)_broadcastElapsed=_playStart+_playClock.Elapsed.TotalSeconds;_playing=false;_playClock.Stop();if(!keepBroadcast){_broadcastClock=null;_broadcastElapsed=0;}PlayButton.Content="▶ 재생";_singleCycle=false;if(!keepBroadcast)Preview.RestDisplay=null;}
    private void Rewind(object sender,RoutedEventArgs e){StopPlayback();Seek(0,true);}
    private void PreviewModeChanged(object sender,RoutedEventArgs e){if(Preview is not null){Preview.ShowEffects=EffectsPreviewCheck.IsChecked==true;Preview.InvalidateVisual();}}
    private void UpdateViewLabel()
    {
        if(ZoomText is null)return;ZoomText.Text=$"{Preview.Viewport.Scale*VisualTreeHelper.GetDpi(Preview).DpiScaleX*100:0}%";
        DrawModeButton.Content=Preview.AddMode?"✓ 그리기 모드":"＋ 직접 지정";
    }
    private void ZoomIn(object sender,RoutedEventArgs e){Preview.ZoomAt(1.25);Preview.Focus();}
    private void ZoomOut(object sender,RoutedEventArgs e){Preview.ZoomAt(.8);Preview.Focus();}
    private void NativeZoom(object sender,RoutedEventArgs e){Preview.NativeSize();Preview.Focus();}
    private void FitContent(object sender,RoutedEventArgs e){Preview.Fit(true);Preview.Focus();}
    private void ResetZoom(object sender,RoutedEventArgs e){Preview.Fit(false);Preview.Focus();}
    private void TimelineZoomIn(object sender,RoutedEventArgs e)=>TimelineEditor.Zoom(1.25);
    private void TimelineZoomOut(object sender,RoutedEventArgs e)=>TimelineEditor.Zoom(.8);
    private void ChooseBackground(object sender,RoutedEventArgs e)
    {var dialog=new OpenFileDialog{Filter="이미지|*.png;*.jpg;*.jpeg;*.bmp"};if(dialog.ShowDialog(this)==true)try{Preview.SetBackground(dialog.FileName);CompareBackgroundBox.SelectedIndex=4;}catch(Exception ex){Error(ex);}}
    private void ClearBackground(object sender,RoutedEventArgs e){Preview.SetBackground(null);CompareBackgroundBox.SelectedIndex=0;}

    private void LoadUserDefaults()
    {
        try
        {
            var defaults=File.Exists(DocumentStore.DefaultsPath)?DocumentStore.Load<AppDefaults>(DocumentStore.DefaultsPath):new(){Playback=PlaybackSections.NewDefault()};
            if(File.Exists(DocumentStore.DefaultsPath))
            {
                using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(DocumentStore.DefaultsPath));
                if(!json.RootElement.TryGetProperty("Playback",out var policy)||!policy.TryGetProperty("LoopRest",out _))defaults.Playback.LoopRest=1;
            }
            _video=defaults.Video with
            {
                Fps = defaults.Video.Fps == 24 ? VideoOptions.DefaultFps : defaults.Video.Fps,
                Output = OutputKind.Browser
            };
            _defaultPlayback=defaults.Playback with{};_defaultEffect=ProductInfo.IsRetiredEffect(defaults.Effect.Kind)?new():defaults.Effect;_defaultClipDuration=defaults.ClipDuration;_defaultLoop=defaults.Loop;_defaultLoopPeriod=defaults.LoopPeriod;_defaultMotion=defaults.Motion?.Copy();_editor=defaults.Editor;OutputFolderBox.Text=defaults.OutputDirectory;
        }catch(Exception ex){_video=new();_defaultPlayback=PlaybackSections.NewDefault();_defaultEffect=new();_defaultClipDuration=1;OutputFolderBox.Text="";Notify("기본값을 읽지 못해 초기값을 사용합니다: "+ex.Message);}
    }
    private void SaveDefaults(object sender,RoutedEventArgs e)
    {
        if(_busy||!CommitClip(true)||!CommitVideo(true)||!CommitOutputTiming())return;
        try
        {
            var defaults=new AppDefaults{Video=_video with{},Playback=(_current?.Playback??_defaultPlayback) with{},Effect=(_clip?.Options??_defaultEffect).Current(),ClipDuration=_clip?.Duration??_defaultClipDuration,OutputDirectory=OutputFolderBox.Text.Trim(),Loop=_clip?.Loop??_defaultLoop,LoopPeriod=_clip?.LoopPeriod??_defaultLoopPeriod,Motion=_clip?.Motion?.Copy()??_defaultMotion?.Copy(),Editor=_editor with{}};
            DocumentStore.Save(DocumentStore.DefaultsPath,defaults);_defaultPlayback=defaults.Playback with{};_defaultEffect=defaults.Effect with{};_defaultClipDuration=defaults.ClipDuration;Notify("효과·구간·출력 옵션을 새 작업 기본값으로 저장했습니다.");
        }catch(Exception ex){Error(ex);}
    }
    private void ResetDefaults(object sender,RoutedEventArgs e)
    {
        if(_busy||MessageBox.Show(this,"저장된 기본값을 초기값으로 복원할까요? 현재 영역과 클립은 유지합니다.","기본값 복원",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        try
        {var defaults=new AppDefaults{Playback=PlaybackSections.NewDefault()};DocumentStore.Save(DocumentStore.DefaultsPath,defaults);_video=defaults.Video;_defaultPlayback=defaults.Playback;_defaultEffect=defaults.Effect;_defaultClipDuration=defaults.ClipDuration;_defaultLoop=false;_defaultLoopPeriod=1;_defaultMotion=null;_editor=defaults.Editor;ShowVideo();ShowEditorOptions();LoadClipFields();Notify("기본값을 복원했습니다.");}
        catch(Exception ex){Error(ex);}
    }
    private readonly DispatcherTimer _checkpoint=new(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromSeconds(30)};
    private readonly string _checkpointPath=Path.Combine(DocumentStore.DataDirectory,"Recovery",$"session-{Environment.ProcessId}-{Guid.NewGuid():N}.json");
    private Task _checkpointWrite=Task.CompletedTask;
    private void ClearCheckpoint()
    {
        try{_checkpointWrite.GetAwaiter().GetResult();File.Delete(_checkpointPath);}
        catch(Exception ex){Debug.WriteLine(ex);}
    }
    private void StartRecovery()
    {
        try
        {
            var directory=new DirectoryInfo(Path.GetDirectoryName(_checkpointPath)!);
            if(directory.Exists)foreach(var file in directory.GetFiles("session-*.json").OrderByDescending(f=>f.LastWriteTimeUtc)){
                if(!int.TryParse(file.Name.Split('-')[1],out var pid))continue;
                try{using var process=Process.GetProcessById(pid);if(!process.HasExited)continue;}catch(ArgumentException){}
                var result=MessageBox.Show(this,$"{file.LastWriteTime:g}에 자동 저장한 작업을 복구할까요?\n아니요를 선택하면 해당 복구본을 삭제합니다. 취소하면 보관합니다.","작업 복구",MessageBoxButton.YesNoCancel);
                if(result==MessageBoxResult.Cancel)break;
                if(result==MessageBoxResult.Yes){
                    var document=DocumentStore.Load<ProjectDocument>(file.FullName);
                    ApplyDocument(document);_projectPath=null;_dirty=true;
                    DocumentStore.Save(_checkpointPath,document);
                    file.Delete();Notify("복구했습니다. 새 작업 파일로 저장하세요.");break;
                }
                file.Delete();
            }
        }
        catch(Exception ex){Notify("복구본 확인 실패 · "+ex.Message);}
        _checkpoint.Tick+=async(_,_)=>{
            if(!_checkpointWrite.IsCompleted||_loading||_busy||_playing)return;
            if(!_dirty||_jobs.Count==0){if(File.Exists(_checkpointPath))ClearCheckpoint();return;}
            try{
                var snapshot=CaptureProject();
                _checkpointWrite=Task.Run(()=>DocumentStore.Save(_checkpointPath,snapshot));
                await _checkpointWrite;
            }catch(Exception ex){Notify("복구본 저장 실패 · "+ex.Message);}
        };
        _checkpoint.Start();
    }
    private bool SaveProjectInternal()
    {
        if(!CommitClip(true)||!CommitRegion(true)||!CommitMask(true)||!CommitVideo(true))return false;
        var dialog=new SaveFileDialog{Filter="LiveCG 작업|*.livecg.json",FileName=Path.GetFileName(_projectPath??"방송자막.livecg.json")};if(dialog.ShowDialog(this)!=true)return false;
        try{DocumentStore.Save(dialog.FileName,ProjectSources.ForSave(CaptureProject(),dialog.FileName));_projectPath=dialog.FileName;_dirty=false;ClearCheckpoint();Notify("작업과 타임라인을 저장했습니다.");return true;}
        catch(Exception ex){Error(ex);return false;}
    }
    private void SaveProject(object sender,RoutedEventArgs e){if(!_busy)SaveProjectInternal();}
    private bool ConfirmDiscard()
    {
        if(!_dirty)return true;
        var result=MessageBox.Show(this,"현재 작업과 타임라인을 저장할까요?","미저장 변경",MessageBoxButton.YesNoCancel);
        return result==MessageBoxResult.No||(result==MessageBoxResult.Yes&&SaveProjectInternal());
    }
    private void NewProject(object sender,RoutedEventArgs e)
    {
        if(_busy||!ConfirmDiscard())return;
        _region=null;_clip=null;_current=null;_jobs.Clear();_projectPath=null;ClearCheckpoint();Preview.ClearCopiedRegions();LoadUserDefaults();ShowVideo();DisplayJob(null);ShowEditorOptions();RefreshFiles();_dirty=false;ResetHistory();
    }
    private void OpenProject(object sender,RoutedEventArgs e)
    {
        if(_busy||!ConfirmDiscard())return;var dialog=new OpenFileDialog{Filter="LiveCG 작업|*.livecg.json;*.json"};if(dialog.ShowDialog(this)!=true)return;
        try
        {
            var doc=DocumentStore.Load<ProjectDocument>(dialog.FileName);
            ProjectSources.Resolve(doc,dialog.FileName);
            ApplyDocument(doc);_projectPath=dialog.FileName;_dirty=false;ClearCheckpoint();Notify(EffectCompatibilityMessage(doc.Jobs.SelectMany(j=>j.Regions))??"영역·타임라인·영상 옵션을 복원했습니다.");
        }catch(Exception ex){Error(ex);}
    }
    public void ApplyDocument(ProjectDocument document,bool resetHistory=true)
    {
        document.Validate();StopPlayback();_loading=true;_region=null;_clip=null;_current=null;
        _jobs.Clear();foreach(var job in document.Jobs){job.Status=File.Exists(job.SourcePath)?"작업 복원":"원본 다시 연결 필요";job.Detail=string.IsNullOrEmpty(job.OutputPath)?"":"연결된 출력 · "+job.OutputPath;_jobs.Add(job);}
        _video=document.Video;OutputFolderBox.Text=document.OutputDirectory;_loading=false;ShowVideo();RefreshFiles();
        DisplayJob(_jobs.FirstOrDefault());if(_jobs.Count>0){_loading=true;FileList.SelectedItem=_jobs[0];_loading=false;}
        if(resetHistory){Preview.ClearCopiedRegions();ResetHistory();}
    }
    private void SaveTemplate(object sender,RoutedEventArgs e)
    {
        if(_busy||_current is null||!CommitClip(true)||!CommitRegion(true)||!CommitMask(true)||!CommitVideo(true))return;
        var dialog=new SaveFileDialog{Filter="LiveCG 템플릿|*.livecg-template.json",FileName="효과타임라인.livecg-template.json"};
        if(dialog.ShowDialog(this)==true)try{var (regions,focus)=LayerGraph.CopyWithFocus(_current.Regions,_current.BlurFocus);DocumentStore.Save(dialog.FileName,new TemplateDocument{Regions=regions,BlurFocus=focus,Playback=_current.Playback with{},Video=_video with{}});Notify("영역·구간·순차 블러·영상 옵션을 템플릿으로 저장했습니다.");}catch(Exception ex){Error(ex);}
    }
    private void ApplyTemplate(object sender,RoutedEventArgs e)
    {
        if(_busy)return;var targets=SelectedJobs();if(targets.Count==0){Notify("템플릿을 적용할 파일을 선택하세요.");return;}
        var dialog=new OpenFileDialog{Filter="LiveCG 템플릿|*.livecg-template.json;*.json"};if(dialog.ShowDialog(this)!=true)return;
        try
        {
            var template=DocumentStore.Load<TemplateDocument>(dialog.FileName);
            if(MessageBox.Show(this,$"선택한 {targets.Count}개 파일의 영역·타임라인·순차 블러 강조와 영상 옵션을 교체할까요?","템플릿 적용",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            foreach(var job in targets){(job.Regions,job.BlurFocus)=LayerGraph.CopyWithFocus(template.Regions,template.BlurFocus);job.Playback=template.Playback with{};job.Status="템플릿 적용";job.Progress=0;}
            _region=null;_clip=null;_video=template.Video;ShowVideo();DisplayJob(_current);MarkEdited(true);
            if(EffectCompatibilityMessage(template.Regions) is { } notice)Notify(notice);
        }catch(Exception ex){Error(ex);}
    }
    private void ChooseOutput(object sender,RoutedEventArgs e)
    {if(_busy)return;var dialog=new OpenFolderDialog{Title="출력 폴더 · WebM / 신규 OBS HTML"};if(dialog.ShowDialog(this)==true){OutputFolderBox.Text=dialog.FolderName;_dirty=true;}}
    private void OutputFolderChanged(object sender,TextChangedEventArgs e){if(!_loading)_dirty=true;}

    private async void ExportFiles(object sender,RoutedEventArgs e){if(!OutputExpander.IsExpanded){OutputExpander.IsExpanded=true;return;}await ExportAsync(ExportTargets());}
    private async void RetryFailed(object sender,RoutedEventArgs e)=>await ExportAsync(_jobs.Where(j=>j.Status=="실패").ToList());
    private async Task ExportAsync(List<ImageJob> jobs)
    {
        if(_busy||!CommitClip(true)||!CommitRegion(true)||!CommitMask(true)||!CommitVideo(true)||!CommitOutputTiming())return;
        if(jobs.Count==0){Notify("출력할 PNG가 없습니다.");return;}
        try
        {
            if(jobs.Any(job=>!File.Exists(job.SourcePath))){Notify("출력 전에 누락된 원본을 다시 연결하세요.");return;}
            var video=_video with{};var kinds=video.Output==OutputKind.Both?new[]{OutputKind.Webm,OutputKind.Browser}:new[]{video.Output};
            if(kinds.Contains(OutputKind.Webm)&&jobs.Any(job=>job.BlurFocus?.ForOutput(job.Regions) is not null))
            {Notify("순차 블러 강조는 키 입력이 필요한 OBS 브라우저 출력 전용입니다. 출력 방식을 OBS로 선택하세요.");return;}
            if(kinds.Contains(OutputKind.Webm))
            {
                WebmExporter.ValidateOutputNames(jobs);
                if(string.IsNullOrWhiteSpace(OutputFolderBox.Text)){ChooseOutput(this,new RoutedEventArgs());if(string.IsNullOrWhiteSpace(OutputFolderBox.Text))return;}
            }
            var output=OutputFolderBox.Text.Trim();
            if(kinds.Contains(OutputKind.Webm)) Directory.CreateDirectory(output=Path.GetFullPath(output));
            var encoder=kinds.Contains(OutputKind.Webm)?RuntimePaths.Ffmpeg:"";var snapshots=jobs.Select(j=>j.Snapshot()).ToList();
            string Target(ImageJob j,OutputKind kind)=>kind==OutputKind.Browser?LinkedOutput.SourceTarget(j,output):Path.Combine(output,j.OutputName);
            if(kinds.Contains(OutputKind.Browser)&&jobs.Select(j=>Path.GetFullPath(Target(j,OutputKind.Browser))).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=jobs.Count)
                throw new InvalidOperationException("OBS 출력 경로가 겹칩니다. 자료 이름이나 연결을 확인하세요.");
            bool Exists(string path)=>File.Exists(path)||Directory.Exists(path);
            if(jobs.Any(j=>j.Regions.All(r=>r.Clips.Count==0)&&j.BlurFocus?.ForOutput(j.Regions) is null)&&MessageBox.Show(this,"효과가 없는 파일은 정지 영상으로 출력합니다. 계속할까요?","출력 확인",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            var overwrite=false;var existing=jobs.Sum(j=>kinds.Count(k=>Exists(Target(j,k))));
            if(existing>0)
            {
                var result=MessageBox.Show(this,$"같은 이름 {existing}개: 예=덮어쓰기 / 아니요=건너뛰기 / 취소=중단","파일 충돌",MessageBoxButton.YesNoCancel);
                if(result==MessageBoxResult.Cancel)return;overwrite=result==MessageBoxResult.Yes;
            }
            foreach(var snapshot in snapshots){var plan=PlaybackPlan.Create(snapshot,video);if(kinds.Contains(OutputKind.Webm))plan.ValidateWebm();if(kinds.Contains(OutputKind.Browser)&&(!Exists(Target(snapshot,OutputKind.Browser))||overwrite))LinkedOutput.CheckTarget(Target(snapshot,OutputKind.Browser),snapshot.BroadcastId,overwrite);}
            SetBusy(true);StopPlayback();_workCts=new();var token=_workCts.Token;var failures=0;var completed=0;
            try
            {
                for(var i=0;i<jobs.Count;i++)
                {
                    token.ThrowIfCancellationRequested();var job=jobs[i];var snapshot=snapshots[i];var index=i;var errors=new List<string>();var written=new List<string>();var skipped=0;
                    for(var k=0;k<kinds.Length;k++)
                    {
                        token.ThrowIfCancellationRequested();var kind=kinds[k];var part=k;var target=Target(snapshot,kind);
                        if(Exists(target)&&!overwrite){skipped++;continue;}
                        job.Status="출력 중";Notify($"{i+1}/{jobs.Count} · {Path.GetFileName(target)}");
                        var progress=new Progress<double>(p=>{job.Progress=(part+p)/kinds.Length*100;ExportProgress.Value=(index+(part+p)/kinds.Length)/jobs.Count*100;ProgressText.Text=$"{index+1}/{jobs.Count} · {kind}";});
                        try
                        {
                            await Task.Run(()=>kind==OutputKind.Browser?LinkedOutput.ExportAsync(snapshot,video,target,token,progress):new WebmExporter(encoder).ExportAsync(snapshot,video,target,overwrite,progress,token),token);
                            if(kind==OutputKind.Browser){job.OutputPath=target;_dirty=true;}
                            written.Add(target);
                        }
                        catch(Exception ex)when(ex is not OperationCanceledException){errors.Add(Path.GetFileName(target)+": "+ex.Message);}
                    }
                    job.Progress=100;job.Detail=string.Join("\n",written.Concat(errors));
                    if(errors.Count>0){job.Status="실패";failures++;}else if(skipped==kinds.Length)job.Status="건너뜀";else{job.Status="출력 완료";completed++;}
                }
                ExportProgress.Value=100;ProgressText.Text=$"완료 {completed} · 실패 {failures}";Notify("출력 종료 · 자료 목록에서 출력 경로를 확인하세요.");
                if(failures>0)MessageBox.Show(this,string.Join("\n",jobs.Where(j=>j.Status=="실패").Take(4).Select(j=>j.FileName+": "+j.Detail)),"실패 항목 · 재시도 가능");
            }
            catch(OperationCanceledException){foreach(var job in jobs.Where(j=>j.Status=="출력 중")){job.Status="취소";job.Detail="완료된 파일과 기존 출력은 유지합니다.";}Notify("출력을 취소했습니다.");}
            finally{_workCts.Dispose();_workCts=null;SetBusy(false);}
        }
        catch(Exception ex){Error(ex);}
    }
    private void CancelExport(object sender,RoutedEventArgs e)=>_workCts?.Cancel();
    private void WindowClosing(object? sender,CancelEventArgs e)
    {
        if(_busy){e.Cancel=true;_workCts?.Cancel();Notify("현재 작업을 취소하고 있습니다. 멈춘 뒤 다시 닫으세요.");return;}
        if(!ConfirmStudiosClose()||!ConfirmDiscard()){e.Cancel=true;return;}
        _checkpoint.Stop();ClearCheckpoint();CloseClipPropertiesWindow();CloseWorkspace();_clock.Stop();(Resources["LayerThumbnail"] as IDisposable)?.Dispose();Preview.Dispose();foreach(var t in _thumbnails)t.Dispose();
    }
    private void ShowHelp(object sender,RoutedEventArgs e)=>MessageBox.Show(this,
        "최초 제작: 이미지 추가 → 효과 적용 → 좌측 출력 설정에서 OBS 출력 → 작업 저장. OBS에 자료명.html을 등록하세요.\n\n"+
        "다른 PC 이전: 작업 파일·원본·출력 폴더를 함께 옮기세요. 출력 폴더의 숨김 .livecg 폴더도 필요합니다.\n\n"+
        "OBS 장면 경로가 바뀌었으면 작업 메뉴의 다른 PC OBS 연결에서 내보낸 장면 JSON을 선택하고, 생성된 연결 사본을 OBS에서 불러오세요.\n\n"+
        "방송 중 수정: 작업 열기 → 이미지 교체 → 미리보기 확인 → 저장·방송 갱신. 등록한 OBS 경로에 반영합니다.\n\n"+
        "이전 버전에서 만든 출력은 새 버전으로 한 번 갱신하고 OBS 소스를 새로고침하세요. 이후부터 자동 반영됩니다.\n\n"+
        "템플릿·단축키는 편집·설정 메뉴에 있습니다. 세부 편집과 출력 안내는 배포 폴더의 사용안내/README.md를 참조하세요.\n\n"+
        ProductInfo.Credit,"사용법 · "+ProductInfo.Credit);
}
