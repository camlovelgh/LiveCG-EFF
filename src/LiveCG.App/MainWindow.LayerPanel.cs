using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LiveCG.Core;

namespace LiveCG.App;
public partial class MainWindow
{
    private sealed record LayerClipboard(string Label,string SourcePath,Guid? SourceBroadcastId,List<EffectRegion> Regions,PlaybackSections? Playback,BlurFocus? BlurFocus,bool IsFullJob);
    private LayerClipboard? _layerClipboard;
    private double _layerPanelHeight=240,_rightPanelWidth=335,_leftPanelWidth=280;
    private bool _panelLayoutBusy,_panelDragging;
    private Point _layerDragStart;private EffectRegion? _layerDragSource,_layerMenuTarget;
    private ListBoxItem? _layerDropItem;
    public bool HasLayerClipboard=>_layerClipboard is { Regions.Count:>0 }||_layerClipboard?.BlurFocus is not null;
    public double PreferredLayerHeight=>_layerPanelHeight;
    public double PreferredRightWidth=>_rightPanelWidth;
    public double PreferredLeftWidth=>_leftPanelWidth;
    public double PreferredTimelineHeight=>_timelineHeight;
    private static T? Ancestor<T>(DependencyObject? item) where T:DependencyObject
    {while(item is not null){if(item is T result)return result;item=item is Visual?VisualTreeHelper.GetParent(item):LogicalTreeHelper.GetParent(item);}return null;}
    private static T? Child<T>(DependencyObject item,string name) where T:FrameworkElement
    {for(var i=0;i<VisualTreeHelper.GetChildrenCount(item);i++){var c=VisualTreeHelper.GetChild(item,i);if(c is T t&&t.Name==name)return t;if(Child<T>(c,name) is { } nested)return nested;}return null;}
    private void InitializeLayerPanel()
    {
        EditorGrid.SizeChanged+=(_,_)=>{ApplyPanelSizes();OutputSettingsScroll.MaxHeight=Math.Clamp(EditorGrid.ActualHeight*.52,280,430);};
        var menu=new ContextMenu();
        void Item(string text,Action<EffectRegion> action){var m=new MenuItem{Header=text};m.Click+=(_,_)=>{if(_layerMenuTarget is { } r&&!_busy)action(r);};menu.Items.Add(m);}
        Item("이름 변경  F2",BeginLayerRename);Item("표시 / 숨김",ToggleLayer);Item("위치 잠금 / 해제",ToggleLayerLock);
        Item("위로 이동",r=>MoveLayer(r,-1));Item("아래로 이동",r=>MoveLayer(r,1));menu.Items.Add(new Separator());
        var copyLayersItem=new MenuItem{Header="선택 레이어·효과 복사  Ctrl+C"};copyLayersItem.Click+=(_,_)=>CopySelectedLayers();menu.Items.Add(copyLayersItem);
        var pasteLayersItem=new MenuItem{Header="레이어·효과 붙여넣기  Ctrl+V"};pasteLayersItem.Click+=(_,_)=>PasteLayers();menu.Items.Add(pasteLayersItem);
        var groupLayersItem=new MenuItem{Header="선택 레이어 그룹 묶기  Ctrl+G"};groupLayersItem.Click+=(_,_)=>GroupSelectedLayers();menu.Items.Add(groupLayersItem);
        var ungroupLayersItem=new MenuItem{Header="그룹 해제 (개별 레이어로)  Ctrl+Shift+G"};ungroupLayersItem.Click+=(_,_)=>UngroupSelectedGroup();menu.Items.Add(ungroupLayersItem);
        menu.Items.Add(new Separator());
        Item("복제",r=>{SelectRegion(r);DuplicateRegion(this,new RoutedEventArgs());});Item("삭제",r=>{SelectRegion(r);DeleteRegion(this,new RoutedEventArgs());});
        menu.Opened+=(_,_)=>
        {
            var selCount=SelectedRegions().Count;
            copyLayersItem.Header=selCount>1?$"선택한 {selCount}개 레이어·효과 복사  Ctrl+C":"선택 레이어·효과 복사  Ctrl+C";
            copyLayersItem.IsEnabled=!_busy&&selCount>0;
            pasteLayersItem.IsEnabled=!_busy&&_current is not null&&HasLayerClipboard;
            groupLayersItem.Header=selCount>1?$"선택한 {selCount}개 레이어 그룹 묶기  Ctrl+G":"선택 레이어 그룹 묶기  Ctrl+G";
            groupLayersItem.IsEnabled=!_busy&&selCount>=2;
            ungroupLayersItem.IsEnabled=!_busy&&(_region?.Role==RegionRole.Group||_region?.ParentId is not null);
        };
        RegionList.ContextMenu=menu;
        RegionList.PreviewMouseRightButtonDown+=(_,e)=>
        {
            var item=Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            _layerMenuTarget=item?.DataContext as EffectRegion??_region;
            if(_layerMenuTarget is not null)
                SelectRegion(_layerMenuTarget,preserveMultiSelection:RegionList.SelectedItems.Count>1&&RegionList.SelectedItems.Contains(_layerMenuTarget));
        };
        RegionList.DragLeave+=(_,_)=>ClearLayerDropGuide();
    }
    public List<EffectRegion> SelectedRegions()
    {
        if(_current is null)return [];
        var set=RegionList.SelectedItems.Cast<EffectRegion>().Where(r=>_current.Regions.Contains(r)).ToHashSet();
        if(set.Count==0&&_region is not null&&_current.Regions.Contains(_region))set.Add(_region);
        return _current.Regions.Where(set.Contains).ToList();
    }
    public void SelectRegionsInPanel(IReadOnlyList<EffectRegion>? regions)
    {
        var list=regions?.Where(r=>_current?.Regions.Contains(r)==true).ToList()??[];
        if(list.Count==0){SelectRegion(_current?.Regions.FirstOrDefault());return;}
        SelectRegion(list[0]);
        if(list.Count>1)
        {
            var prior=_loading;_loading=true;
            RegionList.SelectedItems.Clear();
            foreach(var r in list)if(RegionList.Items.Contains(r))RegionList.SelectedItems.Add(r);
            _loading=prior;
            UpdateSelectionLabel();
        }
    }
    private static List<EffectRegion> CopyRegionsForTarget(IReadOnlyList<EffectRegion> source,string sourceOriginPath,string targetSourcePath,out Dictionary<Guid,Guid> idMap)
    {
        var copies=source.Select(r=>r.Copy(true)).ToList();
        var map=source.Select((r,i)=>(r.Id,Next:copies[i].Id)).ToDictionary(x=>x.Id,x=>x.Next);
        var sameSource=string.Equals(sourceOriginPath,targetSourcePath,StringComparison.OrdinalIgnoreCase);
        var instances=new Dictionary<Guid,Guid>();
        var sequences=new Dictionary<Guid,Guid>();
        foreach(var copy in copies)
        {
            if(copy.ParentId is { } pid)copy.ParentId=map.TryGetValue(pid,out var next)?next:null;
            if(copy.Role==RegionRole.EffectArea&&copy.ParentId is null)copy.Role=RegionRole.Object;
            if(!sameSource)copy.Cutout=null;
            foreach(var clip in copy.Clips)
            {
                if(clip.AssetInstanceId is { } aid){if(!instances.TryGetValue(aid,out var nextAid))instances[aid]=nextAid=Guid.NewGuid();clip.AssetInstanceId=nextAid;}
                if(clip.SequenceId is { } sid){if(!sequences.TryGetValue(sid,out var nextSid))sequences[sid]=nextSid=Guid.NewGuid();clip.SequenceId=nextSid;}
            }
        }
        idMap=map;
        return copies;
    }
    private static BlurFocus? RemapBlurFocus(BlurFocus? focus,IReadOnlyDictionary<Guid,Guid> idMap)
    {
        if(focus is null)return null;
        var bgId=Guid.Empty;
        if(!focus.WholeFrame&&!idMap.TryGetValue(focus.BackgroundId,out bgId))return null;
        var steps=new List<BlurFocusStep>();
        foreach(var step in focus.Steps)if(idMap.TryGetValue(step.RegionId,out var nextId))steps.Add(step with{RegionId=nextId});
        return steps.Count==0?null:focus with{BackgroundId=bgId,Steps=steps};
    }
    public bool CopyJobEffects(ImageJob? source=null)
    {
        if(_busy)return false;
        source??=_current;
        if(source is null){Notify("복사할 이미지를 먼저 선택하세요.");return false;}
        if(ReferenceEquals(source,_current)&&(!CommitClip(true)||!CommitRegion(true)||!CommitMask(true)))return false;
        if(source.Regions.Count==0&&source.BlurFocus is null){Notify("복사할 레이어나 효과가 없습니다.");return false;}
        _layerClipboard=new(source.FileName,source.SourcePath,source.BroadcastId,LayerGraph.Copy(source.Regions,false),source.Playback with{},source.BlurFocus?.Copy(),true);
        Notify($"전체 복사 완료 ({source.FileName}) · 레이어 {source.Regions.Count}개 / 효과 {source.Regions.Sum(r=>r.Clips.Count)}개");
        return true;
    }
    public int PasteJobEffects(IReadOnlyList<ImageJob>? explicitTargets=null,bool append=false)
    {
        if(_busy)return 0;
        if(!HasLayerClipboard||_layerClipboard is null){Notify("먼저 이미지나 레이어의 효과를 복사하세요.");return 0;}
        if(_current is not null&&(!CommitClip(true)||!CommitRegion(true)||!CommitMask(true)))return 0;
        var targets=(explicitTargets??SelectedJobs()).ToList();
        if(targets.Count==0&&_current is not null)targets.Add(_current);
        if(targets.Count>1&&_layerClipboard.SourceBroadcastId is { } srcId&&targets.Any(t=>t.BroadcastId!=srcId))
            targets=targets.Where(t=>t.BroadcastId!=srcId).ToList();
        if(targets.Count==0){Notify("붙여넣을 대상 이미지를 선택하세요.");return 0;}
        if(targets.Any(t=>(append?t.Regions.Count:0)+_layerClipboard.Regions.Count>100)){Notify("영역은 파일당 최대 100개입니다.");return 0;}
        StopPlayback();
        List<EffectRegion>? currentPasted=null;
        foreach(var job in targets)
        {
            var copies=CopyRegionsForTarget(_layerClipboard.Regions,_layerClipboard.SourcePath,job.SourcePath,out var idMap);
            if(append)
            {
                foreach(var r in copies)r.Locked=false;
                job.Regions.InsertRange(0,copies);
                if(!job.Playback.Enabled&&_layerClipboard.Playback?.Enabled==true)job.Playback=_layerClipboard.Playback with{};
            }
            else
            {
                job.Regions.Clear();
                job.Regions.AddRange(copies);
                if(_layerClipboard.Playback is not null)job.Playback=_layerClipboard.Playback with{};
                if(_layerClipboard.IsFullJob)job.BlurFocus=RemapBlurFocus(_layerClipboard.BlurFocus,idMap);
            }
            LayerGraph.Validate(job.Regions);
            if(ReferenceEquals(job,_current))currentPasted=copies;
        }
        if(_current is not null&&targets.Contains(_current))
        {
            var prior=_loading;_loading=true;
            Preview.SetJob(_current);
            TimelineEditor.SetJob(_current,_video);
            _loading=prior;
            RefreshRegionList();
            SelectRegionsInPanel(currentPasted);
            RefreshTimeline();
        }
        MarkEdited(true);
        Notify(append
            ?$"{targets.Count}개 이미지에 레이어 {_layerClipboard.Regions.Count}개를 추가 붙여넣었습니다."
            :$"{targets.Count}개 이미지에 레이어 {_layerClipboard.Regions.Count}개 · 효과 세트를 붙여넣었습니다.");
        return targets.Count;
    }
    public int CopySelectedLayers()
    {
        if(_busy||_current is null)return 0;
        if(!CommitClip(true)||!CommitRegion(true)||!CommitMask(true))return 0;
        var selected=SelectedRegions();
        if(selected.Count==0){Notify("복사할 레이어를 먼저 선택하세요.");return 0;}
        var includeIds=selected.Select(r=>r.Id).ToHashSet();
        foreach(var group in selected.Where(r=>r.Role==RegionRole.Group))
            foreach(var child in _current.Regions.Where(c=>c.ParentId==group.Id))
                includeIds.Add(child.Id);
        var ordered=_current.Regions.Where(r=>includeIds.Contains(r.Id)).ToList();
        _layerClipboard=new($"선택 레이어 {ordered.Count}개",_current.SourcePath,_current.BroadcastId,LayerGraph.Copy(ordered,false),null,null,false);
        Notify($"레이어 {ordered.Count}개 · 효과 {ordered.Sum(r=>r.Clips.Count)}개 복사 완료 · 다른 이미지에서도 붙여넣을 수 있습니다.");
        return ordered.Count;
    }
    public int PasteLayers(bool replaceAll=false)
    {
        if(_busy||_current is null){Notify("붙여넣을 이미지를 먼저 선택하세요.");return 0;}
        if(!HasLayerClipboard||_layerClipboard is null||_layerClipboard.Regions.Count==0){Notify("먼저 복사할 레이어를 선택해 복사하세요.");return 0;}
        if(!CommitClip(true)||!CommitRegion(true)||!CommitMask(true))return 0;
        var existingCount=replaceAll?0:_current.Regions.Count;
        if(existingCount+_layerClipboard.Regions.Count>100){Notify("영역은 파일당 최대 100개입니다.");return 0;}
        StopPlayback();
        var copies=CopyRegionsForTarget(_layerClipboard.Regions,_layerClipboard.SourcePath,_current.SourcePath,out var idMap);
        var sameImage=string.Equals(_layerClipboard.SourcePath,_current.SourcePath,StringComparison.OrdinalIgnoreCase)&&!replaceAll&&_current.Regions.Count>0;
        foreach(var r in copies)
        {
            r.Locked=false;
            if(sameImage&&r.ParentId is null&&_current.Regions.Any(existing=>existing.Name==r.Name))
                r.Name=r.Name.Length>95?r.Name[..95]+" 복사":r.Name+" 복사";
        }
        if(replaceAll)
        {
            _current.Regions.Clear();
            _current.Regions.AddRange(copies);
            if(_layerClipboard.Playback is not null)_current.Playback=_layerClipboard.Playback with{};
            if(_layerClipboard.IsFullJob)_current.BlurFocus=RemapBlurFocus(_layerClipboard.BlurFocus,idMap);
        }
        else _current.Regions.InsertRange(0,copies);
        LayerGraph.Validate(_current.Regions);
        RefreshRegionList();
        SelectRegionsInPanel(copies);
        RefreshTimeline();
        MarkEdited();
        Notify($"레이어 {copies.Count}개 · 효과 {copies.Sum(r=>r.Clips.Count)}개를 붙여넣었습니다.");
        return copies.Count;
    }
    public EffectRegion? GroupSelectedLayers()
    {
        if(_busy||_current is null)return null;
        if(!CommitClip(true)||!CommitRegion(true)||!CommitMask(true))return null;
        var selected=SelectedRegions();
        if(selected.Count<2){Notify("Ctrl 또는 Shift로 그룹으로 묶을 레이어를 2개 이상 선택하세요.");return null;}
        var before=LayerGraph.Copy(_current.Regions,false);
        try
        {
            var emptyShells=selected.Where(r=>r.Role==RegionRole.Group&&r.Clips.Count==0&&r.Masks.Count==0&&_current.Regions.Any(c=>c.ParentId==r.Id)).Select(r=>r.Id).ToHashSet();
            var memberIds=new HashSet<Guid>();
            foreach(var r in selected)
            {
                if(!emptyShells.Contains(r.Id))memberIds.Add(r.Id);
                if(r.Role==RegionRole.Group)foreach(var child in _current.Regions.Where(c=>c.ParentId==r.Id))memberIds.Add(child.Id);
            }
            var members=_current.Regions.Where(r=>memberIds.Contains(r.Id)).ToList();
            if(members.Count<2){Notify("그룹으로 묶을 유효한 레이어가 2개 이상 필요합니다.");return null;}
            if(_current.Regions.Count-emptyShells.Count+1>100){Notify("영역은 파일당 최대 100개입니다.");return null;}
            var minX=members.Min(m=>m.Bounds.X);var minY=members.Min(m=>m.Bounds.Y);
            var maxX=members.Max(m=>m.Bounds.X+m.Bounds.Width);var maxY=members.Max(m=>m.Bounds.Y+m.Bounds.Height);
            const double pad=.02;
            var left=Math.Max(0,minX-pad);var top=Math.Max(0,minY-pad);var right=Math.Min(1,maxX+pad);var bottom=Math.Min(1,maxY+pad);
            var groupIndex=_current.Regions.Count(r=>r.Role==RegionRole.Group&&!emptyShells.Contains(r.Id))+1;
            var group=new EffectRegion
            {
                Name=$"그룹 {groupIndex}",Role=RegionRole.Group,
                Bounds=new NormalizedRect(left,top,Math.Max(.02,right-left),Math.Max(.02,bottom-top)).Clamp(),
                Shape=RegionShape.Rectangle,ContentOnly=false,Cutout=null,CutoutEnabled=false,Background=BackgroundMode.Auto
            };
            var insertAt=selected.Min(r=>_current.Regions.IndexOf(r));
            var remaining=_current.Regions.Where(r=>!memberIds.Contains(r.Id)&&!emptyShells.Contains(r.Id)).ToList();
            insertAt=Math.Clamp(insertAt,0,remaining.Count);
            foreach(var m in members){m.Role=RegionRole.EffectArea;m.ParentId=group.Id;m.Collapsed=false;}
            var nextList=new List<EffectRegion>(remaining.Count+1+members.Count);
            nextList.AddRange(remaining.Take(insertAt));nextList.Add(group);nextList.AddRange(members);nextList.AddRange(remaining.Skip(insertAt));
            LayerGraph.Validate(nextList);
            Preview.CancelGesture();TimelineEditor.CancelGesture();
            _current.Regions.Clear();_current.Regions.AddRange(nextList);
            ClearMaskSelection();SelectRegion(group);RefreshRegionList();RefreshTimeline();MarkEdited();
            Notify($"레이어 {members.Count}개를 '{group.Name}'으로 묶었습니다 · 그룹 전체 효과 및 통째 복사가 가능합니다.");
            return group;
        }
        catch(Exception ex){_current.Regions.Clear();_current.Regions.AddRange(before);Notify(ex.Message);return null;}
    }
    public int UngroupSelectedGroup()
    {
        if(_busy||_current is null)return 0;
        if(!CommitClip(true)||!CommitRegion(true)||!CommitMask(true))return 0;
        var group=_region?.Role==RegionRole.Group?_region:_region?.ParentId is { } pid?_current.Regions.FirstOrDefault(r=>r.Id==pid&&r.Role==RegionRole.Group):null;
        if(group is null){Notify("해제할 그룹을 먼저 선택하세요.");return 0;}
        var children=_current.Regions.Where(r=>r.ParentId==group.Id).ToList();
        foreach(var child in children){child.Role=RegionRole.Object;child.ParentId=null;}
        if(group.Clips.Count==0&&group.Masks.Count==0&&children.Count>0)_current.Regions.Remove(group);
        else{group.Role=RegionRole.Object;group.ParentId=null;}
        LayerGraph.Validate(_current.Regions);
        ClearMaskSelection();RefreshRegionList();SelectRegionsInPanel(children.Count>0?children:[group]);RefreshTimeline();MarkEdited();
        Notify(children.Count>0?$"그룹을 해제해 {children.Count}개 개별 레이어로 분리했습니다.":"그룹 속성을 해제했습니다.");
        return Math.Max(1,children.Count);
    }
    private void CopyJobEffectsClick(object sender,RoutedEventArgs e)=>CopyJobEffects(_current);
    private void PasteJobEffectsClick(object sender,RoutedEventArgs e)=>PasteJobEffects(null,(Keyboard.Modifiers&ModifierKeys.Shift)!=0);
    private void CopyLayersClick(object sender,RoutedEventArgs e)=>CopySelectedLayers();
    private void PasteLayersClick(object sender,RoutedEventArgs e)=>PasteLayers();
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
                var maxHeight=Math.Max(110,Math.Min(480,PropertiesLayout.ActualHeight-head-206));
                LayerPanelRow.Height=new GridLength(Math.Min(_layerPanelHeight,maxHeight));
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
    {if(Ancestor<ButtonBase>(e.OriginalSource as DependencyObject) is not null||Ancestor<TextBox>(e.OriginalSource as DependencyObject) is not null||(Keyboard.Modifiers&(ModifierKeys.Control|ModifierKeys.Shift))!=ModifierKeys.None){_layerDragSource=null;return;}_layerDragStart=e.GetPosition(RegionList);_layerDragSource=Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as EffectRegion;}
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
