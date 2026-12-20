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

        // Custom NEW effect save under LIVECG_DATA_DIR\custom-effects, search, and delete
        var expectedCustomDir = Path.Combine(DocumentStore.DataDirectory, "custom-effects");
        check(string.Equals(AssetStore.CustomDirectoryPath, expectedCustomDir, StringComparison.OrdinalIgnoreCase),
            "custom NEW effect directory follows LIVECG_DATA_DIR isolation rule");
        Call("SaveCustomNewEffect", C<Button>("SaveCustomNewEffectButton"), new RoutedEventArgs());
        Pump();
        var customList = C<ListBox>("CustomNewEffectsList");
        var savedCustom = customList.Items.OfType<EffectAsset>().FirstOrDefault();
        check(savedCustom is not null && File.Exists(AssetStore.CustomPathFor(savedCustom.Id)),
            "saving custom NEW effect writes .lcgeffect.json into custom-effects directory and lists it in NEW tab");

        var newSearch = C<TextBox>("NewEffectSearchBox");
        newSearch.Text = savedCustom!.Name;
        Pump();
        check(customList.Items.OfType<EffectAsset>().Any(a => a.Id == savedCustom.Id),
            "NEW tab search finds saved custom NEW effect");
        newSearch.Text = "";
        Pump();

        Call("DeleteCustomNewEffectCore", savedCustom.Id, savedCustom.Name);
        Pump();
        check(!File.Exists(AssetStore.CustomPathFor(savedCustom.Id)) && !customList.Items.OfType<EffectAsset>().Any(a => a.Id == savedCustom.Id),
            "deleting custom NEW effect removes its .lcgeffect.json file and updates NEW tab list");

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
    }
}
