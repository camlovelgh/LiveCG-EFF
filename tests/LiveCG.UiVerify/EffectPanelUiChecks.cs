using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using LiveCG.App;
using LiveCG.Core;
using LiveCG.Testing;
using SkiaSharp;

internal static class EffectPanelUiChecks
{
    public static void Run(MainWindow window, string folder, Action<bool, string> check)
    {
        T C<T>(string name) => (T)window.FindName(name);
        object? Call(string name, params object?[] args)
        {
            var info = typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
            var parameters = info.GetParameters().Select((p, i) => i < args.Length ? args[i] : p.DefaultValue).ToArray();
            return info.Invoke(info.IsStatic ? null : window, parameters);
        }
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        // 1. Auto-update guard (DEBUG or LIVECG_DISABLE_AUTO_UPDATE=1)
        var oldAutoUpdate = Environment.GetEnvironmentVariable("LIVECG_DISABLE_AUTO_UPDATE");
        try
        {
            Environment.SetEnvironmentVariable("LIVECG_DISABLE_AUTO_UPDATE", "1");
            var disabled = (bool)Call("IsAutoUpdateDisabled")!;
            check(disabled, "auto-update is disabled when LIVECG_DISABLE_AUTO_UPDATE=1 or DEBUG");
        }
        finally
        {
            Environment.SetEnvironmentVariable("LIVECG_DISABLE_AUTO_UPDATE", oldAutoUpdate);
        }

        // Load clean demo image with region and clip
        var path = Path.Combine(folder, "effect-panel-demo.png");
        using (var bmp = new SKBitmap(960, 540)) { bmp.Erase(new SKColor(28, 44, 62)); SourceImage.SavePng(bmp, path); }
        var job = TestFixtures.Demo(path);
        window.ApplyDocument(new() { Jobs = [job], Video = new() { Output = OutputKind.Browser, Fps = 30 } });
        Pump();
        var region = job.Regions[0];
        var clip = region.Clips[0];
        Call("SelectRegion", region, clip, false);
        Pump();

        // 2. Fixed top header: Copy, Paste, Reset + Undo
        var headerCopy = C<Button>("HeaderCopyButton");
        var headerPaste = C<Button>("HeaderPasteButton");
        var headerReset = C<Button>("HeaderResetButton");
        check(headerCopy.IsEnabled && headerReset.IsEnabled, "fixed 03 header exposes enabled copy and reset buttons for selected clip");

        clip.Options = clip.Options with { Strength = StrengthLevel.VeryStrong, Speed = 2.0 };
        clip.Loop = true;
        Call("LoadClipFields");
        Call("MarkEdited", false, null);
        Pump();

        var clipCountBefore = region.Clips.Count;
        Call("CopyClip", headerCopy, new RoutedEventArgs());
        Pump();
        check(headerPaste.IsEnabled, "header copy enables header paste button");
        Call("PasteClip", headerPaste, new RoutedEventArgs());
        Pump();
        check(region.Clips.Count == clipCountBefore + 1, "header paste adds copied clip to selected region");

        // Select first clip again and test Reset + Undo
        Call("SelectRegion", region, clip, false);
        Pump();
        var originalKind = clip.Options.Kind;
        Call("ResetSelectedEffect", headerReset, new RoutedEventArgs());
        Pump();
        check(clip.Options.Kind == originalKind && clip.Options.Strength == StrengthLevel.Medium && Math.Abs(clip.Options.Speed - 1.0) < 1e-8 && !clip.Loop,
            "header reset restores clip strength, speed, and loop defaults while keeping effect kind");
        Call("UndoEdit", window, new RoutedEventArgs());
        Pump();
        var restoredRegion = ((ImageJob)typeof(MainWindow).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Regions[0];
        var restoredClip = restoredRegion.Clips[0];
        check(restoredClip.Options.Strength == StrengthLevel.VeryStrong && Math.Abs(restoredClip.Options.Speed - 2.0) < 1e-8 && restoredClip.Loop,
            "undo restores previous clip properties after header reset");

        // Re-select live clip
        Call("SelectRegion", restoredRegion, restoredClip, false);
        Pump();

        // 3. Central effect management: search, favorite filter, hide/restore (original files preserved)
        var basicSearch = C<TextBox>("BasicEffectSearchBox");
        var basicFavToggle = C<ToggleButton>("BasicFavoriteFilterButton");
        var basicGrid = C<UniformGrid>("EffectsGrid");
        var allBasic = basicGrid.Children.OfType<EffectThumbnail>().ToList();
        var glowThumb = allBasic.First(t => t.Kind == EffectKind.Glow);

        basicSearch.Text = ProductInfo.EffectName(EffectKind.Glow);
        Pump();
        check(glowThumb.Visibility == Visibility.Visible && allBasic.Count(t => t.Visibility == Visibility.Visible) < allBasic.Count,
            "basic effect search filters visible thumbnails in basic tab");
        basicSearch.Text = "";
        Pump();
        check(allBasic.All(t => t.Visibility == Visibility.Visible), "clearing basic effect search restores all visible thumbnails");

        // Hide basic effect & restore
        Call("HideEffectKind", EffectKind.Glow);
        Pump();
        check(glowThumb.Visibility == Visibility.Collapsed && C<Button>("RestoreHiddenBasicButton").Visibility == Visibility.Visible,
            "hiding a basic effect collapses its thumbnail and reveals restore button");
        Call("RestoreHiddenBasicEffects", window, new RoutedEventArgs());
        Pump();
        check(glowThumb.Visibility == Visibility.Visible && C<Button>("RestoreHiddenBasicButton").Visibility == Visibility.Collapsed,
            "restoring hidden basic effects brings back all hidden thumbnails");

        // Hide bundled preset without deleting bundled file & restore
        var bundledList = C<ListBox>("BundledPresets");
        var firstBundled = bundledList.Items.OfType<EffectAsset>().First();
        var bundledDir = Path.Combine(AppContext.BaseDirectory, "effects");
        var bundledFileCountBefore = Directory.GetFiles(bundledDir, "*.lcgeffect.json").Length;
        Call("HideBundledPreset", firstBundled);
        Pump();
        var bundledFileCountAfter = Directory.GetFiles(bundledDir, "*.lcgeffect.json").Length;
        check(!bundledList.Items.OfType<EffectAsset>().Any(a => a.Id == firstBundled.Id)
            && bundledFileCountAfter == bundledFileCountBefore
            && C<Button>("RestoreHiddenNewButton").Visibility == Visibility.Visible,
            "hiding a bundled preset hides it from list without deleting original file");
        Call("RestoreHiddenNewEffects", window, new RoutedEventArgs());
        Pump();
        check(bundledList.Items.OfType<EffectAsset>().Any(a => a.Id == firstBundled.Id),
            "restoring hidden NEW effects brings back hidden bundled preset");

        // Unified 1-click save into My Effects (LIVECG_DATA_DIR\assets) and delete to trash
        var expectedAssetsDir = Path.Combine(DocumentStore.DataDirectory, "assets");
        check(string.Equals(AssetStore.DirectoryPath, expectedAssetsDir, StringComparison.OrdinalIgnoreCase),
            "unified My Effects directory follows LIVECG_DATA_DIR isolation rule");
        var assetList = C<ListBox>("AssetList");
        var assetCountBefore = assetList.Items.Count;
        Call("QuickSavePersonalEffect", C<Button>("QuickSavePersonalEffectButton"), new RoutedEventArgs());
        Pump();
        var savedPersonal = assetList.SelectedItem as EffectAsset;
        check(savedPersonal is not null
            && assetList.Items.Count == assetCountBefore + 1
            && File.Exists(AssetStore.PathFor(savedPersonal.Id))
            && !string.IsNullOrEmpty(savedPersonal.ThumbnailPng),
            "1-click save writes .lcgeffect.json with preview thumbnail into assets directory and lists it in My Effects");

        AssetStore.Remove(savedPersonal!.Id);
        Call("RefreshAssets", false);
        Pump();
        check(!File.Exists(AssetStore.PathFor(savedPersonal.Id)) && !assetList.Items.OfType<EffectAsset>().Any(a => a.Id == savedPersonal.Id),
            "removing saved personal asset moves it out of assets and updates My Effects list");

        // Favorite filter toggle sanity
        basicFavToggle.IsChecked = true;
        Call("EffectCatalogFilterChanged", basicFavToggle, new RoutedEventArgs());
        Pump();
        basicFavToggle.IsChecked = false;
        Call("EffectCatalogFilterChanged", basicFavToggle, new RoutedEventArgs());
        Pump();

        // 4. Bottom core sliders (strength, speed, duration) bidirectional sync + double-click reset + Expander states
        check(C<Expander>("ClipBasicSection").IsExpanded
            && !C<Expander>("ClipTimingSection").IsExpanded
            && !C<Expander>("ClipAdvancedSection").IsExpanded,
            "core property section starts expanded while timing and advanced expanders start collapsed");

        var quickStrength = C<Slider>("QuickStrengthSlider");
        var quickSpeed = C<Slider>("QuickSpeedSlider");
        var quickDuration = C<Slider>("QuickDurationSlider");
        var clipStrength = C<Slider>("ClipStrengthSlider");
        var clipSpeed = C<Slider>("ClipSpeedSlider");
        var clipDuration = C<Slider>("ClipDurationSlider");

        quickStrength.Value = ProductInfo.StrengthIndex(StrengthLevel.Weak);
        Pump();
        check(restoredClip.Options.Strength == StrengthLevel.Weak
            && C<ComboBox>("StrengthBox").SelectedIndex == ProductInfo.StrengthIndex(StrengthLevel.Weak)
            && C<ComboBox>("QuickStrengthBox").SelectedIndex == ProductInfo.StrengthIndex(StrengthLevel.Weak)
            && Math.Abs(clipStrength.Value - ProductInfo.StrengthIndex(StrengthLevel.Weak)) < 1e-6,
            "strength slider synchronizes bidirectionally with combo boxes and clip model");

        quickSpeed.Value = 1.75;
        Pump();
        check(Math.Abs(restoredClip.Options.Speed - 1.75) < 1e-6
            && C<ComboBox>("EffectSpeedBox").Text == "1.75"
            && C<ComboBox>("QuickSpeedBox").Text == "1.75"
            && Math.Abs(clipSpeed.Value - 1.75) < 1e-6,
            "speed slider synchronizes bidirectionally with combo boxes and clip model");

        quickDuration.Value = 2.5;
        Pump();
        check(Math.Abs(restoredClip.Duration - 2.5) < 0.05
            && Math.Abs(clipDuration.Value - restoredClip.Duration) < 0.05
            && C<ComboBox>("ClipDurationBox").Text == restoredClip.Duration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "duration slider synchronizes bidirectionally with ClipDurationBox and clip model");

        // Double-click reset on each slider
        var dblClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent };
        Call("ResetStrengthSlider", quickStrength, dblClick);
        Call("ResetSpeedSlider", quickSpeed, dblClick);
        Call("ResetDurationSlider", quickDuration, dblClick);
        Pump();
        check(restoredClip.Options.Strength == StrengthLevel.Medium
            && Math.Abs(restoredClip.Options.Speed - 1.0) < 1e-6
            && Math.Abs(restoredClip.Duration - 1.0) < 0.05,
            "double-clicking strength, speed, and duration sliders resets each property to its default");

        // 5. Compact default layer height, detach button hiding, and responsive grid/QuickClipBar columns
        var detachBtn = C<Button>("DetachEffectsButton");
        var quickGrid = C<UniformGrid>("QuickSlidersGrid");
        Call("DetachEffects", window, new RoutedEventArgs());
        Pump();
        var detached = window.DetachedEffectsWindow;
        var wideDetachedCols = false;
        var wideQuickCols = false;
        var detachHidden = detachBtn.Visibility == Visibility.Collapsed;
        if (detached is not null)
        {
            detached.Width = 920;
            detached.UpdateLayout();
            Pump();
            wideDetachedCols = C<UniformGrid>("EffectsGrid").Columns >= 5 && C<UniformGrid>("NewEffectsGrid").Columns >= 5;
            wideQuickCols = quickGrid.Columns == 3;
            detached.Close();
            Pump();
        }
        check(detachHidden && detachBtn.Visibility == Visibility.Visible,
            "detach button hides while 03 window is detached and reappears when returned");
        check(wideDetachedCols && wideQuickCols && quickGrid.Columns == 1,
            "wide detached panel expands effect grid columns and switches QuickClipBar to single-row 3-column layout");

        // 6. Four-tab single-row structure, preset dedup toggle, bottom ClipPropertiesDrawer, category chips, and My Effects toggle
        var tabs = C<TabControl>("EffectsTabs");
        var headers = tabs.Items.OfType<TabItem>().Select(t => t.Header?.ToString()).ToArray();
        check(headers.SequenceEqual(["효과", "모션 프리셋", "내 효과", "그룹·마스크"]),
            "EffectsTabs exposes the four workflow-focused tabs in fixed order");

        var drawer = C<Border>("ClipPropertiesDrawer");
        var detailsBtn = C<Button>("ClipDetailsToggleButton");
        check(drawer.Visibility == Visibility.Collapsed, "bottom ClipPropertiesDrawer starts collapsed");
        Call("OpenClipPropertiesTab", detailsBtn, new RoutedEventArgs());
        Pump();
        check(drawer.Visibility == Visibility.Visible && detailsBtn.Content?.ToString()?.Contains("▾") == true,
            "clicking details button expands bottom ClipPropertiesDrawer");
        Call("OpenClipPropertiesTab", detailsBtn, new RoutedEventArgs());
        Pump();
        check(drawer.Visibility == Visibility.Collapsed && detailsBtn.Content?.ToString()?.Contains("▸") == true,
            "clicking details button again collapses bottom ClipPropertiesDrawer");

        tabs.SelectedIndex = 0;
        Pump();
        var basicSection = C<StackPanel>("BasicEffectsSection");
        var newSection = C<StackPanel>("NewEffectsSection");
        var newGrid = C<UniformGrid>("NewEffectsGrid");
        var allNew = newGrid.Children.OfType<EffectThumbnail>().ToList();

        C<RadioButton>("CategoryChipEntrance").IsChecked = true;
        Pump();
        check(basicSection.Visibility == Visibility.Visible && newSection.Visibility == Visibility.Visible
            && allBasic.Count(t => t.Visibility == Visibility.Visible) == 6
            && allNew.Count(t => t.Visibility == Visibility.Visible) == 19,
            "Entrance category chip filters both basic and NEW effect grids accurately");

        C<RadioButton>("CategoryChipExit").IsChecked = true;
        Pump();
        check(basicSection.Visibility == Visibility.Collapsed && newSection.Visibility == Visibility.Visible
            && allNew.Count(t => t.Visibility == Visibility.Visible) == 2,
            "Exit category chip hides empty basic section and displays matching NEW exit effects");

        C<RadioButton>("CategoryChipAll").IsChecked = true;
        Pump();
        check(basicSection.Visibility == Visibility.Visible && newSection.Visibility == Visibility.Visible
            && allBasic.All(t => t.Visibility == Visibility.Visible)
            && allNew.All(t => t.Visibility == Visibility.Visible),
            "All category chip restores both basic and NEW effect sections");

        // Motion presets tab [1]: 13 unique by default, 23 when IncludeSinglePresetsCheck is checked
        tabs.SelectedIndex = 1;
        Pump();
        var includeSingle = C<CheckBox>("IncludeSinglePresetsCheck");
        check(bundledList.Items.Count == 13 && includeSingle.IsChecked == false,
            "Motion Presets tab displays 13 unique combo/keyframe presets by default");
        includeSingle.IsChecked = true;
        Pump();
        check(bundledList.Items.Count == 23,
            "checking IncludeSinglePresetsCheck displays all 23 bundled presets");
        includeSingle.IsChecked = false;
        Pump();

        // My Effects tab [2]: switch between personal assets and favorites + AssetSearchBox isolation
        tabs.SelectedIndex = 2;
        Pump();
        var personalPanel = C<DockPanel>("PersonalAssetsPanel");
        var favoritesPanel = C<DockPanel>("FavoritesSubPanel");
        check(personalPanel.Visibility == Visibility.Visible && favoritesPanel.Visibility == Visibility.Collapsed,
            "My Effects tab starts on personal assets view");
        C<RadioButton>("FavoritesModeButton").IsChecked = true;
        Pump();
        check(personalPanel.Visibility == Visibility.Collapsed && favoritesPanel.Visibility == Visibility.Visible,
            "toggling Favorites mode in My Effects tab switches to favorites panel");
        C<RadioButton>("PersonalAssetsModeButton").IsChecked = true;
        Pump();
        C<TextBox>("AssetSearchBox").Text = "존재하지않는검색어";
        Pump();
        check(allBasic.All(t => t.Visibility == Visibility.Visible),
            "AssetSearchBox filtering stays isolated from EffectsGrid visibility");
        C<TextBox>("AssetSearchBox").Text = "";
        tabs.SelectedIndex = 0;
        Pump();

        // 7. Simplified 03 panel: 02 canvas right-click layer menu, collapsed LayerActionBar, on-demand QuickSlidersPanel, and card right-click actions
        var preview = C<PreviewControl>("Preview");
        var previewMenuHeaders = preview.ContextMenu?.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList() ?? [];
        check(previewMenuHeaders.Any(h => h.Contains("빠른 조정 / 세부 속성"))
            && previewMenuHeaders.Any(h => h.Contains("선택 레이어 복사"))
            && previewMenuHeaders.Any(h => h.Contains("일괄 적용")),
            "02 Preview canvas exposes right-click layer and quick-adjust context menu");
        check(C<WrapPanel>("LayerActionBar").Visibility == Visibility.Collapsed && C<Button>("LayerMenuButton").Visibility == Visibility.Visible,
            "03 layer panel collapses dense action bar and exposes compact overflow menu button");

        var quickBar = C<Border>("QuickClipBar");
        var quickPanel = C<Border>("QuickSlidersPanel");
        var quickToggle = C<Button>("QuickAdjustToggleButton");
        check(quickBar.Visibility == Visibility.Collapsed && quickPanel.Visibility == Visibility.Collapsed && drawer.Visibility == Visibility.Collapsed,
            "QuickClipBar starts completely hidden in 03 panel to maximize vertical space");
        Call("OpenQuickAndDetails");
        Pump();
        check(window.DetachedClipPropertiesWindow is not null && quickBar.Visibility == Visibility.Visible
            && quickPanel.Visibility == Visibility.Visible && drawer.Visibility == Visibility.Visible
            && quickToggle.Content?.ToString()?.Contains("▾") == true,
            "OpenQuickAndDetails opens an independent properties window with quick sliders and detailed options");
        Call("CloseClipPropertiesWindow");
        Pump();
        check(window.DetachedClipPropertiesWindow is null && quickBar.Visibility == Visibility.Collapsed
            && quickPanel.Visibility == Visibility.Collapsed && drawer.Visibility == Visibility.Collapsed,
            "closing the independent properties window returns QuickClipBar collapsed into 03 panel");

        var glowMenuHeaders = glowThumb.ContextMenu?.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList() ?? [];
        check(glowMenuHeaders.Count >= 6
            && glowMenuHeaders[0].Contains("즐겨찾기")
            && glowMenuHeaders.Any(h => h.Contains("뒤에 추가"))
            && glowMenuHeaders.Any(h => h.Contains("커서에 추가"))
            && glowMenuHeaders.Any(h => h.Contains("빠른 조정 / 세부 속성"))
            && glowMenuHeaders.Any(h => h.Contains("선택 효과 삭제"))
            && glowMenuHeaders.Any(h => h.Contains("휴지통으로 이동")),
            "effect thumbnail right-click menu exposes append, cursor-insert, quick adjust, delete, and move-to-trash actions while preserving favorite at index 0");

        // 8. Plugin-style file catalog (builtin 53 + presets 23), trash, permanent delete, reset defaults, plugin import, and EffectManagerWindow
        EffectCatalogStore.EnsureSeeded();
        check(EffectCatalogStore.ListActiveBuiltinKinds().Count == 53
            && EffectCatalogStore.ListActivePresets(out _).Count == 23
            && File.Exists(EffectCatalogStore.SeedMarkerPath),
            "plugin catalog seeds 53 built-in effects and 23 bundled presets as individual .lcgeffect.json files under LIVECG_DATA_DIR");

        // Move built-in Glow to trash -> verify file moved -> permanently delete -> verify EnsureSeeded does not revive it -> ResetDefaults restores it
        Call("HideEffectKind", EffectKind.Glow);
        Pump();
        var glowTrash = EffectCatalogStore.ListTrash().FirstOrDefault(i => i.Origin == CatalogItemOrigin.Builtin && i.BuiltinKind == EffectKind.Glow);
        check(glowTrash is not null && !File.Exists(EffectCatalogStore.BuiltinPathFor(EffectKind.Glow)) && File.Exists(glowTrash.FilePath),
            "moving a built-in effect to trash moves its .lcgeffect.json file into catalog/trash/builtin");
        check(EffectCatalogStore.DeleteTrashItemPermanently(glowTrash!), "permanent delete removes trashed built-in effect file from disk");
        EffectCatalogStore.EnsureSeeded();
        Call("ApplyEffectCatalogFilters");
        Pump();
        check(!EffectCatalogStore.ListActiveBuiltinKinds().Contains(EffectKind.Glow) && glowThumb.Visibility == Visibility.Collapsed,
            "permanently deleted built-in effect stays deleted across EnsureSeeded/restart");
        EffectCatalogStore.ResetDefaults();
        Call("RefreshAssets", false);
        Pump();
        check(EffectCatalogStore.ListActiveBuiltinKinds().Contains(EffectKind.Glow) && glowThumb.Visibility == Visibility.Visible,
            "ResetDefaults restores permanently deleted built-in effects and updates EffectsGrid");

        // Personal asset trash -> restore -> empty trash
        var pluginFile = Path.Combine(folder, "sample-plugin-drop.lcgeffect.json");
        var pluginAsset = EffectAsset.NewMotion();
        pluginAsset.Name = "플러그인 테스트 효과";
        pluginAsset.ThumbnailPng = "";
        DocumentStore.Save(pluginFile, pluginAsset);
        var importedPersonal = EffectCatalogStore.ImportPluginFile(pluginFile, toPresets: false);
        Call("RefreshAssets", false);
        Pump();
        check(File.Exists(AssetStore.PathFor(importedPersonal.Id)) && !string.IsNullOrEmpty(importedPersonal.ThumbnailPng),
            "ImportPluginFile adds .lcgeffect.json into My Effects and auto-generates thumbnail when empty");
        AssetStore.Remove(importedPersonal.Id);
        var personalTrash = EffectCatalogStore.ListTrash().FirstOrDefault(i => i.Origin == CatalogItemOrigin.Personal && i.AssetId == importedPersonal.Id);
        check(personalTrash is not null, "removed personal asset appears in unified EffectCatalogStore trash");
        check(EffectCatalogStore.RestoreTrashItem(personalTrash!) && File.Exists(AssetStore.PathFor(importedPersonal.Id)),
            "RestoreTrashItem restores removed personal asset back into assets directory");
        AssetStore.Remove(importedPersonal.Id);
        var emptied = EffectCatalogStore.EmptyTrash();
        Call("RefreshAssets", false);
        Pump();
        check(emptied >= 1 && EffectCatalogStore.ListTrash().Count == 0,
            "EmptyTrash permanently deletes all remaining trash items");

        // EffectManagerWindow open & close offscreen
        var managerBtn = C<Button>("EffectManagerButton");
        Call("OpenEffectManager", managerBtn, new RoutedEventArgs());
        Pump();
        check(window.EffectManagerPopup is not null && window.EffectManagerPopup.IsVisible,
            "EffectManagerButton opens independent EffectManagerWindow");
        Call("CloseEffectManagerWindow");
        Pump();
        check(window.EffectManagerPopup is null,
            "CloseEffectManagerWindow closes EffectManagerWindow cleanly");
    }
}
