using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LiveCG.Core;

namespace LiveCG.App;

public partial class MainWindow
{
    private sealed record FavoriteEntry(string Name, EffectKind? Kind=null, EffectAsset? Asset=null, bool Bundled=false);
    private sealed record FavoriteChoice(FavoriteEntry Entry, bool Added);
    private EffectFavorites _favorites=new([],[]);
    private static string FavoritesPath=>Path.Combine(DocumentStore.DataDirectory,"favorite-effects.json");

    private void LoadFavoriteSettings()
    {
        if(!File.Exists(FavoritesPath))return;
        try
        {
            _favorites=DocumentStore.Load<EffectFavorites>(FavoritesPath);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Notify("즐겨찾기를 읽지 못했습니다 · "+ex.Message);
        }
    }

    private bool IsFavorite(FavoriteEntry entry)
    {
        if(entry.Kind is { } kind)return _favorites.Effects.Contains(kind);
        if(entry.Asset is not { } asset)return false;
        return entry.Bundled?_favorites.Presets.Contains(asset.Id):
            _assets.Any(item=>item.Id==asset.Id&&item.Favorite);
    }

    private void RefreshFavorites()
    {
        var activeBuiltins = EffectCatalogStore.ListActiveBuiltinKinds();
        var catalog=_thumbnails.Where(item=>activeBuiltins.Contains(item.Kind)).Select(item=>new FavoriteEntry(ProductInfo.EffectName(item.Kind),Kind:item.Kind))
            .Concat(_bundledEffects.Select(asset=>new FavoriteEntry(asset.Name+" · 프리셋",Asset:asset,Bundled:true)))
            .Concat(_assets.Select(asset=>new FavoriteEntry(asset.Name,Asset:asset)))
            .ToList();
        var saved=catalog.Where(IsFavorite).ToList();
        FavoriteChoices.ItemsSource=catalog.Select(entry=>new FavoriteChoice(entry,IsFavorite(entry))).ToList();
        var previous = FavoriteList.SelectedItem as FavoriteEntry;
        FavoriteList.ItemsSource=saved;
        if (previous is not null)
            FavoriteList.SelectedItem = saved.FirstOrDefault(entry => entry.Kind == previous.Kind &&
                entry.Bundled == previous.Bundled && entry.Asset?.Id == previous.Asset?.Id);
        FavoriteEmpty.Visibility=saved.Count==0?Visibility.Visible:Visibility.Collapsed;
    }

    private void SetFavorite(FavoriteEntry entry,bool add)
    {
        if(_busy){RefreshFavorites();return;}
        try
        {
            if(entry.Asset is { } personal&&!entry.Bundled)
            {
                var previous=personal.Favorite;
                personal.Favorite=add;
                try{AssetStore.Save(personal);}
                catch{personal.Favorite=previous;throw;}
                RefreshAssets();
            }
            else
            {
                var settings=new EffectFavorites(new(_favorites.Effects),new(_favorites.Presets));
                if(entry.Kind is { } kind)
                {
                    if(add)settings.Effects.Add(kind);else settings.Effects.Remove(kind);
                }
                else if(entry.Asset is { } preset)
                {
                    if(add)settings.Presets.Add(preset.Id);else settings.Presets.Remove(preset.Id);
                }
                DocumentStore.Save(FavoritesPath,settings);
                _favorites=settings;
                RefreshFavorites();
                ApplyEffectCatalogFilters();
            }
            Notify(add?$"즐겨찾기에 추가 · {entry.Name}":$"즐겨찾기에서 제거 · {entry.Name}");
        }
        catch(Exception ex){RefreshFavorites();Error(ex);}
    }

    private ContextMenu CreateFavoriteMenu(FavoriteEntry entry)
    {
        var menu=new ContextMenu();
        var item=AddFavoriteMenuItem(menu,entry);
        MenuItem? appendItem=null,cursorItem=null,adjustItem=null,deleteItem=null,hideItem=null;
        if(entry.Kind is { } kind)
        {
            menu.Items.Add(new Separator());
            appendItem=new MenuItem{Header="→ 뒤에 추가"};
            appendItem.Click+=(_,_)=>AddSpecificEffect(kind,atCursor:false);
            menu.Items.Add(appendItem);
            cursorItem=new MenuItem{Header="◆ 커서에 추가"};
            cursorItem.Click+=(_,_)=>AddSpecificEffect(kind,atCursor:true);
            menu.Items.Add(cursorItem);
            adjustItem=new MenuItem{Header="빠른 조정 / 세부 속성 열기"};
            adjustItem.Click+=(_,_)=>OpenQuickAndDetails();
            menu.Items.Add(adjustItem);
            deleteItem=new MenuItem{Header="선택 효과 삭제"};
            deleteItem.Click+=DeleteClip;
            menu.Items.Add(deleteItem);
            menu.Items.Add(new Separator());
            hideItem=new MenuItem{Header="휴지통으로 이동"};
            hideItem.Click+=(_,_)=>HideEffectKind(kind);
            menu.Items.Add(hideItem);
            var trashMgr=new MenuItem{Header="🗑 휴지통 · 영구 삭제 열기..."};
            trashMgr.Click+=OpenEffectManager;
            menu.Items.Add(trashMgr);
        }
        menu.Opened+=(_,_)=>
        {
            UpdateFavoriteMenuItem(item,entry);
            var hasRegion=!_busy&&_region is not null;
            var hasClip=!_busy&&_clip is not null;
            if(appendItem is not null)appendItem.IsEnabled=hasRegion;
            if(cursorItem is not null)cursorItem.IsEnabled=hasRegion;
            if(adjustItem is not null)adjustItem.IsEnabled=hasClip;
            if(deleteItem is not null)deleteItem.IsEnabled=hasClip;
            if(hideItem is not null)hideItem.IsEnabled=!_busy;
        };
        return menu;
    }

