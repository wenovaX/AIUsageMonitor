using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private async Task ShowRefreshFrameAsync(RefreshTrace trace, AiProvider? provider = null)
    {
        if (_windowHidden || !IsVisible || !IsLoaded) return;
        bool rendered = await InputFeedback.AfterFrameAsync(this);
#if WINDOWS
        SessionLog.Record(rendered ? SessionEvent.RefreshFrame : SessionEvent.RefreshFrameFallback,
            provider: provider, trace: trace);
#endif
    }

    // The drawer, card menu, triple click and reset-due button share this path.
    // A rejected probe gets no queue event, so it must clear its own preview.
    internal async Task RefreshAccountAsync(AiProvider provider, string id, RefreshSource source,
        Func<RefreshTrace, Task> refresh)
    {
        if (_refreshBusy || _viewModel.BeginRefreshPreview(provider, id) is not { } preview) return;
        var trace = RefreshTrace.Start(source);
        try
        {
            UpdateRefreshButton();
            PaintAccountRefresh(preview, failed: false, canceled: true);
            await ShowRefreshFrameAsync(trace, provider);
            await refresh(trace);
        }
        finally
        {
            if (_viewModel.EndRefreshPreview(preview))
            {
                UpdateRefreshButton();
                if (_viewModel.Find(provider, id) is { } current)
                    PaintAccountRefresh(current, current.HasError, canceled: true);
            }
        }
    }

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
