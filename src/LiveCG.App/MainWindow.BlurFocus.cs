using System.Windows;
using LiveCG.Core;

namespace LiveCG.App;

public partial class MainWindow
{
    private void EditBlurFocus(object sender, RoutedEventArgs e)
    {
        if (_busy || _current is not { } job) return;
        if (job.Regions.Count == 0 && job.BlurFocus is null)
        {
            Notify("먼저 강조할 영역을 하나 이상 직접 지정하세요.");
            return;
        }
        StopPlayback();
        try
        {
            var editor = new BlurFocusWindow(job, _region?.Id, ResolvedVideo.Fps)
            {
                Owner = this,
                SnapPlacement = _workspace.HighlightPlacementSnap
            };
            var applied = editor.ShowDialog() == true;
            if (_workspace.HighlightPlacementSnap != editor.SnapPlacement)
            {
                _workspace.HighlightPlacementSnap = editor.SnapPlacement;
                SaveWorkspace();
            }
            if (!applied) return;
            job.BlurFocus = editor.Result;
            MarkEdited();
            RefreshTimeline();
            UpdateJobEffectButtons();
            Notify(job.BlurFocus is null ? "순차 블러 강조 해제" : "순차 블러 강조 적용 · OBS 단축키로 전환 (01 창에서 효과 복사로 다른 자료에도 적용 가능)");
        }
        catch (Exception error) { Error(error); }
    }
}
