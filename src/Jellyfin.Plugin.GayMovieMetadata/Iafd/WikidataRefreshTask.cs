using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.GayMovieMetadata;

public sealed class WikidataRefreshTask(WikidataIndex index) : IScheduledTask, IConfigurableScheduledTask
{
    public string Name => "Refresh Wikidata film index";
    public string Key => "GayMovieMetadataWikidata";
    public string Description => "Download public film titles, credits and IAFD film IDs from Wikidata.";
    public string Category => Plugin.DisplayName;
    public bool IsHidden => false;
    public bool IsEnabled => index.Enabled;
    public bool IsLogged => true;

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(0);
        await index.RefreshAsync(cancellationToken);
        progress.Report(100);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
        [new() { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromDays(7).Ticks }];
}
