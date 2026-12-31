using System.IO;
using System.Windows;
using System.Windows.Controls;
using LiveCG.Core;

namespace LiveCG.App;

public partial class MainWindow
{
    private enum EffectUiCategory { All, Entrance, Loop, Emphasis, Exit }

    private EffectVisibilitySettings _visibilitySettings = new([], []);
    private EffectUiCategory _selectedEffectCategory = EffectUiCategory.All;
    private EffectManagerWindow? _effectManagerWindow;
    public EffectManagerWindow? EffectManagerPopup => _effectManagerWindow;
    private static string VisibilitySettingsPath => Path.Combine(DocumentStore.DataDirectory, "hidden-effects.json");

    private static EffectUiCategory CategoryOf(EffectKind kind) => kind switch
    {
        // 등장 (기본 6 + NEW 19 = 25)
        EffectKind.FadeIn or EffectKind.RiseIn or EffectKind.ZoomIn or EffectKind.ZoomOutIn
            or EffectKind.WipeRight or EffectKind.FallIn
            or EffectKind.WipeFromRight or EffectKind.WipeFromTop or EffectKind.WipeFromBottom
            or EffectKind.Typewriter or EffectKind.Fragments or EffectKind.TearIn
            or EffectKind.CardFlip or EffectKind.InkSpread or EffectKind.FocusPull
            or EffectKind.EchoTrail or EffectKind.CenterCurtain or EffectKind.VenetianShutter
            or EffectKind.IrisOpen or EffectKind.CharacterRotateRise or EffectKind.SplitConverge
            or EffectKind.TileAssemble or EffectKind.StampImpact or EffectKind.SpringDigitDrop
            or EffectKind.SideTabSlide => EffectUiCategory.Entrance,

        // 반복 (기본 6 + NEW 7 = 13)
        EffectKind.Sweep or EffectKind.Glow or EffectKind.Border or EffectKind.Float
            or EffectKind.Ripple or EffectKind.Rays
            or EffectKind.Blink or EffectKind.Wave or EffectKind.Pollen or EffectKind.Steam
            or EffectKind.HeartbeatPulse or EffectKind.NeonBorderChase or EffectKind.StarTwinkle => EffectUiCategory.Loop,

        // 퇴장 (NEW 2)
        EffectKind.PaperCorner or EffectKind.StrikeThrough => EffectUiCategory.Exit,

        // 강조 (기본 6 + NEW 7 = 13)
        _ => EffectUiCategory.Emphasis
    };

    private static bool IsSingleBuiltInPreset(EffectAsset asset) =>
        asset.Clips.Count == 1 && asset.Clips[0].Options.Kind != EffectKind.UserMotion;

