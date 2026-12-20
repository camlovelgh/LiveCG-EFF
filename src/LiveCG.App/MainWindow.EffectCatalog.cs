using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LiveCG.Core;
using Microsoft.Win32;

namespace LiveCG.App;

public partial class MainWindow
{
    private EffectVisibilitySettings _visibilitySettings = new([], []);
    private IReadOnlyList<EffectAsset> _customNewEffects = [];
    private static string VisibilitySettingsPath => Path.Combine(DocumentStore.DataDirectory, "hidden-effects.json");

    private void LoadVisibilitySettings()
    {
        if (!File.Exists(VisibilitySettingsPath)) return;
        try
        {
            _visibilitySettings = DocumentStore.Load<EffectVisibilitySettings>(VisibilitySettingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Notify("효과 숨김 설정을 읽지 못했습니다 · " + ex.Message);
        }
    }

    private void SaveVisibilitySettings(EffectVisibilitySettings settings)
    {
        DocumentStore.Save(VisibilitySettingsPath, settings);
        _visibilitySettings = settings;
        ApplyEffectCatalogFilters();
    }

    private void UpdateHeaderActionButtons()
    {
        if (HeaderCopyButton is not null)
            HeaderCopyButton.IsEnabled = !_busy && (_clip is not null || _selectedMask is not null || JobEffectBundle.CanCopy(_current));
        if (HeaderPasteButton is not null)
            HeaderPasteButton.IsEnabled = !_busy && _region is not null && (_clipboard is not null || _maskClipboard is not null);
        if (HeaderResetButton is not null)
            HeaderResetButton.IsEnabled = !_busy && _clip is not null;
    }

    private void ResetSelectedEffect(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_clip is null || _region is null)
        {
            Notify("초기화할 효과 클립을 선택하세요.");
            return;
        }
        if (!CommitClip(true)) return;
        _clip.Options = new EffectOptions { Kind = _clip.Options.Kind };
        _clip.Enabled = true;
        _clip.Loop = false;
        _clip.LoopPeriod = 1;
        LoadClipFields();
        MarkEdited();
        RefreshRegionList();
        RefreshTimeline();
        Notify($"효과 설정 초기화 · {_clip.DisplayName}");
    }

    private void EffectCatalogFilterChanged(object sender, RoutedEventArgs e) => ApplyEffectCatalogFilters();

