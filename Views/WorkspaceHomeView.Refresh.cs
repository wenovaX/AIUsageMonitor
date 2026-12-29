using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private readonly DetailRefreshState _detailRefresh = new();
    private readonly Grid _detailMist = new() { InputTransparent = true, IsClippedToBounds = true };
    private WorkspaceGaugeTile.RefreshPaint? _detailPaint;
    partial void PrepareDetailMist();

    private void ConfigureDetailRefresh()
    {
        DetailBody.Add(_detailMist);
        _detailMist.Loaded += (_, _) => RedrawDetailRefresh();
        _detailMist.SizeChanged += (_, _) => RedrawDetailRefresh();
        _detailMist.Unloaded += (_, _) => StopDetailRefresh();
    }

    private void RedrawDetailRefresh()
    {
        if (_selected.HasValue && SelectedAccount() is { } account)
            UpdateDetailRefresh(account, redraw: true);
    }

    private void UpdateDetailRefresh(ProviderAccount account, bool? failed = null, bool canceled = false, bool redraw = false)
    {
        if (_windowHidden || !IsLoaded || !IsVisible || !_detailMist.IsLoaded || !DetailMistReady)
            return;

        switch (_detailRefresh.Update(_selected, _presentedAccount, Key(account), account.IsRefreshing,
                    account.IsRefreshQueued, failed, canceled, redraw))
        {
            case DetailFeedback.Queued:
            case DetailFeedback.Running:
                PrepareDetailMist();
                _detailPaint ??= new WorkspaceGaugeTile.RefreshPaint(_detailMist, ShowDetailInfo);
                // A scrolled-off tile may already be recycled while its drawer stays open.
                var identity = WorkspaceProviderIdentity.For(account.Descriptor);
                var (outer, inner) = _tiles.TryGetValue(Key(account), out var tile)
                    ? tile.RefreshColors() : (identity.LongArc, identity.ShortArc);
                _detailPaint.Start(account.IsRefreshing, outer, inner);
                break;
            case DetailFeedback.Success:
            case DetailFeedback.Failure:
                _detailPaint?.Complete(failed == true);
                break;
            case DetailFeedback.Clear:
                StopDetailRefresh();
                break;
        }
    }

    private void ShowDetailInfo(bool visible, bool animate)
    {
        DetailContent.InputTransparent = !visible;
        SetDetailContentVisibility(visible, animate);
    }

    private void StopDetailRefresh()
    {
        _detailRefresh.Reset();
        _detailPaint?.Stop();
    }
}