    private void EffectCategoryChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { IsChecked: true, Tag: string tag }) return;
        _selectedEffectCategory = tag switch
        {
            "Entrance" => EffectUiCategory.Entrance,
            "Loop" => EffectUiCategory.Loop,
            "Emphasis" => EffectUiCategory.Emphasis,
            "Exit" => EffectUiCategory.Exit,
            _ => EffectUiCategory.All
        };
        ApplyEffectCatalogFilters();
    }

    private void MyEffectsModeChanged(object sender, RoutedEventArgs e)
    {
        if (PersonalAssetsPanel is null || FavoritesSubPanel is null) return;
        var showFavorites = FavoritesModeButton?.IsChecked == true;
        PersonalAssetsPanel.Visibility = showFavorites ? Visibility.Collapsed : Visibility.Visible;
        FavoritesSubPanel.Visibility = showFavorites ? Visibility.Visible : Visibility.Collapsed;
    }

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

    private void OpenEffectManager(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_effectManagerWindow is not null)
        {
            _effectManagerWindow.RefreshList();
            _effectManagerWindow.Activate();
            return;
        }
        var manager = new EffectManagerWindow { Owner = _effectsWindow ?? this };
        manager.Changed += () => RefreshAssets();
        manager.Closed += (_, _) => _effectManagerWindow = null;
        _effectManagerWindow = manager;
        manager.Show();
    }

    private void CloseEffectManagerWindow()
    {
        _effectManagerWindow?.Close();
        _effectManagerWindow = null;
    }

    private void EffectPluginDragOver(object sender, DragEventArgs e)
    {
        if (!_busy && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files.Any(p => p.EndsWith(".lcgeffect.json", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
                return;
            }
        }
        e.Effects = DragDropEffects.None;
    }

    private void EffectPluginDropped(object sender, DragEventArgs e)
    {
        if (_busy || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = ((string[])e.Data.GetData(DataFormats.FileDrop))
            .Where(p => p.EndsWith(".lcgeffect.json", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (files.Length == 0) return;
        e.Handled = true;
        var toPresets = EffectsTabs.SelectedIndex == 1;
        var imported = 0;
        var errors = new List<string>();
        foreach (var path in files)
        {
            try
            {
                EffectCatalogStore.ImportPluginFile(path, toPresets);
                imported++;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                errors.Add(Path.GetFileName(path) + ": " + ex.Message);
            }
        }
        RefreshAssets();
        if (imported > 0)
        {
            var target = toPresets ? "모션 프리셋" : "내 효과";
            Notify($"{target}에 {imported}개 효과 플러그인을 추가했습니다." + (errors.Count > 0 ? $" (실패 {errors.Count}개)" : ""));
        }
        else if (errors.Count > 0)
        {
            Notify("효과 파일을 추가하지 못했습니다 · " + errors[0]);
        }
    }

    private void ApplyEffectCatalogFilters()
    {
        var effectQuery = BasicEffectSearchBox?.Text.Trim() ?? "";
        var effectFavoritesOnly = BasicFavoriteFilterButton?.IsChecked == true;
        var presetQuery = NewEffectSearchBox?.Text.Trim() ?? "";
        var presetFavoritesOnly = NewFavoriteFilterButton?.IsChecked == true;
        var includeSinglePresets = IncludeSinglePresetsCheck?.IsChecked == true;
        var activeBuiltins = EffectCatalogStore.ListActiveBuiltinKinds();
        var trashItems = EffectCatalogStore.ListTrash();

        var visibleBasic = 0;
        var visibleNew = 0;
        foreach (var thumbnail in _thumbnails)
        {
            var isNew = ProductInfo.IsNewEffect(thumbnail.Kind);
            var active = activeBuiltins.Contains(thumbnail.Kind);
            var hidden = _visibilitySettings.HiddenEffects.Contains(thumbnail.Kind);
            var name = ProductInfo.EffectName(thumbnail.Kind);
            var matchesCategory = _selectedEffectCategory == EffectUiCategory.All || CategoryOf(thumbnail.Kind) == _selectedEffectCategory;
            var matchesQuery = string.IsNullOrEmpty(effectQuery)
                || name.Contains(effectQuery, StringComparison.OrdinalIgnoreCase)
                || thumbnail.Kind.ToString().Contains(effectQuery, StringComparison.OrdinalIgnoreCase);
            var matchesFavorite = !effectFavoritesOnly || _favorites.Effects.Contains(thumbnail.Kind);
            var visible = active && !hidden && matchesCategory && matchesQuery && matchesFavorite;
            thumbnail.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
            {
                if (isNew) visibleNew++;
                else visibleBasic++;
            }
        }

        if (BasicEffectsSection is not null)
            BasicEffectsSection.Visibility = visibleBasic > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (NewEffectsSection is not null)
            NewEffectsSection.Visibility = visibleNew > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (BundledPresets is not null)
        {
            var selectedPresetId = (BundledPresets.SelectedItem as EffectAsset)?.Id;
            var visibleBundled = _bundledEffects
                .Where(asset => includeSinglePresets || !IsSingleBuiltInPreset(asset))
                .Where(asset => !_visibilitySettings.HiddenPresets.Contains(asset.Id))
                .Where(asset => string.IsNullOrEmpty(presetQuery)
                    || asset.Name.Contains(presetQuery, StringComparison.OrdinalIgnoreCase)
                    || asset.Description.Contains(presetQuery, StringComparison.OrdinalIgnoreCase))
                .Where(asset => !presetFavoritesOnly || _favorites.Presets.Contains(asset.Id))
                .ToList();
            BundledPresets.ItemsSource = visibleBundled;
            BundledPresets.SelectedItem = visibleBundled.FirstOrDefault(asset => asset.Id == selectedPresetId);
            if (BundledPresetTitle is not null)
            {
                BundledPresetTitle.Text = includeSinglePresets
                    ? $"모션 프리셋 ({visibleBundled.Count})"
                    : $"모션 프리셋 · 조합 / 키프레임 ({visibleBundled.Count})";
                BundledPresetTitle.Visibility = visibleBundled.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        var trashedBuiltinsCount = trashItems.Count(item => item.Origin == CatalogItemOrigin.Builtin);
        var hiddenEffectsCount = trashedBuiltinsCount + _visibilitySettings.HiddenEffects.Count;
        if (RestoreHiddenBasicButton is not null)
        {
            RestoreHiddenBasicButton.Visibility = hiddenEffectsCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            RestoreHiddenBasicButton.Content = $"복원 ({hiddenEffectsCount})";
        }
        if (OpenTrashFromBasicButton is not null)
            OpenTrashFromBasicButton.Visibility = trashedBuiltinsCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        var trashedPresetsCount = trashItems.Count(item => item.Origin == CatalogItemOrigin.Preset);
        var hiddenPresetsCount = trashedPresetsCount + _visibilitySettings.HiddenPresets.Count(id => _bundledEffects.Any(asset => asset.Id == id));
        if (RestoreHiddenNewButton is not null)
        {
            RestoreHiddenNewButton.Visibility = hiddenPresetsCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            RestoreHiddenNewButton.Content = $"복원 ({hiddenPresetsCount})";
        }
        if (OpenTrashFromPresetButton is not null)
            OpenTrashFromPresetButton.Visibility = trashedPresetsCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        var totalTrashCount = trashItems.Count;
        var trashHighlight = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(totalTrashCount > 0 ? "#FF9AA5" : "#DFE7EE")!;
        if (EffectManagerButton is not null)
        {
            EffectManagerButton.Content = totalTrashCount > 0 ? $"🗑 휴지통 ({totalTrashCount})" : "🗑 휴지통 · 관리";
            EffectManagerButton.Foreground = trashHighlight;
        }
        if (PersonalTrashButton is not null)
        {
            PersonalTrashButton.Content = totalTrashCount > 0 ? $"🗑 ({totalTrashCount})" : "🗑";
            PersonalTrashButton.Foreground = trashHighlight;
        }
    }

    private void OpenPersonalAssetMenu(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button button) return;
        var hasSelected = SelectedAsset is not null;
        var hasRegionClips = _region is not null && _region.Clips.Count > 0;
        var menu = new ContextMenu();

        void Add(string header, RoutedEventHandler handler, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += handler;
            menu.Items.Add(item);
        }

        Add("새 키프레임 모션 만들기", NewMotionAsset);
        Add("현재 영역 조합 저장 (스튜디오)", SaveEffectCombo, hasRegionClips);
        menu.Items.Add(new Separator());
        Add("선택한 내 효과 편집", EditAsset, hasSelected);
        Add("선택한 내 효과 복제", DuplicateAsset, hasSelected);
        Add("선택한 클립을 내 효과로 교체", UpdateAssetClip, hasSelected && _clip is not null);
        Add("선택한 내 효과 내보내기 (.lcgeffect.json)", ExportAsset, hasSelected);
        Add("선택한 내 효과 즐겨찾기 토글", FavoriteAsset, hasSelected);
        menu.Items.Add(new Separator());
        Add("내 효과 폴더 열기", OpenAssetFolder);
        Add("효과 목록 새로고침", ReloadAssets);
        Add("🗑 휴지통 · 영구 삭제 열기...", OpenEffectManager);

        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void HideEffectKind(EffectKind kind)
    {
        if (_busy) return;
        try
        {
            EffectCatalogStore.MoveBuiltinToTrash(kind);
            ApplyEffectCatalogFilters();
            RefreshFavorites();
            _effectManagerWindow?.RefreshList();
            Notify($"휴지통으로 이동 · {ProductInfo.EffectName(kind)} ('관리'에서 복원 또는 영구 삭제 가능)");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void HideBundledPreset(EffectAsset asset)
    {
        if (_busy) return;
        try
        {
            EffectCatalogStore.MovePresetToTrash(asset.Id);
            RefreshAssets();
            Notify($"프리셋 휴지통으로 이동 · {asset.Name} ('관리'에서 복원 또는 영구 삭제 가능)");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void RestoreHiddenBasicEffects(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            EffectCatalogStore.RestoreAllTrash(CatalogItemOrigin.Builtin);
            if (_visibilitySettings.HiddenEffects.Count > 0)
                SaveVisibilitySettings(new EffectVisibilitySettings([], new HashSet<Guid>(_visibilitySettings.HiddenPresets)));
            else
                ApplyEffectCatalogFilters();
            RefreshFavorites();
            _effectManagerWindow?.RefreshList();
            Notify("휴지통의 기본/NEW 효과를 모두 복원했습니다.");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void RestoreHiddenNewEffects(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            EffectCatalogStore.RestoreAllTrash(CatalogItemOrigin.Preset);
            if (_visibilitySettings.HiddenPresets.Count > 0)
                SaveVisibilitySettings(new EffectVisibilitySettings(new HashSet<EffectKind>(_visibilitySettings.HiddenEffects), []));
            RefreshAssets();
            Notify("휴지통의 모션 프리셋을 모두 복원했습니다.");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void QuickSavePersonalEffect(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_region is null || _region.Clips.Count == 0)
        {
            Notify("내 효과로 저장할 클립이 있는 영역을 선택하세요.");
            return;
        }
        if (!CommitClip(true)) return;
        try
        {
            var sourceClips = _clip is not null ? EffectInstance(_region, _clip) : _region.Clips.ToList();
            var clips = sourceClips.Select(c => c.Copy()).ToList();
            var start = clips.Min(c => c.Start);
            foreach (var clip in clips) clip.Start -= start;
            var name = _clip is not null ? _clip.DisplayName + " 저장" : _region.Name + " 효과";
            if (name.Length > 100) name = name[..100];
            var asset = new EffectAsset
            {
                Name = name,
                Category = "내 효과",
                Description = $"클립 {clips.Count}개 · {clips.Max(c => c.End):0.##}초",
                IsNew = true,
                Clips = clips
            };
            asset.ThumbnailPng = EffectSample.Thumbnail(asset);
            AssetStore.Save(asset);
            RefreshAssets();
            if (PersonalAssetsModeButton is not null) PersonalAssetsModeButton.IsChecked = true;
            AssetList.SelectedItem = _assets.FirstOrDefault(item => item.Id == asset.Id);
            Notify($"내 효과 저장 · {asset.Name}");
        }
        catch (Exception ex) { Error(ex); }
    }
}
