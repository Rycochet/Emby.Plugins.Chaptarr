using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace Emby.Plugins.Chaptarr
{
    /// <summary>
    /// Makes the collections for series that have enough books. Emby remembers the series
    /// of each book, but only makes a collection itself if the library's minimum is 1.
    /// It never changes or removes a collection.
    /// </summary>
    public class CollectionMaker
    {
        // The scan and the task can happen at the same time
        private static readonly SemaphoreSlim OneAtATime = new SemaphoreSlim(1);

        private readonly ILibraryManager _library;
        private readonly ICollectionManager _collections;
        private readonly ILogger _log;

        public CollectionMaker(ILibraryManager library, ICollectionManager collections, ILogManager logManager)
        {
            _library = library;
            _collections = collections;
            _log = logManager.GetLogger("Chaptarr");
        }

        public async Task Run(CancellationToken cancel)
        {
            var options = Plugin.Instance.Options;
            if (!options.CreateCollections)
            {
                return;
            }
            await OneAtATime.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                foreach (var folder in _library.GetVirtualFolders())
                {
                    var settings = folder.LibraryOptions;
                    if (settings != null && settings.ImportCollections && long.TryParse(folder.ItemId, out var id)
                        && ChaptarrService.IsTurnedOn(settings, nameof(MusicAlbum)))
                    {
                        await Run(id, settings.MinCollectionItems, options.SkippedSeries, cancel).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                OneAtATime.Release();
            }
        }

        private async Task Run(long folder, int minimum, string skipped, CancellationToken cancel)
        {
            var albums = Find(nameof(MusicAlbum), new[] { folder })
                .Where(x => ChaptarrService.StoredId(x, 'b') > 0).ToArray();
            var sortNames = albums.ToDictionary(x => x.InternalId, x => x.SortName);
            var books = albums.Select(x => new KeyValuePair<long, IEnumerable<string>>(x.InternalId,
                    _library.GetImportedCollections(x.InternalId, cancel).Select(y => y.Name)));
            var existing = Find(nameof(BoxSet), null).Select(x => x.Name);
            var missing = ChaptarrData.MissingCollections(books, minimum, existing, ChaptarrData.Lines(skipped));
            foreach (var series in missing)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    await _collections.CreateCollection(new CollectionCreationOptions
                    {
                        Name = series.Key,
                        ItemIdList = series.Value.ToArray(),
                    }).ConfigureAwait(false);
                }
                finally
                {
                    KeepSortNames(series.Value, sortNames);
                }
                _log.Info("Made the collection {0} with {1} books", series.Key, series.Value.Count);
            }
        }

        /// <summary>Puts the sort titles back, as Emby resets them when it adds books to a collection.</summary>
        private void KeepSortNames(IEnumerable<long> ids, IReadOnlyDictionary<long, string> sortNames)
        {
            foreach (var id in ids)
            {
                var item = _library.GetItemById(id);
                if (item != null && item.SortName != sortNames[id])
                {
                    item.SortName = sortNames[id];
                    item.UpdateToRepository(ItemUpdateType.MetadataEdit);
                }
            }
        }

        private BaseItem[] Find(string type, long[] ancestors)
        {
            var query = new InternalItemsQuery { IncludeItemTypes = new[] { type }, Recursive = true };
            if (ancestors != null)
            {
                query.AncestorIds = ancestors;
            }
            return _library.GetItemList(query);
        }
    }

    /// <summary>Makes the collections after each library scan.</summary>
    public class CollectionScanTask : ILibraryPostScanTask
    {
        private readonly CollectionMaker _maker;

        public CollectionScanTask(ILibraryManager library, ICollectionManager collections, ILogManager logManager)
        {
            _maker = new CollectionMaker(library, collections, logManager);
        }

        public Task Run(IProgress<double> progress, CancellationToken cancellationToken)
        {
            return _maker.Run(cancellationToken);
        }
    }

    /// <summary>Also makes them daily, as new books can be added without a full scan.</summary>
    public class CollectionTask : IScheduledTask
    {
        private readonly CollectionMaker _maker;

        public CollectionTask(ILibraryManager library, ICollectionManager collections, ILogManager logManager)
        {
            _maker = new CollectionMaker(library, collections, logManager);
        }

        public string Name => "Make audiobook series collections";

        public string Key => "ChaptarrCollections";

        public string Description => "Makes a collection for each series with enough audiobooks, "
            + "if that is turned on in the Chaptarr plugin.";

        public string Category => "Chaptarr";

        public Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            return _maker.Run(cancellationToken);
        }

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            return new[]
            {
                new TaskTriggerInfo
                {
                    Type = TaskTriggerInfo.TriggerDaily,
                    TimeOfDayTicks = TimeSpan.FromHours(5).Ticks,
                },
            };
        }
    }
}