    private void ApplyEffectCatalogFilters()
    {
        var basicQuery = BasicEffectSearchBox?.Text.Trim() ?? "";
        var basicFavoritesOnly = BasicFavoriteFilterButton?.IsChecked == true;
        var newQuery = NewEffectSearchBox?.Text.Trim() ?? "";
        var newFavoritesOnly = NewFavoriteFilterButton?.IsChecked == true;

        foreach (var thumbnail in _thumbnails)
        {
            var isNew = ProductInfo.IsNewEffect(thumbnail.Kind);
            var hidden = _visibilitySettings.HiddenEffects.Contains(thumbnail.Kind);
            var query = isNew ? newQuery : basicQuery;
            var favoritesOnly = isNew ? newFavoritesOnly : basicFavoritesOnly;
            var name = ProductInfo.EffectName(thumbnail.Kind);
            var matchesQuery = string.IsNullOrEmpty(query)
                || name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || thumbnail.Kind.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
            var matchesFavorite = !favoritesOnly || _favorites.Effects.Contains(thumbnail.Kind);
            thumbnail.Visibility = !hidden && matchesQuery && matchesFavorite ? Visibility.Visible : Visibility.Collapsed;
        }

        if (BundledPresets is not null)
        {
            var selectedPresetId = (BundledPresets.SelectedItem as EffectAsset)?.Id;
            var visibleBundled = _bundledEffects
                .Where(asset => !_visibilitySettings.HiddenPresets.Contains(asset.Id))
                .Where(asset => string.IsNullOrEmpty(newQuery)
                    || asset.Name.Contains(newQuery, StringComparison.OrdinalIgnoreCase)
                    || asset.Description.Contains(newQuery, StringComparison.OrdinalIgnoreCase))
                .Where(asset => !newFavoritesOnly || _favorites.Presets.Contains(asset.Id))
                .ToList();
            BundledPresets.ItemsSource = visibleBundled;
            BundledPresets.SelectedItem = visibleBundled.FirstOrDefault(asset => asset.Id == selectedPresetId);
            if (BundledPresetTitle is not null)
                BundledPresetTitle.Visibility = visibleBundled.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        if (CustomNewEffectsList is not null)
        {
            var selectedCustomId = (CustomNewEffectsList.SelectedItem as EffectAsset)?.Id;
            var visibleCustom = _customNewEffects
                .Where(asset => string.IsNullOrEmpty(newQuery)
                    || asset.Name.Contains(newQuery, StringComparison.OrdinalIgnoreCase)
                    || asset.Description.Contains(newQuery, StringComparison.OrdinalIgnoreCase))
                .Where(asset => !newFavoritesOnly || asset.Favorite)
                .ToList();
            CustomNewEffectsList.ItemsSource = visibleCustom;
            CustomNewEffectsList.SelectedItem = visibleCustom.FirstOrDefault(asset => asset.Id == selectedCustomId);
            if (CustomNewEffectsTitle is not null)
                CustomNewEffectsTitle.Visibility = visibleCustom.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateCustomNewButtons();
        }

        var hiddenBasicCount = _visibilitySettings.HiddenEffects.Count(kind => !ProductInfo.IsNewEffect(kind));
        if (RestoreHiddenBasicButton is not null)
        {
            RestoreHiddenBasicButton.Visibility = hiddenBasicCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            RestoreHiddenBasicButton.Content = $"숨김 복원 ({hiddenBasicCount})";
        }

        var hiddenNewCount = _visibilitySettings.HiddenEffects.Count(ProductInfo.IsNewEffect)
            + _visibilitySettings.HiddenPresets.Count(id => _bundledEffects.Any(asset => asset.Id == id));
        if (RestoreHiddenNewButton is not null)
        {
            RestoreHiddenNewButton.Visibility = hiddenNewCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            RestoreHiddenNewButton.Content = $"숨김 복원 ({hiddenNewCount})";
        }
    }

    private void HideEffectKind(EffectKind kind)
    {
        if (_busy) return;
        try
        {
            var next = new EffectVisibilitySettings(
                new HashSet<EffectKind>(_visibilitySettings.HiddenEffects) { kind },
                new HashSet<Guid>(_visibilitySettings.HiddenPresets));
            SaveVisibilitySettings(next);
            Notify($"효과 숨김 · {ProductInfo.EffectName(kind)} (숨김 복원으로 다시 표시 가능)");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void HideBundledPreset(EffectAsset asset)
    {
        if (_busy) return;
        try
        {
            var next = new EffectVisibilitySettings(
                new HashSet<EffectKind>(_visibilitySettings.HiddenEffects),
                new HashSet<Guid>(_visibilitySettings.HiddenPresets) { asset.Id });
            SaveVisibilitySettings(next);
            Notify($"번들 효과 숨김 · {asset.Name} (원본 유지 · 숨김 복원 가능)");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void RestoreHiddenBasicEffects(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var remaining = _visibilitySettings.HiddenEffects.Where(ProductInfo.IsNewEffect).ToHashSet();
            SaveVisibilitySettings(new EffectVisibilitySettings(remaining, new HashSet<Guid>(_visibilitySettings.HiddenPresets)));
            Notify("숨긴 기본 효과를 모두 복원했습니다.");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void RestoreHiddenNewEffects(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var remaining = _visibilitySettings.HiddenEffects.Where(kind => !ProductInfo.IsNewEffect(kind)).ToHashSet();
            SaveVisibilitySettings(new EffectVisibilitySettings(remaining, []));
            Notify("숨긴 NEW 효과 및 번들 프리셋을 모두 복원했습니다.");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void UpdateCustomNewButtons()
    {
        if (DeleteCustomNewEffectButton is not null)
            DeleteCustomNewEffectButton.IsEnabled = !_busy && CustomNewEffectsList?.SelectedItem is EffectAsset;
    }

    private void CustomNewEffectSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomNewEffectsList?.SelectedItem is EffectAsset && BundledPresets is not null)
            BundledPresets.SelectedItem = null;
        UpdateCustomNewButtons();
        RefreshEffectThumbnails();
    }

    private void ApplyCustomNewEffectClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1 && sender is FrameworkElement { DataContext: EffectAsset asset })
        {
            CustomNewEffectsList.SelectedItem = asset;
            ApplyEffectAsset(asset, bundled: false);
        }
    }

    private void SaveCustomNewEffect(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_region is null || _region.Clips.Count == 0)
        {
            Notify("사용자 NEW 효과로 저장할 클립이 있는 영역을 선택하세요.");
            return;
        }
        if (!CommitClip(true)) return;
        try
        {
            var sourceClips = _clip is not null ? EffectInstance(_region, _clip) : _region.Clips.ToList();
            var clips = sourceClips.Select(c => c.Copy()).ToList();
            var start = clips.Min(c => c.Start);
            foreach (var clip in clips) clip.Start -= start;
            var name = _clip is not null ? _clip.DisplayName + " (NEW)" : _region.Name + " (NEW)";
            if (name.Length > 100) name = name[..100];
            var asset = new EffectAsset
            {
                Name = name,
                Category = "사용자 NEW",
                Description = $"클립 {clips.Count}개 · {clips.Max(c => c.End):0.##}초",
                IsNew = true,
                Clips = clips
            };
            SaveCustomNewEffectAsset(asset);
        }
        catch (Exception ex) { Error(ex); }
    }

    private EffectAsset SaveCustomNewEffectAsset(EffectAsset asset)
    {
        AssetStore.SaveCustomNew(asset);
        RefreshAssets();
        CustomNewEffectsList.SelectedItem = _customNewEffects.FirstOrDefault(item => item.Id == asset.Id);
        Notify($"사용자 NEW 효과 저장 · {asset.Name}");
        return asset;
    }

    private void ImportCustomNewEffect(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new OpenFileDialog { Filter = "LiveCG 효과|*.lcgeffect.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var imported = AssetStore.ImportCustomNew(dialog.FileName);
            RefreshAssets();
            CustomNewEffectsList.SelectedItem = _customNewEffects.FirstOrDefault(item => item.Id == imported.Id);
            Notify($"사용자 NEW 효과 가져오기 완료 · {imported.Name}");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void DeleteCustomNewEffect(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var asset = sender is Button { Tag: EffectAsset tagged } ? tagged : CustomNewEffectsList?.SelectedItem as EffectAsset;
        if (asset is null)
        {
            Notify("삭제할 사용자 NEW 효과를 선택하세요.");
            return;
        }
        ConfirmDeleteCustomNewEffect(asset);
    }

    private void ConfirmDeleteCustomNewEffect(EffectAsset asset)
    {
        if (_busy) return;
        var confirmed = MessageBox.Show(
            this,
            $"사용자 NEW 효과 '{asset.Name}'을(를) 삭제할까요?\n저장된 .lcgeffect.json 파일이 삭제됩니다.",
            "사용자 NEW 효과 삭제",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirmed != MessageBoxResult.Yes) return;
        DeleteCustomNewEffectCore(asset.Id, asset.Name);
    }

    private void DeleteCustomNewEffectCore(Guid id, string? name = null)
    {
        try
        {
            AssetStore.RemoveCustomNew(id);
            RefreshAssets();
            Notify(string.IsNullOrEmpty(name) ? "사용자 NEW 효과를 삭제했습니다." : $"사용자 NEW 효과 삭제 · {name}");
        }
        catch (Exception ex) { Error(ex); }
    }
}
