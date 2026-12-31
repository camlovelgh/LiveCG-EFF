using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiveCG.Core;
using Microsoft.Win32;

namespace LiveCG.App;

public sealed class EffectManagerWindow : Window
{
    private readonly TextBlock _summaryText;
    private readonly ListBox _trashList;
    private readonly TextBlock _emptyTrashHint;
    private readonly Button _restoreButton;
    private readonly Button _deletePermanentButton;
    private readonly Button _emptyTrashButton;
    private readonly TextBlock _statusText;

    public event Action? Changed;

    public EffectManagerWindow()
    {
        Title = "효과 · 프리셋 관리자 · " + ProductInfo.Credit;
        Width = 640;
        Height = 520;
        MinWidth = 520;
        MinHeight = 400;
        Background = Brush("#101A24");
        Foreground = Brush("#DFE7EE");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AllowDrop = true;
        DragOver += OnPluginDragOver;
        Drop += OnPluginDrop;

        if (Environment.GetEnvironmentVariable("LIVECG_DISABLE_WORKSPACE_RESTORE") == "1")
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -16000;
            Top = -16000;
            ShowInTaskbar = false;
            ShowActivated = false;
        }

        var root = new DockPanel { Margin = new Thickness(12) };

        // Top summary & guide
        var topPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        topPanel.Children.Add(new TextBlock
        {
            Text = "효과 · 프리셋 플러그인 카탈로그 및 휴지통 관리",
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = Brush("#7FE9C5")
        });
        _summaryText = new TextBlock
        {
            Foreground = Brush("#9AB7C7"),
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        topPanel.Children.Add(_summaryText);
        DockPanel.SetDock(topPanel, Dock.Top);
        root.Children.Add(topPanel);

        // Bottom plugin & reset bar + status
        var bottomPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var pluginBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var addPersonalBtn = MakeButton("＋ 내 효과 파일 추가", "선택한 .lcgeffect.json 파일을 [내 효과]에 추가합니다.", (_, _) => ImportFiles(toPresets: false));
        var addPresetBtn = MakeButton("＋ 모션 프리셋 추가", "선택한 .lcgeffect.json 파일을 [모션 프리셋]에 추가합니다.", (_, _) => ImportFiles(toPresets: true));
        var openFolderBtn = MakeButton("카탈로그 폴더 열기", "플러그인 효과 파일이 저장된 catalog 폴더를 엽니다.", (_, _) => OpenCatalogFolder());
        var resetDefaultsBtn = MakeButton("기본 효과·프리셋 초기화", "영구 삭제했거나 휴지통에 보낸 기본 53종·번들 23종을 초기 상태로 복구합니다.", (_, _) => ResetDefaultsClicked());
        resetDefaultsBtn.Foreground = Brush("#FFD2A8");
        pluginBar.Children.Add(addPersonalBtn);
        pluginBar.Children.Add(addPresetBtn);
        pluginBar.Children.Add(openFolderBtn);
        pluginBar.Children.Add(resetDefaultsBtn);
        bottomPanel.Children.Add(pluginBar);

        _statusText = new TextBlock
        {
            Text = "팁: .lcgeffect.json 파일을 이 창이나 03번 효과 탭에 드래그해 바로 추가할 수 있습니다.",
            Foreground = Brush("#8FAAC0"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        bottomPanel.Children.Add(_statusText);
        DockPanel.SetDock(bottomPanel, Dock.Bottom);
        root.Children.Add(bottomPanel);

        // Center trash section
        var trashBox = new Border
        {
            Background = Brush("#14202D"),
            BorderBrush = Brush("#354A5C"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10)
        };
        var trashDock = new DockPanel();

        var trashHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var trashTitle = new TextBlock
        {
            Text = "휴지통 (복원 또는 영구 삭제)",
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var trashActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        _restoreButton = MakeButton("선택 복원", "선택한 항목을 원래 탭으로 복원합니다.", (_, _) => RestoreSelected());
        _deletePermanentButton = MakeButton("선택 영구 삭제", "선택한 항목의 .lcgeffect.json 파일을 디스크에서 영구 삭제합니다.", (_, _) => DeleteSelectedPermanently());
        _deletePermanentButton.Foreground = Brush("#FF9AA5");
        _emptyTrashButton = MakeButton("휴지통 비우기", "휴지통의 모든 파일을 영구 삭제합니다.", (_, _) => EmptyTrashClicked());
        _emptyTrashButton.Foreground = Brush("#FF9AA5");
        trashActions.Children.Add(_restoreButton);
        trashActions.Children.Add(_deletePermanentButton);
        trashActions.Children.Add(_emptyTrashButton);
        DockPanel.SetDock(trashActions, Dock.Right);
        trashHeader.Children.Add(trashActions);
        trashHeader.Children.Add(trashTitle);
        DockPanel.SetDock(trashHeader, Dock.Top);
        trashDock.Children.Add(trashHeader);

        var listHost = new Grid();
        _trashList = new ListBox
        {
            SelectionMode = SelectionMode.Extended,
            Background = Brush("#101A24"),
            Foreground = Brush("#DFE7EE"),
            BorderBrush = Brush("#2D4659"),
            DisplayMemberPath = nameof(CatalogTrashItem.DisplayLine)
        };
        _trashList.SelectionChanged += (_, _) => UpdateTrashButtons();
        _emptyTrashHint = new TextBlock
        {
            Text = "휴지통이 비어 있습니다.\n03번 패널에서 효과나 프리셋을 우클릭 → '휴지통으로 이동'하면 이곳에 보관됩니다.",
            Foreground = Brush("#8AA5B8"),
            FontSize = 11,
            Margin = new Thickness(12),
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false
        };
        listHost.Children.Add(_trashList);
        listHost.Children.Add(_emptyTrashHint);
        trashDock.Children.Add(listHost);
        trashBox.Child = trashDock;
        root.Children.Add(trashBox);

        Content = root;
        RefreshList();
    }

    public void RefreshList()
    {
        var activeBuiltins = EffectCatalogStore.ListActiveBuiltinKinds().Count;
        var activePresets = EffectCatalogStore.ListActivePresets(out _).Count;
        var activePersonal = AssetStore.List(out _).Count;
        var trash = EffectCatalogStore.ListTrash();

        _summaryText.Text = $"활성 카탈로그 · 기본/NEW {activeBuiltins}개 · 모션 프리셋 {activePresets}개 · 내 효과 {activePersonal}개 · 휴지통 {trash.Count}개";
        _trashList.ItemsSource = trash;
        _emptyTrashHint.Visibility = trash.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateTrashButtons();
    }

    private void UpdateTrashButtons()
    {
        var hasSelection = _trashList.SelectedItems.Count > 0;
        var hasAny = _trashList.Items.Count > 0;
        _restoreButton.IsEnabled = hasSelection;
        _deletePermanentButton.IsEnabled = hasSelection;
        _emptyTrashButton.IsEnabled = hasAny;
    }

    private void RestoreSelected()
    {
        var selected = _trashList.SelectedItems.OfType<CatalogTrashItem>().ToList();
        if (selected.Count == 0) return;
        var count = 0;
        foreach (var item in selected)
        {
            if (EffectCatalogStore.RestoreTrashItem(item)) count++;
        }
        RefreshList();
        Changed?.Invoke();
        _statusText.Text = $"휴지통에서 {count}개 항목을 복원했습니다.";
    }

    private void DeleteSelectedPermanently()
    {
        var selected = _trashList.SelectedItems.OfType<CatalogTrashItem>().ToList();
        if (selected.Count == 0) return;
        var message = selected.Count == 1
            ? $"‘{selected[0].Name}’ 파일을 디스크에서 영구 삭제할까요?\n(삭제 후에는 휴지통에서 복원할 수 없으며, 기본/번들 효과는 '기본 효과·프리셋 초기화'로만 되돌릴 수 있습니다.)"
            : $"선택한 {selected.Count}개 항목을 디스크에서 영구 삭제할까요?\n(삭제 후에는 휴지통에서 복원할 수 없습니다.)";
        if (MessageBox.Show(this, message, "영구 삭제 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var count = 0;
        foreach (var item in selected)
        {
            if (EffectCatalogStore.DeleteTrashItemPermanently(item)) count++;
        }
        RefreshList();
        Changed?.Invoke();
        _statusText.Text = $"{count}개 항목을 영구 삭제했습니다.";
    }

    private void EmptyTrashClicked()
    {
        if (_trashList.Items.Count == 0) return;
        if (MessageBox.Show(this,
            $"휴지통의 모든 항목({_trashList.Items.Count}개)을 영구 삭제할까요?\n삭제된 파일은 되돌릴 수 없습니다.",
            "휴지통 비우기 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var count = EffectCatalogStore.EmptyTrash();
        RefreshList();
        Changed?.Invoke();
        _statusText.Text = $"휴지통을 비웠습니다 ({count}개 영구 삭제).";
    }

    private void ResetDefaultsClicked()
    {
        if (MessageBox.Show(this,
            "영구 삭제했거나 휴지통에 보낸 기본 효과 53종과 번들 모션 프리셋 23종을 초기 상태로 복구할까요?\n(내 효과에 저장한 사용자 효과는 유지됩니다.)",
            "기본 효과·프리셋 초기화", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var restored = EffectCatalogStore.ResetDefaults();
        RefreshList();
        Changed?.Invoke();
        _statusText.Text = $"기본 효과·프리셋 초기화를 완료했습니다 (복구 {restored}개).";
    }

    private void ImportFiles(bool toPresets)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "LiveCG 효과 파일 (*.lcgeffect.json)|*.lcgeffect.json;*.json",
            Multiselect = true,
            Title = toPresets ? "모션 프리셋으로 추가할 효과 파일 선택" : "내 효과로 추가할 효과 파일 선택"
        };
        const string studioApproved = @"C:\LiveCG-Effect-Studio\approved";
        if (Directory.Exists(studioApproved)) dialog.InitialDirectory = studioApproved;

        if (dialog.ShowDialog(this) != true) return;
        ImportPluginPaths(dialog.FileNames, toPresets);
    }

    private void ImportPluginPaths(IEnumerable<string> paths, bool toPresets)
    {
        var imported = 0;
        var failed = new List<string>();
        foreach (var path in paths.Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                EffectCatalogStore.ImportPluginFile(path, toPresets);
                imported++;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                failed.Add(Path.GetFileName(path) + ": " + ex.Message);
            }
        }
        RefreshList();
        Changed?.Invoke();
        var targetLabel = toPresets ? "모션 프리셋" : "내 효과";
        _statusText.Text = failed.Count == 0
            ? $"{targetLabel}에 {imported}개 효과 파일을 추가했습니다."
            : $"{imported}개 추가, 실패 {failed.Count}개 · {failed[0]}";
    }

    private void OpenCatalogFolder()
    {
        try
        {
            EffectCatalogStore.EnsureSeeded();
            Directory.CreateDirectory(EffectCatalogStore.CatalogDirectoryPath);
            Process.Start(new ProcessStartInfo { FileName = EffectCatalogStore.CatalogDirectoryPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _statusText.Text = "폴더를 열지 못했습니다 · " + ex.Message;
        }
    }

    private void OnPluginDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPluginDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = ((string[])e.Data.GetData(DataFormats.FileDrop))
            .SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.lcgeffect.json") : [p])
            .ToArray();
        if (files.Length == 0) return;
        ImportPluginPaths(files, toPresets: false);
    }

    private static Button MakeButton(string content, string tooltip, RoutedEventHandler onClick)
    {
        var btn = new Button
        {
            Content = content,
            ToolTip = tooltip,
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 0, 6, 4),
            FontSize = 11,
            Background = Brush("#223647"),
            Foreground = Brush("#E8F3FA"),
            BorderBrush = Brush("#47677E"),
            BorderThickness = new Thickness(1)
        };
        btn.Click += onClick;
        return btn;
    }

    private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
}