    private MenuItem AddFavoriteMenuItem(ContextMenu menu,FavoriteEntry entry)
    {
        var item=new MenuItem();
        UpdateFavoriteMenuItem(item,entry);
        item.Click+=(_,_)=>SetFavorite(entry,!IsFavorite(entry));
        menu.Items.Add(item);
        return item;
    }

    private void UpdateFavoriteMenuItem(MenuItem item,FavoriteEntry entry)
    {
        item.Header=IsFavorite(entry)?"즐겨찾기에서 제거":"즐겨찾기에 추가";
        item.IsEnabled=!_busy;
    }

    private void OpenAssetFavoriteMenu(object sender,ContextMenuEventArgs e)
    {
        if(sender is not FrameworkElement { DataContext:EffectAsset asset, ContextMenu:{ } menu } element)return;
        menu.Items.Clear();
        var bundled=Equals(element.Tag,"Bundled");
        AddFavoriteMenuItem(menu,new(asset.Name,Asset:asset,Bundled:bundled));
        if(bundled)
        {
            var trash=new MenuItem{Header="휴지통으로 이동",IsEnabled=!_busy};
            trash.Click+=(_,_)=>HideBundledPreset(asset);
            menu.Items.Add(trash);
            var mgr=new MenuItem{Header="🗑 휴지통 · 영구 삭제 열기...",IsEnabled=!_busy};
            mgr.Click+=OpenEffectManager;
            menu.Items.Add(mgr);
        }
        else
        {
            menu.Items.Add(new Separator());
            var edit=new MenuItem{Header="편집 (스튜디오)",IsEnabled=!_busy};
            edit.Click+=(_,_)=>OpenStudio(asset.Copy());
            menu.Items.Add(edit);
            var dup=new MenuItem{Header="복제",IsEnabled=!_busy};
            dup.Click+=(_,_)=>{AssetList.SelectedItem=asset;DuplicateAsset(this,new RoutedEventArgs());};
            menu.Items.Add(dup);
            var exp=new MenuItem{Header="내보내기 (.lcgeffect.json)",IsEnabled=!_busy};
            exp.Click+=(_,_)=>{AssetList.SelectedItem=asset;ExportAsset(this,new RoutedEventArgs());};
            menu.Items.Add(exp);
            menu.Items.Add(new Separator());
            var trash=new MenuItem{Header="휴지통으로 이동",IsEnabled=!_busy};
            trash.Click+=(_,_)=>{try{AssetStore.Remove(asset.Id);RefreshAssets();Notify($"내 효과 휴지통으로 이동 · {asset.Name}");}catch(Exception ex){Error(ex);}};
            menu.Items.Add(trash);
            var mgr=new MenuItem{Header="🗑 휴지통 · 영구 삭제 열기...",IsEnabled=!_busy};
            mgr.Click+=OpenEffectManager;
            menu.Items.Add(mgr);
        }
    }

    private void ChangeFavoriteChoice(object sender,RoutedEventArgs e)
    {if(sender is CheckBox { Tag:FavoriteEntry entry } box)SetFavorite(entry,box.IsChecked==true);}

    private void RemoveFavorite(object sender,RoutedEventArgs e)
    {if(sender is Button { Tag:FavoriteEntry entry })SetFavorite(entry,false);}
    private void FavoriteNameClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1 || sender is not FrameworkElement { DataContext: FavoriteEntry entry }) return;
        ApplyFavorite(entry);
    }

    private void ApplyFavorite(FavoriteEntry entry)
    {
        if (_busy) return;
        if(_region is null){Notify("먼저 효과를 적용할 영역을 선택하세요.");return;}
        if (entry.Kind is { } kind) SelectEffectThumbnail(kind);
        else if (entry.Asset is { } asset) ApplyEffectAsset(asset, entry.Bundled);
    }
}
