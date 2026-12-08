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
    private sealed record SlotChoice(int Value,string Label);
    private readonly RegionChoice[] _regions;
    private readonly List<BlurFocusStep> _steps;
    private readonly CheckBox _wholeFrame = new() { Content = "전체 화면 블러" };
    private readonly ComboBox _background = new() { DisplayMemberPath = "Label" };
    private readonly ComboBox _candidate = new() { DisplayMemberPath = "Label" };
    private readonly ListBox _order = new() { MinHeight = 130, MaxHeight = 220 };
    private readonly ComboBox _directSlot = new() {DisplayMemberPath="Label"};
    private readonly CheckBox _follow = new(){Content="교체 이미지를 강조 영역에 맞춤",IsChecked=true};
    private readonly Button _editHighlight = new(){Content="강조 배치 편집",Margin=new Thickness(2)};
    private readonly Button _editGraphic = new(){Content="교체 배치 편집",Margin=new Thickness(2)};
    private readonly Button _editPreview = new(){Content="재생 화면",Margin=new Thickness(2)};
    private readonly CheckBox _snapHighlight = new(){Content="배치 스냅",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,
        ToolTip="화면 가장자리와 가로·세로 중앙에 붙입니다. Ctrl을 누른 채 끌면 잠시 풀립니다."};
    private readonly TextBlock _editHint = new(){TextWrapping=TextWrapping.Wrap};
    private readonly Slider _strokeSlider;
    private readonly TextBox _strokeInput;
    private readonly CheckBox _strokeEnabled = new(){Content="강조 원본에 테두리"};
    private readonly CheckBox _graphicStroke = new(){Content="교체 이미지에 테두리"};
    private readonly Button _strokeColor = new(){Content="테두리 색상"};
    private readonly ComboBox _entrance = new(){ItemsSource=new[]{"확대","회전하며 확대","이동하며 확대","페이드하며 확대"}};
    private readonly StackPanel _rotationOptions = new(),_slideOptions = new();
    private readonly TextBox _rotationInput,_slideInput;
    private NormalizedRect? _copiedPlacement;
    private readonly int _fps;
    private readonly int _width,_height;
    private readonly Slider _transition = new() {Minimum=0,Maximum=100,Value=100,TickFrequency=1,IsSnapToTickEnabled=true};
    private readonly TextBlock _graphicName = new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly BlurFocusPreview _preview;
    private readonly TextBlock _previewStatus = new() { TextWrapping = TextWrapping.Wrap };
    private ReadNumber? _readBlur;
    private int _transitionFrames;
    private bool _refreshing;
    private bool _loading;
    private Point _orderPointer;
    private int _dragIndex=-1;
    public BlurFocus? Result { get; private set; }
    public bool SnapPlacement
    {
        get => _snapHighlight.IsChecked == true;
        set => _snapHighlight.IsChecked = value;
    }

    public BlurFocusWindow(ImageJob job, Guid? selected, int fps)
    {
        _fps = fps;
        _width=job.Width;_height=job.Height;
        Title = "순차 블러 강조 · " + ProductInfo.Credit;
        Width = 980;
        MinWidth = 740;
        Height = 650;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var settings = job.BlurFocus;
        _transitionFrames=(settings??new()).FramesAt(fps);
        _regions = job.Regions.Select((r, i) => new RegionChoice(r, $"{i + 1}. {r.Name}"))
            .Where(choice => LayerGraph.Visible(choice.Region, job.Regions)).ToArray();
        _steps = settings is null ? [] : BlurFocus.AssignSlots(settings.Steps);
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
        Add(previewActions, "전체 블러", () => ShowFocus(null, true));
        Add(previewActions, "처음부터", ReturnToClean);
        var editActions=Row(controls);
        editActions.Children.Add(_editHighlight);editActions.Children.Add(_editGraphic);editActions.Children.Add(_editPreview);
        editActions.Children.Add(_snapHighlight);
        _snapHighlight.Checked+=(_,_)=>_preview.SnapHighlightPlacement=true;
        _snapHighlight.Unchecked+=(_,_)=>{_preview.SnapHighlightPlacement=false;_preview.ClearSnapGuides();};
        _editHighlight.Click+=(_,_)=>SetEditMode(BlurFocusEditMode.Highlight);
        _editGraphic.Click+=(_,_)=>SetEditMode(BlurFocusEditMode.Graphic);
        _editPreview.Click+=(_,_)=>SetEditMode(BlurFocusEditMode.Preview);
        controls.Children.Add(_editHint);
        controls.Children.Add(Label("강조 전환 미리보기 (0–100%)"));
        controls.Children.Add(_transition);
        _transition.ValueChanged+=(_,_)=>ScrubSelected();
        _preview.PlacementChanged+=UpdatePlacement;
        PreviewKeyDown+=(_,e)=>
        {
            if(Keyboard.Modifiers!=ModifierKeys.None||e.IsRepeat||MainWindow.IsTextEditing(e.OriginalSource as DependencyObject))return;
            var slot=e.Key>=Key.D1&&e.Key<=Key.D9?e.Key-Key.D0:e.Key>=Key.NumPad1&&e.Key<=Key.NumPad9?e.Key-Key.NumPad0:0;
            if(slot==0||_steps.FirstOrDefault(step=>step.DirectSlot==slot) is not { } step)return;
            CallFocus(step.RegionId);e.Handled=true;
        };
        Content = layout;
        panel.Children.Add(Label("목록을 끌어 순서를 바꾸고, 우클릭으로 강조의 최종 크기를 복사합니다."));
        var playBeforeFocus = new ComboBox { Name="FocusPlaybackMode", ItemsSource = new[] { "일반 타임라인 재생", "원본 대기" },
            SelectedIndex = settings?.PlayTimelineBeforeFocus == false ? 1 : 0 };
        panel.Children.Add(Label("강조 전 재생"));
        panel.Children.Add(playBeforeFocus);
        panel.Children.Add(Label("일반 재생에서는 강조를 마치면 반복 구간부터 재생합니다. 반복 구간이 없으면 마지막 장면을 표시합니다."));
        var includeInWebm=new CheckBox{Content="WebM 끝에 강조 순서 추가",IsChecked=settings?.IncludeInWebm==true,
            ToolTip="각 강조를 1초씩 유지하고 마지막에 원본으로 돌아옵니다."};
        panel.Children.Add(includeInWebm);
        panel.Children.Add(Label("블러 영역"));
        panel.Children.Add(_wholeFrame);
        panel.Children.Add(_background);
        _wholeFrame.IsChecked = settings?.WholeFrame ?? _regions.Length < 2;
        _background.IsEnabled = _wholeFrame.IsChecked != true;
        _background.ItemsSource = _regions;
        _background.SelectedItem = _regions.FirstOrDefault(r => r.Region.Id == (settings?.BackgroundId ?? selected))
            ?? _regions.FirstOrDefault();
        var blur = NumberRow(panel, "블러량 (원본 px)", 0, 64, settings?.BlurPixels ?? 12, 1);
        var frames = NumberRow(panel, $"전환 길이 (프레임 · {_fps}fps)", 1, BlurFocus.MaxTransitionFrames, _transitionFrames, 1, whole:true);
        _readBlur = blur.Read;
        frames.Input.TextChanged+=(_,_)=>{if(frames.Read(out var value)){_transitionFrames=(int)value;ScrubSelected();}};
        blur.Input.TextChanged += (_, _) => UpdatePreview();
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
        ConfigureOrderDrag();
        ConfigurePlacementMenu();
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
        panel.Children.Add(Label("등장 모션"));
        panel.Children.Add(_entrance);panel.Children.Add(_rotationOptions);panel.Children.Add(_slideOptions);
        var rotation=NumberRow(_rotationOptions,"처음 회전 각도 (°)",-180,180,-24,1,whole:true);
        var slide=NumberRow(_slideOptions,"처음 세로 이동 (영역 높이 배율)",-2,2,.65,.05);
        _rotationInput=rotation.Input;_slideInput=slide.Input;
        _entrance.SelectionChanged+=(_,_)=>ChangeSelectedStep(step=>step with{Entrance=(BlurFocusEntrance)_entrance.SelectedIndex},sync:true);
        _rotationInput.TextChanged+=(_,_)=>{if(rotation.Read(out var value))ChangeSelectedStep(step=>step with{RotationDegrees=value});};
        _slideInput.TextChanged+=(_,_)=>{if(slide.Read(out var value))ChangeSelectedStep(step=>step with{SlideAmount=value});};
        panel.Children.Add(_strokeEnabled);panel.Children.Add(_graphicStroke);
        var stroke=NumberRow(panel,"테두리 두께 (원본 px)",1,BlurFocusStroke.MaxWidth,3,1,whole:true);
        _strokeSlider=stroke.Slider;_strokeInput=stroke.Input;
        _strokeEnabled.Checked+=(_,_)=>SetStrokeTarget(true,true);
        _strokeEnabled.Unchecked+=(_,_)=>SetStrokeTarget(true,false);
        _graphicStroke.Checked+=(_,_)=>SetStrokeTarget(false,true);
        _graphicStroke.Unchecked+=(_,_)=>SetStrokeTarget(false,false);
        stroke.Input.TextChanged+=(_,_)=>{if(stroke.Read(out var value))ChangeSelectedStep(step=>step.Stroke is { } style?step with{Stroke=style with{Width=value}}:step);};
        panel.Children.Add(_strokeColor);
        _strokeColor.Click+=(_,_)=>
        {
            if(SelectedStep?.Stroke is not { } style)return;
            var picker=new ColorPickerWindow(SKColor.Parse(style.Color)){Owner=this};
            if(picker.ShowDialog()==true)ChangeSelectedStep(step=>step with{Stroke=style with{Color=ColorPickerWindow.Hex(picker.SelectedColor)}},sync:true);
        };
        panel.Children.Add(Label("OBS 직접 호출 번호"));
        panel.Children.Add(_directSlot);
        _directSlot.SelectionChanged+=(_,_)=>
        {
            var i=_order.SelectedIndex;
            if(_loading||i<0||_directSlot.SelectedItem is not SlotChoice slot)return;
            _steps[i]=_steps[i] with{DirectSlot=slot.Value};Refresh(i);
        };
        panel.Children.Add(Label("확대와 동시에 외부 이미지로 교체"));
        var graphics=Row(panel);
        Add(graphics,"이미지 선택",ChooseGraphic);
        Add(graphics,"교체 이미지 제거",()=>
        {
            var i=_order.SelectedIndex;if(i<0)return;
            _steps[i]=_steps[i] with{Graphic=null};Refresh(i);
        });
        panel.Children.Add(_graphicName);
        panel.Children.Add(_follow);
        _follow.Checked+=(_,_)=>ChangeGraphicMatch(true);
        _follow.Unchecked+=(_,_)=>ChangeGraphicMatch(false);
        _order.SelectionChanged += (_, _) =>
        {
            SyncSelection();
            if (!_refreshing && _order.SelectedIndex >= 0)
            {
                if(_preview.EditMode==BlurFocusEditMode.Preview)ShowFocus(_steps[_order.SelectedIndex].RegionId,false);
                else ScrubSelected();
            }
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
                !blur.Read(out var amount) || !frames.Read(out var frameCount) ||
                (SelectedStep?.Stroke is not null&&!stroke.Read(out _)) ||
                (_entrance.SelectedIndex==(int)BlurFocusEntrance.RotateZoom&&!rotation.Read(out _)) ||
                (_entrance.SelectedIndex==(int)BlurFocusEntrance.SlideZoom&&!slide.Read(out _)))
            {
                _status.Text = "블러 영역과 숫자 입력 범위를 확인하세요.";
                return;
            }
            if (_steps.Count == 0 || _steps.Any(step => !Candidates().Any(r => r.Region.Id == step.RegionId)))
            {
                _status.Text = "블러 범위에 포함된 강조 영역을 한 개 이상 추가하세요.";
                return;
            }
            Result = new() { WholeFrame = wholeFrame, BackgroundId = wholeFrame ? Guid.Empty : bg!.Region.Id, BlurPixels = amount,
                TransitionFrames = (int)frameCount, Seconds = Math.Clamp(frameCount / _fps,.1,5),
                PlayTimelineBeforeFocus = playBeforeFocus.SelectedIndex == 0, IncludeInWebm=includeInWebm.IsChecked==true, Steps = [.. _steps] };
            DialogResult = true;
        });
        Add(actions, "효과 해제", () => { Result = null; DialogResult = true; });
        Add(actions, "취소", () => DialogResult = false);
        Refresh(0);
        ShowFocus(null, false, clean: true);
    }

    private delegate bool ReadNumber(out double value);
    private static (ReadNumber Read, TextBox Input, Slider Slider) NumberRow(Panel panel, string title, double min, double max, double value, double step, bool whole = false)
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
            && double.IsFinite(parsed) && parsed >= min && parsed <= max && (!whole || parsed == Math.Truncate(parsed));
        slider.ValueChanged += (_, _) => { if (!syncing) number.Text = slider.Value.ToString("0.##", CultureInfo.CurrentCulture); };
        number.TextChanged += (_, _) =>
        {
            if (!Read(out var parsed)) return;
            syncing = true;
            slider.Value = parsed;
            syncing = false;
        };
        return (Read, number, slider);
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
        SyncSelection();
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
            _preview.Select(null, ZoomSeconds, false, clean: true);
        _preview.InvalidateVisual();
        var position = Array.FindIndex(_preview.Steps.ToArray(), item => item.Step.RegionId == _preview.Active);
        _previewStatus.Text = _preview.IsClean ? "미리보기 · 원본" :
            position < 0 ? "미리보기 · 전체 블러" : $"미리보기 · {position + 1} / {_preview.Steps.Count}";
    }
    private void ShowFocus(Guid? id, bool animate, bool clean = false)
    {
        if(animate||clean||id is null)SetEditMode(BlurFocusEditMode.Preview,scrub:false);
        UpdatePreview();
        if (id.HasValue && !_preview.Steps.Any(item => item.Step.RegionId == id)) return;
        _preview.Select(id, ZoomSeconds, animate, clean);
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
        var current = Array.FindIndex(steps, item => item.Step.RegionId == _preview.Active);
        var index = current < 0 ? (direction > 0 ? 0 : steps.Length - 1) : current + direction;
        if (index >= 0 && index < steps.Length) ShowFocus(steps[index].Step.RegionId, true);
        else if (_preview.Active.HasValue) ReturnToClean();
    }
    private void ReturnToClean() => ShowFocus(null, true, clean: true);
    private void CallFocus(Guid id)
    {
        if (_preview.Active == id) ReturnToClean();
        else ShowFocus(id, true);
    }
    private void SyncSelection()
    {
        _loading = true;
        var i = _order.SelectedIndex;
        var step=SelectedStep;
        _strokeEnabled.IsEnabled=i>=0;
        _strokeEnabled.IsChecked=step?.Stroke is {Highlight:true};
        _graphicStroke.IsEnabled=step?.Graphic is not null;
        _graphicStroke.IsChecked=step?.Stroke is {Graphic:true}&&step.Graphic is not null;
        _strokeSlider.IsEnabled=_strokeInput.IsEnabled=_strokeColor.IsEnabled=_strokeEnabled.IsChecked==true||_graphicStroke.IsChecked==true;
        _strokeInput.Text=(step?.Stroke?.Width??3).ToString("0.##",CultureInfo.CurrentCulture);
        _strokeColor.Content=step?.Stroke is { } color?$"테두리 색상 · {color.Color}":"테두리 색상";
        _entrance.IsEnabled=step is not null;
        _entrance.SelectedIndex=(int)(step?.Entrance??BlurFocusEntrance.Zoom);
        _rotationOptions.Visibility=step?.Entrance==BlurFocusEntrance.RotateZoom?Visibility.Visible:Visibility.Collapsed;
        _slideOptions.Visibility=step?.Entrance==BlurFocusEntrance.SlideZoom?Visibility.Visible:Visibility.Collapsed;
        _rotationInput.Text=(step?.RotationDegrees??-24).ToString("0",CultureInfo.CurrentCulture);
        _slideInput.Text=(step?.SlideAmount??.65).ToString("0.##",CultureInfo.CurrentCulture);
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
        SyncEditButtons();
        _loading = false;
    }

    private void SetStrokeTarget(bool highlight,bool enabled)
    {
        ChangeSelectedStep(step=>
        {
            var style=step.Stroke??new(_strokeSlider.Value){Highlight=false,Graphic=false};
            style=highlight?style with{Highlight=enabled}:style with{Graphic=enabled};
            return step with{Stroke=style.Highlight||style.Graphic?style:null};
        },sync:true);
    }

    private void ConfigurePlacementMenu()
    {
        var menu=new ContextMenu();
        _order.ContextMenu=menu;
        _order.PreviewMouseRightButtonDown+=(_,e)=>
        {
            if(e.OriginalSource is DependencyObject source&&ItemsControl.ContainerFromElement(_order,source) is ListBoxItem item)
                item.IsSelected=true;
        };
        void AddAction(string title,Action action,Func<bool> enabled)
        {
            var item=new MenuItem{Header=title};
            item.Click+=(_,_)=>action();
            menu.Opened+=(_,_)=>item.IsEnabled=enabled();
            menu.Items.Add(item);
        }
        AddAction("최종 크기 복사",()=>{if(CurrentHighlight() is { } frame)_copiedPlacement=frame.Visible;},()=>CurrentHighlight() is not null);
        AddAction("최종 크기 붙여넣기 · 비율 유지",()=>PastePlacement(false,false),CanPaste);
        AddAction("최종 크기 붙여넣기 · 채우고 크롭",()=>PastePlacement(false,true),CanPaste);
        AddAction("최종 위치와 크기 붙여넣기",()=>PastePlacement(true,false),CanPaste);
        bool CanPaste()=>_copiedPlacement is not null&&CurrentHighlight() is not null;
    }

    private BlurFocusFrame? CurrentHighlight()
    {
        if(SelectedStep is not { } step||_regions.FirstOrDefault(choice=>choice.Region.Id==step.RegionId) is not { } region)return null;
        return step.HighlightFrame(region.Region.Bounds,_width,_height);
    }

    private void PastePlacement(bool position,bool fill)
    {
        if(_copiedPlacement is not { } reference||CurrentHighlight() is not { } current)return;
        ChangeSelectedStep(step=>step.MatchPlacement(current,reference,position,fill));
        SetEditMode(BlurFocusEditMode.Highlight);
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

    private BlurFocusStep? SelectedStep=>_order.SelectedIndex is var index&&index>=0&&index<_steps.Count?_steps[index]:null;
    private BlurFocusGraphic? SelectedGraphic=>SelectedStep?.Graphic;

    private void ChangeSelectedStep(Func<BlurFocusStep,BlurFocusStep> change,bool sync=false)
    {
        if(_loading||SelectedStep is not { } current)return;
        _steps[_order.SelectedIndex]=change(current);
        if(sync)SyncSelection();
        ScrubSelected();
    }

    private void ChooseGraphic()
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
            var frame=old?.Bounds??_steps[i].HighlightFrame(region.Bounds,_width,_height).Visible;
            var factor=Math.Min(frame.Width*_width/source.Width,frame.Height*_height/source.Height);
            var w=source.Width*factor/_width;var h=source.Height*factor/_height;
            var bounds=new NormalizedRect(frame.X+(frame.Width-w)/2,frame.Y+(frame.Height-h)/2,w,h);
            var graphic = new BlurFocusGraphic(Path.GetFileName(dialog.FileName), Convert.ToBase64String(bytes), bounds){FollowFocus=old?.FollowFocus??true,Crop=old?.Crop};
            graphic.Validate();
            _steps[i]=_steps[i] with{Graphic=graphic};
            Refresh(i);
            SetEditMode(BlurFocusEditMode.Graphic);
            _status.Text="교체 이미지를 설정했습니다.";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException){_status.Text=ex.Message;}
    }

    private void SyncGraphic(BlurFocusGraphic? graphic)
    {
        _graphicName.Text=graphic?.Name??"교체 이미지 없음";
        _follow.IsEnabled=graphic is not null;
        _follow.IsChecked=graphic?.FollowFocus??true;
    }

    private void ChangeGraphicMatch(bool enabled)
    {
        if(_loading||SelectedStep is not { Graphic: { } graphic } step||graphic.FollowFocus==enabled)return;
        if(enabled)ChangeSelectedStep(current=>current with{Graphic=graphic with{FollowFocus=true}});
        else if(_regions.FirstOrDefault(choice=>choice.Region.Id==step.RegionId) is { } choice)
            UpdatePlacement(BlurFocusEditMode.Graphic,step.GraphicFrame(step.HighlightFrame(choice.Region.Bounds,_width,_height)));
    }

    private void SyncEditButtons()
    {
        var step=SelectedStep;
        if(step is null||_preview.EditMode==BlurFocusEditMode.Graphic&&step.Graphic is null)_preview.EditMode=BlurFocusEditMode.Preview;
        _editHighlight.IsEnabled=step is not null&&_preview.EditMode!=BlurFocusEditMode.Highlight;
        _editGraphic.IsEnabled=step?.Graphic is not null&&_preview.EditMode!=BlurFocusEditMode.Graphic;
        _editPreview.IsEnabled=_preview.EditMode!=BlurFocusEditMode.Preview;
        _snapHighlight.Visibility=_preview.EditMode==BlurFocusEditMode.Highlight?Visibility.Visible:Visibility.Collapsed;
        _transition.IsEnabled=step is not null&&_preview.EditMode==BlurFocusEditMode.Preview;
        _editHint.Text=_preview.EditMode switch
        {
            BlurFocusEditMode.Highlight=>"강조 영역 편집 · 몸체 이동 · 모서리 크기 조절 · Alt+테두리 드래그로 크롭",
            BlurFocusEditMode.Graphic=>"교체 이미지 편집 · 몸체 이동 · 모서리 크기 조절 · Alt+테두리 드래그로 크롭",
            _=>""
        };
    }

    private void SetEditMode(BlurFocusEditMode mode,bool scrub=true)
    {
        _preview.EndPlacement();_preview.EditMode=mode;
        SyncEditButtons();
        if(scrub)ScrubSelected();
    }

    private double ZoomSeconds => (double)_transitionFrames / _fps;

    private void ScrubSelected()
    {
        if(_loading||SelectedStep is not { } step)return;
        UpdatePreview();
        if (_preview.Steps.Any(item => item.Step.RegionId == step.RegionId))
            _preview.Scrub(step.RegionId, ZoomSeconds, _preview.EditMode==BlurFocusEditMode.Preview?_transition.Value/100:1);
        UpdatePreview();
    }

    private void UpdatePlacement(BlurFocusEditMode mode,BlurFocusFrame frame)
    {
        var crop=BlurFocusCrop.FromBounds(frame.Bounds,frame.Visible);
        if(SelectedStep is not { } step||crop is { IsValid:false }||!BlurFocusFrame.ValidBounds(frame.Bounds))return;
        if(mode==BlurFocusEditMode.Highlight)_steps[_order.SelectedIndex]=step with{Placement=frame.Bounds,Crop=crop};
        else if(step.Graphic is { } graphic)
        {
            _steps[_order.SelectedIndex]=step with{Graphic=graphic with{Bounds=frame.Bounds,Crop=crop,FollowFocus=false}};
            var previous=_loading;_loading=true;_follow.IsChecked=false;_loading=previous;
        }
        UpdatePreview();
    }
}
