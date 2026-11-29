using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LiveCG.Core;
using Microsoft.Win32;
using SkiaSharp;

namespace LiveCG.App;

internal sealed class BlurFocusWindow : Window
{
    private sealed record RegionChoice(EffectRegion Region, string Label);
    private sealed record StrengthChoice(StrengthLevel Value, string Label);
    private sealed record SlotChoice(int Value,string Label);
    private readonly RegionChoice[] _regions;
    private readonly List<BlurFocusStep> _steps;
    private readonly CheckBox _wholeFrame = new() { Content = "전체 화면 블러" };
    private readonly ComboBox _background = new() { DisplayMemberPath = "Label" };
    private readonly ComboBox _candidate = new() { DisplayMemberPath = "Label" };
    private readonly ComboBox _strength = new() { DisplayMemberPath = "Label" };
    private readonly ListBox _order = new() { MinHeight = 130, MaxHeight = 220 };
    private readonly CheckBox _reverse = new() { Content="기본 재생 역순" };
    private readonly ComboBox _directSlot = new() {DisplayMemberPath="Label"};
    private readonly CheckBox _placement = new() {Content="미리보기에서 위치·크기 편집"};
    private readonly Slider _swapStart = new() {Minimum=0,Maximum=95,TickFrequency=1,IsSnapToTickEnabled=true};
    private readonly Slider _swapFade = new() {Minimum=1,Maximum=100,TickFrequency=1,IsSnapToTickEnabled=true};
    private readonly Slider _transition = new() {Minimum=0,Maximum=100,TickFrequency=1,IsSnapToTickEnabled=true};
    private readonly TextBlock _graphicName = new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _swapLabel = new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly BlurFocusPreview _preview;
    private readonly TextBlock _previewStatus = new() { TextWrapping = TextWrapping.Wrap };
    private ReadNumber? _readBlur, _readSeconds;
    private bool _refreshing;
    private bool _loading;
    private bool _playingReverse;
    private Point _orderPointer;
    private int _dragIndex=-1;
    public BlurFocus? Result { get; private set; }

