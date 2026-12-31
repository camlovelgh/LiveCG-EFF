using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LiveCG.Core;

namespace LiveCG.App;
public partial class MainWindow
{
    private double _layerPanelHeight=136,_rightPanelWidth=335,_leftPanelWidth=280;
    private bool _panelLayoutBusy,_panelDragging;
    private Point _layerDragStart;private EffectRegion? _layerDragSource,_layerMenuTarget;
    private ListBoxItem? _layerDropItem;
    public double PreferredLayerHeight=>_layerPanelHeight;
    public double PreferredRightWidth=>_rightPanelWidth;
    public double PreferredLeftWidth=>_leftPanelWidth;
    public double PreferredTimelineHeight=>_timelineHeight;
    private static T? Ancestor<T>(DependencyObject? item) where T:DependencyObject
    {while(item is not null){if(item is T result)return result;item=item is Visual?VisualTreeHelper.GetParent(item):LogicalTreeHelper.GetParent(item);}return null;}
    private static T? Child<T>(DependencyObject item,string name) where T:FrameworkElement
    {for(var i=0;i<VisualTreeHelper.GetChildrenCount(item);i++){var c=VisualTreeHelper.GetChild(item,i);if(c is T t&&t.Name==name)return t;if(Child<T>(c,name) is { } nested)return nested;}return null;}
    private ContextMenu CreateLayerContextMenu()
    {
        var menu=new ContextMenu();
        void Item(string text,Action<EffectRegion> action){var m=new MenuItem{Header=text};m.Click+=(_,_)=>{if(_layerMenuTarget is { } r&&!_busy)action(r);};menu.Items.Add(m);}
        MenuItem Command(string label,RoutedEventHandler action)
        {var entry=new MenuItem{Header=label};entry.Click+=action;menu.Items.Add(entry);return entry;}
        var quickAdjust=Command("빠른 조정 / 세부 속성 열기",(_,_)=>OpenQuickAndDetails());
        menu.Items.Add(new Separator());
        Item("이름 변경  F2",BeginLayerRename);Item("표시 / 숨김",ToggleLayer);Item("위치 잠금 / 해제",ToggleLayerLock);
        Item("위로 이동",r=>MoveLayer(r,-1));Item("아래로 이동",r=>MoveLayer(r,1));menu.Items.Add(new Separator());
        var copy=Command("선택 레이어 복사  Ctrl+C",CopyLayersClick);
        var paste=Command("레이어 붙여넣기  Ctrl+V",PasteLayersClick);
        var group=Command("그룹 묶기  Ctrl+G",GroupLayersClick);
        var ungroup=Command("그룹 해제  Ctrl+Shift+G",(_,_)=>UngroupSelectedGroup());
        menu.Items.Add(new Separator());
        var duplicate=Command("선택 레이어 복제",DuplicateRegion);
        var delete=Command("선택 레이어 삭제",DeleteRegion);
        var applyBatch=Command("선택 파일에 일괄 적용",ApplyRegions);
        menu.Opened+=(_,_)=>
        {
            var count=SelectedRegions().Count;
            quickAdjust.IsEnabled=!_busy&&_clip is not null;
            copy.IsEnabled=duplicate.IsEnabled=delete.IsEnabled=!_busy&&count>0;
            paste.IsEnabled=!_busy&&_current is not null&&_regionClipboard is not null;
            group.IsEnabled=!_busy&&count>1;
            ungroup.IsEnabled=!_busy&&ActiveLayerGroup() is not null;
            applyBatch.IsEnabled=!_busy&&_current is not null&&SelectedJobs().Any(j=>j!=_current);
        };
        return menu;
    }
    private void OpenLayerMenuClick(object sender,RoutedEventArgs e)
    {
        if(_busy||RegionList?.ContextMenu is not { } menu)return;
        _layerMenuTarget=_region;
        menu.PlacementTarget=sender as UIElement??RegionList;
        menu.IsOpen=true;
    }
    private void InitializeLayerPanel()
    {
        EditorGrid.SizeChanged+=(_,_)=>{ApplyPanelSizes();OutputSettingsScroll.MaxHeight=Math.Clamp(EditorGrid.ActualHeight*.52,280,430);};
        RegionList.ContextMenu=CreateLayerContextMenu();
        RegionList.PreviewMouseRightButtonDown+=(_,e)=>
        {
            var item=Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            _layerMenuTarget=item?.DataContext as EffectRegion??_region;
            if(_layerMenuTarget is { } target&&!RegionList.SelectedItems.Contains(target))SelectRegion(target);
        };
        RegionList.DragLeave+=(_,_)=>ClearLayerDropGuide();
        Preview.ContextMenu=CreateLayerContextMenu();
        Preview.PreviewMouseRightButtonDown+=(_,e)=>
        {
            if(Preview.IsGestureActive)return;
            var hit=Preview.RegionAtScreen(e.GetPosition(Preview));
            _layerMenuTarget=hit??_region;
            if(hit is not null&&!RegionList.SelectedItems.Contains(hit))SelectRegion(hit);
        };
        Preview.ContextMenuOpening+=(_,e)=>
        {
            if(Preview.IsGestureActive||_current is null)e.Handled=true;
        };
    }
    public List<EffectRegion> SelectedRegions()
    {
        if(_current is null)return [];
        var selected=RegionList.SelectedItems.Cast<EffectRegion>().Select(r=>r.Id).ToHashSet();
        if(selected.Count==0&&_region is not null)selected.Add(_region.Id);
        return _current.Regions.Where(r=>selected.Contains(r.Id)).ToList();
    }
    public void SelectRegionsInPanel(IReadOnlyList<EffectRegion> regions)
    {
        var visible=regions.Where(r=>RegionList.Items.Contains(r)).ToList();
        if(visible.Count==0){SelectRegion(null);return;}
        SelectRegion(visible[0]);
        var prior=_loading;_loading=true;
        foreach(var region in visible.Skip(1))RegionList.SelectedItems.Add(region);
        _loading=prior;
        UpdateSelectionLabel();
    }
    private void UpdateLayerActions()
    {
        if(CopyLayersButton is null)return;
        CopyLayersButton.IsEnabled=!_busy&&_region is not null;
        PasteLayersButton.IsEnabled=!_busy&&_current is not null&&_regionClipboard is not null;
        GroupLayersButton.IsEnabled=!_busy&&RegionList.SelectedItems.Count>1;
    }
    private static List<EffectRegion> CloneLayerSelection(IReadOnlyList<EffectRegion> source)
    {
        var copies=LayerGraph.Copy(source);
        var instances=new Dictionary<Guid,Guid>();var sequences=new Dictionary<Guid,Guid>();
        foreach(var clip in copies.SelectMany(r=>r.Clips))
        {
            if(clip.AssetInstanceId is { } instance){if(!instances.TryGetValue(instance,out var id))instances[instance]=id=Guid.NewGuid();clip.AssetInstanceId=id;}
            if(clip.SequenceId is { } sequence){if(!sequences.TryGetValue(sequence,out var id))sequences[sequence]=id=Guid.NewGuid();clip.SequenceId=id;}
        }
        return copies;
    }
    private bool IsFocusLayer(EffectRegion r)=>_current?.BlurFocus is { } focus&&(focus.BackgroundId==r.Id||focus.Steps.Any(s=>s.RegionId==r.Id));
    private EffectRegion? ActiveLayerGroup()=>_region is { Role:RegionRole.Group } group?group:_current?.Regions.FirstOrDefault(r=>r.Role==RegionRole.Group&&r.Id==_region?.ParentId);
    public EffectRegion? GroupSelectedLayers()
    {
        if(_busy||_current is null||!CommitClip(true)||!CommitRegion(true)||!CommitMask(true))return null;
        var layers=_current.Regions;
        var selected=SelectedRegions();
        if(selected.Count<2){Notify("Ctrl 또는 Shift로 레이어를 2개 이상 선택하세요.");return null;}
        var groups=selected.Where(r=>r.Role==RegionRole.Group).ToHashSet();
        if(groups.Any(r=>r.Clips.Count>0||r.Masks.Count>0||!r.Enabled||IsFocusLayer(r)))
        {Notify("효과, 마스크 또는 방송 강조를 가진 그룹은 유지됩니다. 묶을 개별 레이어를 선택하세요.");return null;}
        var groupIds=groups.Select(g=>g.Id).ToHashSet();
        var members=layers.Where(r=>!groups.Contains(r)&&(selected.Contains(r)||r.ParentId is { } parent&&groupIds.Contains(parent))).ToList();
        if(members.Count<2||layers.Count-groups.Count+1>100){Notify("최소 2개 레이어가 필요하며 파일당 최대 100개입니다.");return null;}
        StopPlayback();Preview.CancelGesture();TimelineEditor.CancelGesture();
        var left=Math.Max(0,members.Min(r=>r.Bounds.X)-.02);var top=Math.Max(0,members.Min(r=>r.Bounds.Y)-.02);
        var right=Math.Min(1,members.Max(r=>r.Bounds.X+r.Bounds.Width)+.02);var bottom=Math.Min(1,members.Max(r=>r.Bounds.Y+r.Bounds.Height)+.02);
        var group=new EffectRegion{Name=$"그룹 {layers.Count(r=>r.Role==RegionRole.Group)+1}",Role=RegionRole.Group,Bounds=new NormalizedRect(left,top,right-left,bottom-top).Clamp(),ContentOnly=false,CutoutEnabled=false};
        var position=layers.TakeWhile(r=>!selected.Contains(r)).Count(r=>!members.Contains(r));
        layers.RemoveAll(groups.Contains);
        foreach(var member in members){member.Role=RegionRole.EffectArea;member.ParentId=group.Id;}
        layers.Insert(position,group);
        LayerGraph.Validate(layers);
        FinishLayerChange([group]);
        Notify($"레이어 {members.Count}개를 {group.Name}으로 묶었습니다.");
        return group;
    }
    public int UngroupSelectedGroup()
    {
        if(_busy||_current is null||ActiveLayerGroup() is not { } group||!CommitClip(true)||!CommitRegion(true)||!CommitMask(true))return 0;
        StopPlayback();Preview.CancelGesture();TimelineEditor.CancelGesture();
        var children=_current.Regions.Where(r=>r.ParentId==group.Id).ToList();
        var index=_current.Regions.IndexOf(group);
        _current.Regions.RemoveAll(children.Contains);
        var keepGroup=group.Clips.Count>0||group.Masks.Count>0||IsFocusLayer(group)||children.Count==0;
        if(keepGroup){group.Role=RegionRole.Object;group.Collapsed=false;index++;}else _current.Regions.Remove(group);
        foreach(var child in children){child.Role=RegionRole.Object;child.ParentId=null;child.Enabled&=group.Enabled;}
        _current.Regions.InsertRange(Math.Min(index,_current.Regions.Count),children);
        LayerGraph.Validate(_current.Regions);
        FinishLayerChange(children.Count>0?children:[group]);
        Notify("그룹을 해제했습니다.");
        return Math.Max(1,children.Count);
    }
    private void FinishLayerChange(IReadOnlyList<EffectRegion> selection)
    {ClearMaskSelection();RefreshRegionList();SelectRegionsInPanel(selection);RefreshTimeline();MarkEdited();}
    private void CopyLayersClick(object sender,RoutedEventArgs e)=>CopySelectedRegion();
    private void PasteLayersClick(object sender,RoutedEventArgs e)=>PasteCopiedRegion();
    private void GroupLayersClick(object sender,RoutedEventArgs e)=>GroupSelectedLayers();
    private void UngroupLayersClick(object sender,RoutedEventArgs e)=>UngroupSelectedGroup();
    public void SetLayerPanelSize(double height,double width,bool save=false)
    {
        if(!double.IsFinite(height+width))return;_layerPanelHeight=Math.Clamp(height,110,480);_rightPanelWidth=Math.Clamp(width,280,700);ApplyPanelSizes();if(save)SaveWorkspace();
    }
    public void SetEditorPaneSizes(double leftWidth,double rightWidth,double timelineHeight,bool save=false)
    {
        if(!double.IsFinite(leftWidth+rightWidth+timelineHeight))return;
        _leftPanelWidth=Math.Clamp(leftWidth,220,520);
        _rightPanelWidth=Math.Clamp(rightWidth,280,700);
        _timelineHeight=Math.Clamp(timelineHeight,180,700);
        ApplyPanelSizes();
        if(save)SaveWorkspace();
    }
    private void ApplyPanelSizes()
    {
        if(_panelLayoutBusy||_panelDragging)return;
        _panelLayoutBusy=true;
        try
        {
            if(PropertiesLayout is not null&&PropertiesLayout.ActualHeight>0)
            {
                var head=PropertiesLayout.RowDefinitions[0].ActualHeight;
                var footer=PropertiesLayout.RowDefinitions[4].ActualHeight;
                var maxHeight=Math.Max(110,Math.Min(340,PropertiesLayout.ActualHeight-head-footer-166));
                var nextHeight=Math.Min(_layerPanelHeight,maxHeight);
                if(Math.Abs(LayerPanelRow.Height.Value-nextHeight)>0.5)LayerPanelRow.Height=new GridLength(nextHeight);
                UpdatePropertiesResponsiveLayout();
            }
            if(EditorGrid is not null&&EditorGrid.ActualWidth>0)
            {
                const double leftMin=220,leftCap=520,centerMin=300,rightMin=280,rightCap=700;
                if(_effectsWindow is not null)
                {
                    var maxLeft=Math.Clamp(EditorGrid.ActualWidth-10-centerMin,leftMin,leftCap);
                    var left=Math.Clamp(_leftPanelWidth,leftMin,maxLeft);
                    EditorGrid.ColumnDefinitions[0].MinWidth=leftMin;
                    EditorGrid.ColumnDefinitions[0].MaxWidth=maxLeft;
                    EditorGrid.ColumnDefinitions[0].Width=new GridLength(left);
                }
                else
                {
                    var budget=Math.Max(leftMin+rightMin,EditorGrid.ActualWidth-20-centerMin);
                    var left=Math.Clamp(_leftPanelWidth,leftMin,leftCap);
                    var right=Math.Clamp(_rightPanelWidth,rightMin,rightCap);
                    if(left+right>budget)
                    {
                        var extraLeft=left-leftMin;
                        var extraRight=right-rightMin;
                        var extraTotal=extraLeft+extraRight;
                        var allowedExtra=Math.Max(0,budget-leftMin-rightMin);
                        if(extraTotal>0)
                        {
                            left=leftMin+extraLeft*(allowedExtra/extraTotal);
                            right=rightMin+extraRight*(allowedExtra/extraTotal);
                        }
                        else
                        {
                            left=leftMin;
                            right=rightMin;
                        }
                    }
                    var maxLeft=Math.Clamp(EditorGrid.ActualWidth-20-centerMin-right,leftMin,leftCap);
                    var maxRight=Math.Clamp(EditorGrid.ActualWidth-20-centerMin-left,rightMin,rightCap);
                    EditorGrid.ColumnDefinitions[0].MinWidth=leftMin;
                    EditorGrid.ColumnDefinitions[0].MaxWidth=maxLeft;
                    EditorGrid.ColumnDefinitions[0].Width=new GridLength(left);
                    EditorGrid.ColumnDefinitions[4].MinWidth=rightMin;
                    EditorGrid.ColumnDefinitions[4].MaxWidth=maxRight;
                    EditorGrid.ColumnDefinitions[4].Width=new GridLength(right);
                }
            }
            if(EditorGrid is not null&&EditorGrid.ActualHeight>0)
            {
                if(_previewWindow is not null)
                {
                    EditorGrid.RowDefinitions[0].MinHeight=0;
                    EditorGrid.RowDefinitions[0].Height=new GridLength(0);
                    EditorGrid.RowDefinitions[1].Height=new GridLength(0);
                    EditorGrid.RowDefinitions[2].MinHeight=_focusMode?0:180;
                    EditorGrid.RowDefinitions[2].MaxHeight=double.PositiveInfinity;
                    EditorGrid.RowDefinitions[2].Height=_focusMode?new GridLength(0):new GridLength(1,GridUnitType.Star);
                }
                else if(_focusMode)
                {
                    EditorGrid.RowDefinitions[0].MinHeight=180;
                    EditorGrid.RowDefinitions[0].Height=new GridLength(1,GridUnitType.Star);
                    EditorGrid.RowDefinitions[1].Height=new GridLength(0);
                    EditorGrid.RowDefinitions[2].MinHeight=0;
                    EditorGrid.RowDefinitions[2].MaxHeight=double.PositiveInfinity;
                    EditorGrid.RowDefinitions[2].Height=new GridLength(0);
                }
                else
                {
                    var previewMin=Math.Min(200,Math.Max(120,EditorGrid.ActualHeight-7-180));
                    var maxTimeline=Math.Max(180,Math.Min(700,EditorGrid.ActualHeight-7-previewMin));
                    EditorGrid.RowDefinitions[0].MinHeight=previewMin;
                    EditorGrid.RowDefinitions[0].Height=new GridLength(1,GridUnitType.Star);
                    EditorGrid.RowDefinitions[1].Height=new GridLength(7);
                    EditorGrid.RowDefinitions[2].MinHeight=180;
                    EditorGrid.RowDefinitions[2].MaxHeight=maxTimeline;
                    EditorGrid.RowDefinitions[2].Height=new GridLength(Math.Clamp(_timelineHeight,180,maxTimeline));
                }
            }
        }finally{_panelLayoutBusy=false;}
    }
    private void UpdatePropertiesResponsiveLayout()
    {
        if (PropertiesLayout is null) return;
        var width = PropertiesLayout.ActualWidth;
        if (width <= 0) return;
        var columns = width < 260 ? 2 : width < 460 ? 3 : width < 640 ? 4 : width < 820 ? 5 : 6;
        if (EffectsGrid is not null && EffectsGrid.Columns != columns) EffectsGrid.Columns = columns;
        if (NewEffectsGrid is not null && NewEffectsGrid.Columns != columns) NewEffectsGrid.Columns = columns;
        var quickCols = width >= 780 ? 3 : 1;
        if (QuickSlidersGrid is not null && QuickSlidersGrid.Columns != quickCols) QuickSlidersGrid.Columns = quickCols;
    }
    private void PropertiesLayoutChanged(object sender,SizeChangedEventArgs e)=>ApplyPanelSizes();
    private void PanelResizeStarted(object sender,DragStartedEventArgs e){ApplyPanelSizes();_panelDragging=true;}
    private void LayerHeightChanged(object sender,DragCompletedEventArgs e)
    {_panelDragging=false;if(!e.Canceled&&LayerPanelRow.ActualHeight>0)_layerPanelHeight=Math.Clamp(LayerPanelRow.ActualHeight,110,480);ApplyPanelSizes();SaveWorkspace();}
    private void LeftWidthChanged(object sender,DragCompletedEventArgs e)
    {_panelDragging=false;if(!e.Canceled&&EditorGrid.ColumnDefinitions[0].ActualWidth>0)_leftPanelWidth=Math.Clamp(EditorGrid.ColumnDefinitions[0].ActualWidth,220,520);ApplyPanelSizes();SaveWorkspace();}
    private void EffectsWidthChanged(object sender,DragCompletedEventArgs e)
    {_panelDragging=false;if(!e.Canceled&&EditorGrid.ColumnDefinitions[4].ActualWidth>0)_rightPanelWidth=Math.Clamp(EditorGrid.ColumnDefinitions[4].ActualWidth,280,700);ApplyPanelSizes();SaveWorkspace();}
    private void LeftSplitterDoubleClick(object sender,MouseButtonEventArgs e)
    {if(sender is Thumb { IsDragging:true } t)t.CancelDrag();_panelDragging=false;_leftPanelWidth=280;ApplyPanelSizes();SaveWorkspace();e.Handled=true;}
    private void EffectsSplitterDoubleClick(object sender,MouseButtonEventArgs e)
    {if(sender is Thumb { IsDragging:true } t)t.CancelDrag();_panelDragging=false;_rightPanelWidth=335;ApplyPanelSizes();SaveWorkspace();e.Handled=true;}
    private void TimelineSplitterDoubleClick(object sender,MouseButtonEventArgs e)
    {if(_focusMode||_previewWindow is not null)return;if(sender is Thumb { IsDragging:true } t)t.CancelDrag();_panelDragging=false;_timelineHeight=245;ApplyPanelSizes();SaveWorkspace();e.Handled=true;}
    private void LayerSplitterDoubleClick(object sender,MouseButtonEventArgs e)
    {if(sender is Thumb { IsDragging:true } t)t.CancelDrag();_panelDragging=false;_layerPanelHeight=136;ApplyPanelSizes();SaveWorkspace();e.Handled=true;}
    private void TimelineScrollChanged(object sender,ScrollChangedEventArgs e){if(Math.Abs(e.ViewportWidthChange)>.1)TimelineEditor?.Refresh();}
    private void CloseAreaDetails(object sender,RoutedEventArgs e)=>AreaDetailsPopup.IsOpen=false;
    private void ToolbarMouseWheel(object sender,MouseWheelEventArgs e)
    {if(sender is ScrollViewer scroll){scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset-e.Delta);e.Handled=true;}}
    private void ScrollToolbarLeft(object sender,RoutedEventArgs e){if(sender is FrameworkElement {Tag:string name}&&FindName(name) is ScrollViewer scroll)scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset-220);}
    private void ScrollToolbarRight(object sender,RoutedEventArgs e){if(sender is FrameworkElement {Tag:string name}&&FindName(name) is ScrollViewer scroll)scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset+220);}
    private void LayerEyeClick(object sender,RoutedEventArgs e){if(sender is FrameworkElement{DataContext:EffectRegion r})ToggleLayer(r);e.Handled=true;}
    private void LayerLockClick(object sender,RoutedEventArgs e){if(sender is FrameworkElement{DataContext:EffectRegion r})ToggleLayerLock(r);e.Handled=true;}
    private void LayerFoldClick(object sender,RoutedEventArgs e){if(!_busy&&sender is FrameworkElement{DataContext:EffectRegion{Role:RegionRole.Group} r})ToggleCollapse(r);e.Handled=true;}
    public void ToggleLayerLock(EffectRegion r)
    {
        if(_busy||_current is null||!_current.Regions.Contains(r))return;Preview.CancelGesture();r.Locked=!r.Locked;
        if(_region?.Id==r.Id){var old=_loading;_loading=true;RegionLockCheck.IsChecked=r.Locked;_loading=old;}
        RefreshRegionList();Preview.InvalidateVisual();TimelineEditor.InvalidateVisual();MarkEdited();
    }
    public void RenameLayer(EffectRegion r,string name)
    {
        if(_busy||_current is null||!_current.Regions.Contains(r))return;name=name.Trim();if(name.Length==0||name==r.Name)return;
        r.Name=name.Length>100?name[..100]:name;if(_region?.Id==r.Id){var old=_loading;_loading=true;RegionNameBox.Text=r.Name;_loading=old;}
        RefreshRegionList();LoadContextLabels();UpdateSelectionLabel();Preview.InvalidateVisual();TimelineEditor.InvalidateVisual();MarkEdited();
    }
    public void BeginLayerRename(EffectRegion r)
    {
        if(_busy)return;_layerDragSource=null;RegionList.ScrollIntoView(r);RegionList.UpdateLayout();
        if(RegionList.ItemContainerGenerator.ContainerFromItem(r) is ListBoxItem item&&Child<TextBox>(item,"LayerNameEditor") is { } editor)
        {if(Child<StackPanel>(item,"LayerNameDisplay") is { } display)display.Visibility=Visibility.Collapsed;editor.Text=r.Name;editor.Visibility=Visibility.Visible;editor.Focus();editor.SelectAll();}
    }
    private void LayerNameDoubleClick(object sender,MouseButtonEventArgs e){if(e.ClickCount>=2&&sender is FrameworkElement{DataContext:EffectRegion r}){BeginLayerRename(r);e.Handled=true;}}
    private void FinishLayerRename(TextBox editor,bool commit)
    {
        if(editor.Visibility!=Visibility.Visible)return;var region=editor.DataContext as EffectRegion;var name=editor.Text;editor.Visibility=Visibility.Collapsed;
        if(Ancestor<ListBoxItem>(editor) is { } item&&Child<StackPanel>(item,"LayerNameDisplay") is { } display)display.Visibility=Visibility.Visible;
        if(commit&&region is not null)RenameLayer(region,name);
    }
    private void LayerNameLostFocus(object sender,KeyboardFocusChangedEventArgs e){if(sender is TextBox editor)FinishLayerRename(editor,true);}
    private void LayerNameKeyDown(object sender,KeyEventArgs e){if(sender is TextBox editor&&e.Key is Key.Enter or Key.Escape){FinishLayerRename(editor,e.Key==Key.Enter);RegionList.Focus();e.Handled=true;}}
    private void LayerListKeyDown(object sender,KeyEventArgs e)
    {if(e.Key==Key.F2&&RegionList.SelectedItem is EffectRegion r&&!IsTextEditing(e.OriginalSource as DependencyObject)){BeginLayerRename(r);e.Handled=true;}}
    private void LayerPointerDown(object sender,MouseButtonEventArgs e)
    {if(Ancestor<ButtonBase>(e.OriginalSource as DependencyObject) is not null||Ancestor<TextBox>(e.OriginalSource as DependencyObject) is not null){_layerDragSource=null;return;}_layerDragStart=e.GetPosition(RegionList);_layerDragSource=Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as EffectRegion;}
    private void LayerPointerMove(object sender,MouseEventArgs e)
    {
        if(_busy||e.LeftButton!=MouseButtonState.Pressed||_layerDragSource is null)return;var p=e.GetPosition(RegionList);
        if(Math.Abs(p.X-_layerDragStart.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(p.Y-_layerDragStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
        var source=_layerDragSource;_layerDragSource=null;var data=new DataObject("LiveCG.Layer",source.Id.ToString());try{DragDrop.DoDragDrop(RegionList,data,DragDropEffects.Move);}finally{ClearLayerDropGuide();}
    }
    private bool TryLayerDrop(DragEventArgs e,out EffectRegion? source,out EffectRegion? target,out ListBoxItem? item)
    {
        source=null;item=Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);target=item?.DataContext as EffectRegion;
        if(_busy||_current is null||!e.Data.GetDataPresent("LiveCG.Layer")||!Guid.TryParse(e.Data.GetData("LiveCG.Layer")?.ToString(),out var id))return false;
        source=_current.Regions.FirstOrDefault(r=>r.Id==id);return source is not null&&target is not null&&source.Id!=target.Id&&source.ParentId==target.ParentId;
    }
    private void LayerDragOver(object sender,DragEventArgs e)
    {
        if(!e.Data.GetDataPresent("LiveCG.Layer"))return;ClearLayerDropGuide();e.Effects=DragDropEffects.None;
        if(TryLayerDrop(e,out _,out _,out var item)&&item is not null)
        {_layerDropItem=item;item.BorderBrush=Brushes.Aquamarine;item.BorderThickness=e.GetPosition(item).Y<item.ActualHeight/2?new Thickness(0,2,0,0):new Thickness(0,0,0,2);e.Effects=DragDropEffects.Move;
            if(Ancestor<ScrollViewer>(item) is { } scroll){var y=e.GetPosition(scroll).Y;if(y<24)scroll.LineUp();else if(y>scroll.ActualHeight-24)scroll.LineDown();}}
        e.Handled=true;
    }
    private void LayerDrop(object sender,DragEventArgs e)
    {if(!e.Data.GetDataPresent("LiveCG.Layer"))return;if(TryLayerDrop(e,out var source,out var target,out var item)&&item is not null)DropLayerAt(source!,target!,e.GetPosition(item).Y>=item.ActualHeight/2);ClearLayerDropGuide();e.Handled=true;}
    public bool DropLayerAt(EffectRegion source,EffectRegion target,bool after)
    {
        if(_busy||_current is null||source.Id==target.Id||source.ParentId!=target.ParentId)return false;
        var siblings=_current.Regions.Where(r=>r.ParentId==source.ParentId).ToList();var from=siblings.IndexOf(source);var to=siblings.IndexOf(target);if(from<0||to<0)return false;
        var next=to+(after?1:0)-(from<to?1:0);if(next==from)return false;MoveLayer(source,next-from);return true;
    }
    private void ClearLayerDropGuide(){if(_layerDropItem is not null){_layerDropItem.ClearValue(Control.BorderBrushProperty);_layerDropItem.ClearValue(Control.BorderThicknessProperty);_layerDropItem=null;}}
}
