using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LiveCG.Core;

namespace LiveCG.App;

public partial class MainWindow
{
    private sealed record FavoriteEntry(string Name, EffectKind? Kind=null, EffectAsset? Asset=null, bool Bundled=false, bool CustomNew=false);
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
        if(entry.Bundled)return _favorites.Presets.Contains(asset.Id);
        if(entry.CustomNew)return _customNewEffects.Any(item=>item.Id==asset.Id&&item.Favorite);
        return _assets.Any(item=>item.Id==asset.Id&&item.Favorite);
    }

    private void RefreshFavorites()
    {
        var catalog=_thumbnails.Select(item=>new FavoriteEntry(ProductInfo.EffectName(item.Kind),Kind:item.Kind))
            .Concat(_bundledEffects.Select(asset=>new FavoriteEntry(asset.Name+" · 프리셋",Asset:asset,Bundled:true)))
            .Concat(_customNewEffects.Select(asset=>new FavoriteEntry(asset.Name+" · NEW",Asset:asset,CustomNew:true)))
            .Concat(_assets.Select(asset=>new FavoriteEntry(asset.Name,Asset:asset)))
            .ToList();
        var saved=catalog.Where(IsFavorite).ToList();
        FavoriteChoices.ItemsSource=catalog.Select(entry=>new FavoriteChoice(entry,IsFavorite(entry))).ToList();
        var previous = FavoriteList.SelectedItem as FavoriteEntry;
        FavoriteList.ItemsSource=saved;
        if (previous is not null)
            FavoriteList.SelectedItem = saved.FirstOrDefault(entry => entry.Kind == previous.Kind &&
                entry.Bundled == previous.Bundled && entry.CustomNew == previous.CustomNew && entry.Asset?.Id == previous.Asset?.Id);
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
                try
                {
                    if(entry.CustomNew)AssetStore.SaveCustomNew(personal);
                    else AssetStore.Save(personal);
                }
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
        MenuItem? hideItem=null;
        if(entry.Kind is { } kind)
        {
            hideItem=new MenuItem{Header="목록에서 숨기기"};
            hideItem.Click+=(_,_)=>HideEffectKind(kind);
            menu.Items.Add(hideItem);
        }
        menu.Opened+=(_,_)=>{UpdateFavoriteMenuItem(item,entry);if(hideItem is not null)hideItem.IsEnabled=!_busy;};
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
        var customNew=Equals(element.Tag,"CustomNew");
        AddFavoriteMenuItem(menu,new(asset.Name,Asset:asset,Bundled:bundled,CustomNew:customNew));
        if(bundled)
        {
            var hide=new MenuItem{Header="목록에서 숨기기",IsEnabled=!_busy};
            hide.Click+=(_,_)=>HideBundledPreset(asset);
            menu.Items.Add(hide);
        }
        else if(customNew)
        {
            var remove=new MenuItem{Header="삭제",IsEnabled=!_busy};
            remove.Click+=(_,_)=>ConfirmDeleteCustomNewEffect(asset);
            menu.Items.Add(remove);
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