    public BlurFocusWindow(ImageJob job, Guid? selected)
    {
        Title = "순차 블러 강조 · " + ProductInfo.Credit;
        Width = 980;
        MinWidth = 740;
        Height = 650;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var settings = job.BlurFocus;
        _regions = job.Regions.Select((r, i) => new RegionChoice(r, $"{i + 1}. {r.Name}"))
            .Where(choice => LayerGraph.Visible(choice.Region, job.Regions)).ToArray();
        _steps = settings is null ? [] : BlurFocus.AssignSlots(settings.Steps);
        _reverse.IsChecked=settings?.StartReversed==true;
        _playingReverse=_reverse.IsChecked==true;
        var panel = new StackPanel { Margin = new Thickness(16) };
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(350) });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var previewPanel = new DockPanel { Margin = new Thickness(8, 16, 16, 16) };
        Grid.SetColumn(previewPanel, 1);
        layout.Children.Add(previewPanel);
        var controls = new StackPanel();
        DockPanel.SetDock(controls, Dock.Bottom);
        previewPanel.Children.Add(controls);
        _preview = new BlurFocusPreview(job);
        Closed += (_, _) => _preview.Dispose();
        previewPanel.Children.Add(_preview);
        controls.Children.Add(_previewStatus);
        var previewActions = Row(controls);
        Add(previewActions, "← 이전", () => Navigate(-1));
        Add(previewActions, "다음 →", () => Navigate(1));
        Add(previewActions, "역순 시작", StartReverse);
        Add(previewActions, "전체 블러", () => ShowFocus(null, true));
        Add(previewActions, "처음부터", ReturnToClean);
        controls.Children.Add(Label("교체 전환 미리보기 (0–100%)"));
        controls.Children.Add(_transition);
        _transition.ValueChanged+=(_,_)=>ScrubSelected();
        _preview.PlacementChanged+=bounds=>UpdateGraphic(graphic=>graphic with{Bounds=bounds});
        PreviewKeyDown+=(_,e)=>
        {
            if(Keyboard.Modifiers!=ModifierKeys.None||e.IsRepeat||MainWindow.IsTextEditing(e.OriginalSource as DependencyObject))return;
            var slot=e.Key>=Key.D1&&e.Key<=Key.D9?e.Key-Key.D0:e.Key>=Key.NumPad1&&e.Key<=Key.NumPad9?e.Key-Key.NumPad0:0;
            if(slot==0||_steps.FirstOrDefault(step=>step.DirectSlot==slot) is not { } step)return;
            ShowFocus(step.RegionId,true);e.Handled=true;
        };
        Content = layout;
        panel.Children.Add(Label("강조 영역을 추가한 뒤 목록을 드래그해 재생 순서를 바꾸세요."));
        var playBeforeFocus = new ComboBox { ItemsSource = new[] { "원본 대기", "일반 타임라인 재생" },
            SelectedIndex = settings?.PlayTimelineBeforeFocus == true ? 1 : 0 };
        panel.Children.Add(Label("강조 전 재생"));
        panel.Children.Add(playBeforeFocus);
        panel.Children.Add(Label("일반 재생에서는 강조를 마치면 반복 구간부터 재생합니다. 반복 구간이 없으면 마지막 장면을 표시합니다."));
        panel.Children.Add(Label("블러 영역"));
        panel.Children.Add(_wholeFrame);
        panel.Children.Add(_background);
        _wholeFrame.IsChecked = settings?.WholeFrame ?? _regions.Length < 2;
        _background.IsEnabled = _wholeFrame.IsChecked != true;
        _background.ItemsSource = _regions;
        _background.SelectedItem = _regions.FirstOrDefault(r => r.Region.Id == (settings?.BackgroundId ?? selected))
            ?? _regions.FirstOrDefault();
        var blur = NumberRow(panel, "블러량 (원본 px)", 0, 64, settings?.BlurPixels ?? 12, 1);
        var seconds = NumberRow(panel, "전환 길이 (초)", .1, 5, settings?.Seconds ?? .45, .05);
        _readBlur = blur.Read;
        _readSeconds = seconds.Read;
        blur.Input.TextChanged += (_, _) => UpdatePreview();
        seconds.Input.TextChanged += (_, _) => UpdateSwapLabel(SelectedGraphic);
        panel.Children.Add(Label("안쪽 강조 영역"));
        panel.Children.Add(_candidate);
        var add = Row(panel);
        Add(add, "순서에 추가", () =>
        {
            if (_candidate.SelectedItem is RegionChoice choice && !_steps.Any(s => s.RegionId == choice.Region.Id))
            {
                _steps.Add(new(choice.Region.Id){DirectSlot=Enumerable.Range(1,BlurFocus.DirectSlotCount)
                    .FirstOrDefault(slot=>_steps.All(step=>step.DirectSlot!=slot))});
                Refresh(_steps.Count - 1);
                ShowFocus(choice.Region.Id, false);
            }
        });
        panel.Children.Add(_order);
        panel.Children.Add(_reverse);
        _reverse.Checked+=(_,_)=>_playingReverse=true;
        _reverse.Unchecked+=(_,_)=>_playingReverse=false;
        ConfigureOrderDrag();
        var order = Row(panel);
        Add(order, "위로", () => Move(-1));
        Add(order, "아래로", () => Move(1));
        Add(order, "목록에서 제거", () =>
        {
            var i = _order.SelectedIndex;
            if (i < 0) return;
            _steps.RemoveAt(i);
            Refresh(Math.Min(i, _steps.Count - 1));
        });
        panel.Children.Add(Label("선택한 강조 영역의 확대 강도"));
        panel.Children.Add(_strength);
        panel.Children.Add(Label("OBS 직접 호출 번호"));
        panel.Children.Add(_directSlot);
        _directSlot.SelectionChanged+=(_,_)=>
        {
            var i=_order.SelectedIndex;
            if(_loading||i<0||_directSlot.SelectedItem is not SlotChoice slot)return;
            _steps[i]=_steps[i] with{DirectSlot=slot.Value};Refresh(i);
        };
        panel.Children.Add(Label("확대 후 외부 이미지로 교체"));
        var graphics=Row(panel);
        Add(graphics,"이미지 선택",()=>ChooseGraphic(job.Width,job.Height));
        Add(graphics,"교체 이미지 제거",()=>
        {
            var i=_order.SelectedIndex;if(i<0)return;
            _steps[i]=_steps[i] with{Graphic=null};Refresh(i);
        });
        panel.Children.Add(_graphicName);
        panel.Children.Add(_placement);
        _placement.Checked+=(_,_)=>EditGraphicPlacement(true);
        _placement.Unchecked+=(_,_)=>EditGraphicPlacement(false);
        panel.Children.Add(_swapLabel);
        panel.Children.Add(Label("교체 시작 위치 (%)"));
        panel.Children.Add(_swapStart);
        panel.Children.Add(Label("교체에 걸리는 구간 (%)"));
        panel.Children.Add(_swapFade);
        _swapStart.ValueChanged+=(_,_)=>ChangeGraphicTiming();
        _swapFade.ValueChanged+=(_,_)=>ChangeGraphicTiming();
        _strength.ItemsSource = new[] { StrengthLevel.VeryWeak, StrengthLevel.Weak, StrengthLevel.Medium, StrengthLevel.Strong, StrengthLevel.VeryStrong }
            .Select(value => new StrengthChoice(value, ProductInfo.StrengthName(value))).ToArray();
        _order.SelectionChanged += (_, _) =>
        {
            SyncStrength();
            if (!_refreshing && _order.SelectedIndex >= 0) ShowFocus(_steps[_order.SelectedIndex].RegionId, false);
        };
        _strength.SelectionChanged += (_, _) =>
        {
            var i = _order.SelectedIndex;
            if (_loading || i < 0 || _strength.SelectedItem is not StrengthChoice choice) return;
            _steps[i] = _steps[i] with { Strength = choice.Value };
            Refresh(i);
            ShowFocus(_steps[i].RegionId, false);
        };
        _wholeFrame.Checked += (_, _) => ChangeScope();
        _wholeFrame.Unchecked += (_, _) => ChangeScope();
        _background.SelectionChanged += (_, _) => { RefreshCandidates(); UpdatePreview(); };
        panel.Children.Add(Label("OBS 도구 → 스크립트에서 LiveCG 스크립트를 추가한 뒤 설정 → 단축키에서 키를 지정하세요."));
        panel.Children.Add(_status);
        var actions = Row(panel);
        Add(actions, "적용", () =>
        {
            var wholeFrame = _wholeFrame.IsChecked == true;
            var bg = _background.SelectedItem as RegionChoice;
            if ((!wholeFrame && bg is null) ||
                !blur.Read(out var amount) || !seconds.Read(out var time))
            {
                _status.Text = "블러 영역과 숫자 입력 범위를 확인하세요.";
                return;
            }
            if (_steps.Count == 0 || _steps.Any(step => !Candidates().Any(r => r.Region.Id == step.RegionId)))
            {
                _status.Text = "블러 범위에 포함된 강조 영역을 한 개 이상 추가하세요.";
                return;
            }
            Result = new() { WholeFrame = wholeFrame, BackgroundId = wholeFrame ? Guid.Empty : bg!.Region.Id, BlurPixels = amount, Seconds = time, PlayTimelineBeforeFocus = playBeforeFocus.SelectedIndex == 1, StartReversed=_reverse.IsChecked==true, Steps = [.. _steps] };
            DialogResult = true;
        });
        Add(actions, "효과 해제", () => { Result = null; DialogResult = true; });
        Add(actions, "취소", () => DialogResult = false);
        Refresh(0);
        ShowFocus(null, false, clean: true);
    }

    private delegate bool ReadNumber(out double value);
    private static (ReadNumber Read, TextBox Input) NumberRow(Panel panel, string title, double min, double max, double value, double step)
    {
        panel.Children.Add(Label(title));
        var row = new DockPanel();
        var number = new TextBox { Width = 75, Text = value.ToString("0.##", CultureInfo.CurrentCulture) };
        DockPanel.SetDock(number, Dock.Right);
        row.Children.Add(number);
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = step, IsSnapToTickEnabled = true };
        row.Children.Add(slider);
        panel.Children.Add(row);
        bool syncing = false;
        bool Read(out double parsed) => double.TryParse(number.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed)
            && double.IsFinite(parsed) && parsed >= min && parsed <= max;
        slider.ValueChanged += (_, _) => { if (!syncing) number.Text = slider.Value.ToString("0.##", CultureInfo.CurrentCulture); };
        number.TextChanged += (_, _) =>
        {
            if (!Read(out var parsed)) return;
            syncing = true;
            slider.Value = parsed;
            syncing = false;
        };
        return (Read, number);
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) };
    private static WrapPanel Row(Panel parent)
    {
        var row = new WrapPanel();
        parent.Children.Add(row);
        return row;
    }
    private static void Add(Panel panel, string label, Action click)
    {
        var button = new Button { Content = label, Margin = new Thickness(2) };
        button.Click += (_, _) => click();
        panel.Children.Add(button);
    }
    private void ChangeScope()
    {
        _background.IsEnabled = _wholeFrame.IsChecked != true;
        RefreshCandidates();
        UpdatePreview();
    }
    private IEnumerable<RegionChoice> Candidates() => _wholeFrame.IsChecked == true ? _regions : _background.SelectedItem is RegionChoice bg && bg.Region.Enabled
        ? _regions.Where(r => r != bg && r.Region.Enabled && BlurFocus.Inside(r.Region.Bounds, bg.Region.Bounds))
        : [];
    private void RefreshCandidates()
    {
        _candidate.ItemsSource = Candidates().Where(r => _steps.All(s => s.RegionId != r.Region.Id)).ToArray();
        _candidate.SelectedIndex = 0;
    }
    private void Refresh(int index)
    {
        _refreshing = true;
        _order.ItemsSource = _steps.Select((s, i) =>
            $"{i + 1}. {_regions.FirstOrDefault(r => r.Region.Id == s.RegionId)?.Label ?? "삭제된 영역"} · 호출 { (s.DirectSlot>0?s.DirectSlot.ToString():"–") }").ToArray();
        _order.SelectedIndex = index >= 0 && index < _steps.Count ? index : -1;
        RefreshCandidates();
        SyncStrength();
        _refreshing = false;
        UpdatePreview();
    }
    private (EffectRegion Region, BlurFocusStep Step)[] PreviewSteps()
    {
        var candidates = Candidates().ToDictionary(choice => choice.Region.Id, choice => choice.Region);
        return _steps.Where(step => candidates.ContainsKey(step.RegionId))
            .Select(step => (candidates[step.RegionId], step)).ToArray();
    }
    private void UpdatePreview()
    {
        _preview.WholeFrame = _wholeFrame.IsChecked == true;
        _preview.BackgroundRegion = (_background.SelectedItem as RegionChoice)?.Region;
        _preview.Steps = PreviewSteps();
        if (_readBlur is not null && _readBlur(out var amount)) _preview.BlurAmount = amount;
        if (_preview.Active is { } active && !_preview.Steps.Any(item => item.Step.RegionId == active))
            _preview.Select(null, .45, false, clean: true);
        _preview.InvalidateVisual();
        var position = Array.FindIndex(_preview.Steps.ToArray(), item => item.Step.RegionId == _preview.Active);
        _previewStatus.Text = _preview.IsClean ? "미리보기 · 원본" :
            position < 0 ? "미리보기 · 전체 블러" : $"미리보기 · {position + 1} / {_preview.Steps.Count}";
    }
    private void ShowFocus(Guid? id, bool animate, bool clean = false)
    {
        UpdatePreview();
        if (id.HasValue && !_preview.Steps.Any(item => item.Step.RegionId == id)) return;
        var duration = _readSeconds is not null && _readSeconds(out var time) ? time : .45;
        _preview.Select(id, duration, animate, clean);
        if (id is { } active)
        {
            _refreshing = true;
            _order.SelectedIndex = _steps.FindIndex(step => step.RegionId == active);
            _refreshing = false;
        }
        UpdatePreview();
    }
    private void Navigate(int direction)
    {
        var steps = PreviewSteps();
        if(direction<0&&!_preview.Active.HasValue)return;
        var current=Array.FindIndex(steps,item=>item.Step.RegionId==_preview.Active);
        var index=current<0?(_playingReverse?steps.Length-1:0):current+direction*(_playingReverse?-1:1);
        if (index >= 0 && index < steps.Length) ShowFocus(steps[index].Step.RegionId, true);
        else if (_preview.Active.HasValue) ReturnToClean();
    }
    private void StartReverse()
    {
        var steps=PreviewSteps();
        if(steps.Length==0)return;
        _playingReverse=true;ShowFocus(steps[^1].Step.RegionId,true);
    }
    private void ReturnToClean(){_playingReverse=_reverse.IsChecked==true;ShowFocus(null,true,clean:true);}
    private void SyncStrength()
    {
        _loading = true;
        var i = _order.SelectedIndex;
        _strength.IsEnabled = i >= 0;
        _strength.SelectedItem = i >= 0 ? _strength.Items.OfType<StrengthChoice>().First(c => c.Value == _steps[i].Strength) : null;
        _directSlot.IsEnabled=i>=0;
        if(i>=0)
        {
            var selected=_steps[i];
            var slots=Enumerable.Range(1,BlurFocus.DirectSlotCount).Where(slot=>slot==selected.DirectSlot||_steps.All(step=>step.DirectSlot!=slot))
                .Select(slot=>new SlotChoice(slot,$"강조 {slot} 직접 호출")).Prepend(new(0,"지정 안 함")).ToList();
            _directSlot.ItemsSource=slots;
            _directSlot.SelectedItem=slots.Single(slot=>slot.Value==(selected.DirectSlot??0));
        }
        else _directSlot.ItemsSource=null;
        SyncGraphic(i>=0?_steps[i].Graphic:null);
        _loading = false;
    }
    private void Move(int offset)
    {
        var index = _order.SelectedIndex;
        var next = index + offset;
        if (index < 0 || next < 0 || next >= _steps.Count) return;
        MoveTo(index,next);
    }

    private void MoveTo(int from,int to)
    {
        if(from==to||from<0||to<0||from>=_steps.Count||to>=_steps.Count)return;
        var step=_steps[from];_steps.RemoveAt(from);_steps.Insert(to,step);Refresh(to);
    }

    private void ConfigureOrderDrag()
    {
        int Index(DependencyObject? child)=>ItemsControl.ContainerFromElement(_order,child) is ListBoxItem row?_order.ItemContainerGenerator.IndexFromContainer(row):-1;
        _order.AllowDrop=true;
        _order.PreviewMouseLeftButtonDown+=(_,e)=>{_orderPointer=e.GetPosition(_order);_dragIndex=Index(e.OriginalSource as DependencyObject);};
        _order.PreviewMouseMove+=(_,e)=>
        {
            if(_dragIndex<0||e.LeftButton!=MouseButtonState.Pressed)return;
            var offset=e.GetPosition(_order)-_orderPointer;
            if(Math.Abs(offset.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(offset.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            var index=_dragIndex;_dragIndex=-1;
            DragDrop.DoDragDrop(_order,new DataObject("LiveCG.FocusOrder",index),DragDropEffects.Move);
        };
        _order.Drop+=(_,e)=>
        {
            if(e.Data.GetData("LiveCG.FocusOrder") is int from){MoveTo(from,Index(e.OriginalSource as DependencyObject));e.Handled=true;}
        };
    }

    private BlurFocusGraphic? SelectedGraphic=>_order.SelectedIndex is var index&&index>=0&&index<_steps.Count?_steps[index].Graphic:null;

    private void ChooseGraphic(int width,int height)
    {
        if(_order.SelectedIndex<0){_status.Text="교체 이미지를 설정할 강조 영역을 선택하세요.";return;}
        var dialog=new OpenFileDialog{Filter=SourceImage.Filter,Title="강조 영역을 바꿔 표시할 이미지"};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            using var source=SourceImage.Read(dialog.FileName);
            using var origin=SKImage.FromBitmap(source);
            using var initial=origin.Encode(SKEncodedImageFormat.Png,100);
            var bytes=initial.ToArray();
            var scale=Math.Min(1,4096d/Math.Max(source.Width,source.Height));
            while(scale<1||bytes.Length>BlurFocusGraphic.MaxBytes)
            {
                using var scaled=new SKBitmap(Math.Max(1,(int)(source.Width*scale)),Math.Max(1,(int)(source.Height*scale)));
                using(var canvas=new SKCanvas(scaled))canvas.DrawImage(origin,SKRect.Create(scaled.Width,scaled.Height),new SKSamplingOptions(SKFilterMode.Linear));
                using var updated=SKImage.FromBitmap(scaled);
                using var data=updated.Encode(SKEncodedImageFormat.Png,100);
                bytes=data.ToArray();
                if(bytes.Length<=BlurFocusGraphic.MaxBytes)break;
                scale*=.75;
            }
            var i=_order.SelectedIndex;
            var region=_regions.First(item=>item.Region.Id==_steps[i].RegionId).Region;
            var old=SelectedGraphic;
            var frame=old?.Bounds??region.Bounds;
            var factor=Math.Min(frame.Width*width/source.Width,frame.Height*height/source.Height);
            var w=source.Width*factor/width;var h=source.Height*factor/height;
            var bounds=new NormalizedRect(frame.X+(frame.Width-w)/2,frame.Y+(frame.Height-h)/2,w,h).Clamp();
            var graphic=new BlurFocusGraphic(Path.GetFileName(dialog.FileName),Convert.ToBase64String(bytes),bounds,old?.Start??.65,old?.Fade??.25);
            graphic.Validate();
            _steps[i]=_steps[i] with{Graphic=graphic};
            Refresh(i);
            _placement.IsChecked=true;
            EditGraphicPlacement(true);
            _status.Text="교체 이미지를 설정했습니다.";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException){_status.Text=ex.Message;}
    }

    private void SyncGraphic(BlurFocusGraphic? graphic)
    {
        _graphicName.Text=graphic?.Name??"교체 이미지 없음";
        _placement.IsEnabled=_transition.IsEnabled=_swapStart.IsEnabled=_swapFade.IsEnabled=graphic is not null;
        _preview.EditPlacement=graphic is not null&&_placement.IsChecked==true;
        if(graphic is not null){_swapStart.Value=graphic.Start*100;_swapFade.Value=graphic.Fade*100;}
        UpdateSwapLabel(graphic);
    }

    private void UpdateSwapLabel(BlurFocusGraphic? graphic)
    {
        var duration=_readSeconds is not null&&_readSeconds(out var time)?time:.45;
        _swapLabel.Text=graphic is null?"":$"전환 시작 {graphic.Start*duration:0.00}초 · 교체 길이 {graphic.Fade*duration:0.00}초";
    }

    private void EditGraphicPlacement(bool enabled)
    {
        if(_loading)return;
        _preview.EditPlacement=enabled&&SelectedGraphic is not null;
        if(_preview.EditPlacement){_transition.Value=100;ScrubSelected();}
        else _preview.InvalidateVisual();
    }

    private void ChangeGraphicTiming()
    {
        if(_loading||SelectedGraphic is null)return;
        try
        {
            _loading=true;
            _swapFade.Value=Math.Min(_swapFade.Value,100-_swapStart.Value);
        }
        finally{_loading=false;}
        UpdateGraphic(graphic=>graphic with{Start=_swapStart.Value/100,Fade=_swapFade.Value/100});
        _transition.Value=_swapStart.Value+_swapFade.Value/2;
        ScrubSelected();
    }

    private void ScrubSelected()
    {
        if(_loading||SelectedGraphic is null||_order.SelectedIndex<0)return;
        UpdatePreview();
        var step=_steps[_order.SelectedIndex];
        if(_preview.Steps.Any(item=>item.Step.RegionId==step.RegionId))_preview.Scrub(step.RegionId,_transition.Value/100);
    }

    private void UpdateGraphic(Func<BlurFocusGraphic,BlurFocusGraphic> change)
    {
        if(SelectedGraphic is not { } graphic||_order.SelectedIndex<0)return;
        var changed=change(graphic);var i=_order.SelectedIndex;
        _steps[i]=_steps[i] with{Graphic=changed};
        UpdateSwapLabel(changed);UpdatePreview();
    }
}
