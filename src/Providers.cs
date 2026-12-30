using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Providers;

namespace Emby.Plugins.Chaptarr
{
    public abstract class ChaptarrProvider<TItem, TInfo>
        where TItem : BaseItem, IHasLookupInfo<TInfo>, new()
        where TInfo : ItemLookupInfo, new()
    {
        protected ChaptarrProvider(ILibraryManager library, ILogManager logManager)
        {
            Service = new ChaptarrService(library, logManager);
        }

        public string Name => "Chaptarr";

        protected ChaptarrService Service { get; }

        /// <summary>Fills in the item, or returns false if Chaptarr doesn't know it.</summary>
        protected abstract Task<bool> Fill(TItem item, TInfo info, CancellationToken cancel);

        public async Task<MetadataResult<TItem>> GetMetadata(TInfo info, CancellationToken cancellationToken)
        {
            var result = new MetadataResult<TItem>();
            var item = new TItem();
            try
            {
                if (await Fill(item, info, cancellationToken).ConfigureAwait(false))
                {
                    result.Item = item;
                    result.HasMetadata = true;
                    result.Provider = Name;
                }
            }
            catch (ChaptarrException error)
            {
                Service.Log.Error("{0} not updated: {1}", info.Path ?? info.Name, error.Message);
                // Otherwise Emby can replace what it has with what is in the tags
                var existing = FindExisting(info);
                if (existing == null || string.IsNullOrEmpty(existing.GetProviderId(ChaptarrService.ProviderId)))
                {
                    throw;
                }
                result.Item = item;
                result.HasMetadata = true;
                result.Provider = Name;
                Copy(existing, item);
            }
            return result;
        }

        /// <summary>Finds what Emby already has for this, for when Chaptarr can't be reached.</summary>
        protected abstract TItem FindExisting(TInfo info);

        protected virtual void Copy(TItem from, TItem to)
        {
            to.SetProviderId(ChaptarrService.ProviderId, from.GetProviderId(ChaptarrService.ProviderId));
            to.Name = from.Name;
            to.Overview = from.Overview;
            to.PremiereDate = from.PremiereDate;
            to.ProductionYear = from.ProductionYear;
            to.CommunityRating = from.CommunityRating;
            to.SetGenres(from.Genres);
            // Emby has forgotten this by the time that SortNameProvider runs
            Service.SortNames[from.GetProviderId(ChaptarrService.ProviderId)] = from.SortName;
        }

        public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(TInfo searchInfo, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(searchInfo.Name))
            {
                return Enumerable.Empty<RemoteSearchResult>();
            }
            return await Search(searchInfo.Name, cancellationToken).ConfigureAwait(false);
        }

        protected virtual async Task<IEnumerable<RemoteSearchResult>> Search(string name, CancellationToken cancel)
        {
            var found = await Service.Client.SearchBooks(name, cancel).ConfigureAwait(false);
            return found.Select(x => SearchResult(x, 'b', x.Narrator.Length > 0 ? "Read by " + x.Narrator : null));
        }

        protected RemoteSearchResult SearchResult(SearchMatch match, char kind, string overview)
        {
            var result = new RemoteSearchResult
            {
                Name = match.Name,
                Overview = overview,
                SearchProviderName = Name,
                ProviderIds = new ProviderIdDictionary(),
            };
            result.ProviderIds[ChaptarrService.ProviderId] = kind.ToString() + match.Id;
            if (match.Author.Length > 0)
            {
                result.AlbumArtist = new RemoteSearchResult { Name = match.Author };
            }
            return result;
        }

        public Task<HttpResponseInfo> GetImageResponse(string url, CancellationToken cancellationToken)
        {
            // The search results don't have any
            throw new NotSupportedException();
        }

        /// <summary>Fills in what a book's album and its files have in common.</summary>
        protected string FillBook(BaseItem item, BookDetails book)
        {
            var title = ChaptarrData.BookTitle(book, Service.Options.SimplifyTitles);
            item.SetProviderId(ChaptarrService.ProviderId, "b" + book.Id);
            item.Overview = book.Summary.Length > 0 ? book.Summary : null;
            item.PremiereDate = book.Date;
            item.ProductionYear = book.Date?.Year;
            item.CommunityRating = book.Rating > 0 ? book.Rating : (float?)null;
            item.SetGenres(book.Genres);
            return title;
        }

        protected static LinkedItemInfo[] Links(IEnumerable<string> names)
        {
            return names.Where(x => x.Length > 0).Select(x => new LinkedItemInfo { Name = x }).ToArray();
        }
    }

    /// <summary>
    /// The files. This is where a book is recognised, and also decides which album and
    /// author Emby puts it under.
    /// </summary>
    public class AudioProvider : ChaptarrProvider<Audio, SongInfo>, IRemoteMetadataProvider<Audio, SongInfo>
    {
        public AudioProvider(ILibraryManager library, ILogManager logManager) : base(library, logManager)
        {
        }

        /// <summary>Leaves out the files that Chaptarr doesn't know from the log.</summary>
        public bool Quiet { get; set; }

        protected override async Task<bool> Fill(Audio item, SongInfo info, CancellationToken cancel)
        {
            var file = await Service.Client.FindFile(info.Path, cancel).ConfigureAwait(false);
            // One that Chaptarr doesn't know can still be identified by hand
            var id = file?.BookId ?? ChaptarrService.StoredId(info, 'b');
            if (id == 0)
            {
                if (!Quiet)
                {
                    Service.Log.Info("Not in Chaptarr: {0}", info.Path);
                }
                return false;
            }
            var book = await Service.Client.GetBook(id, Service.Options.GenreLimit, cancel,
                Service.Options.CommonGenres).ConfigureAwait(false);
            if (book.Title.Length == 0)
            {
                return false;
            }
            var title = FillBook(item, book);
            // The parts of a book need their own names to tell them apart
            if (file == null || file.Files == 1)
            {
                item.Name = title;
            }
            item.Album = title;
            if (book.Author.Length > 0)
            {
                item.ArtistItems = Links(new[] { book.Author });
                item.AlbumArtistItems = Links(new[] { book.Author });
            }
            if (book.Narrators.Count > 0)
            {
                item.Composers = Links(book.Narrators);
            }
            item.Tags = ChaptarrData.EditionTags(info.Path, book.Narrators, book.Summary).ToArray();
            Service.Remember(title, book);
            return true;
        }

        protected override Audio FindExisting(SongInfo info)
        {
            return Service.FindExistingFile(info.Path);
        }

        protected override void Copy(Audio from, Audio to)
        {
            base.Copy(from, to);
            to.Album = from.Album;
            to.ArtistItems = Links(from.Artists);
            to.AlbumArtistItems = Links(from.AlbumArtists);
            to.Composers = Links(from.Composers.Select(x => x.Name));
            to.Tags = from.Tags;
        }
    }

    /// <summary>
    /// Fills in the files again after the normal providers. Those only fill in what is
    /// missing when a refresh doesn't replace everything, and by then Emby has already
    /// put back what is in the tags.
    /// </summary>
    public class AudioKeeper : ICustomMetadataProvider<Audio>
    {
        private readonly AudioProvider _provider;

        public AudioKeeper(ILibraryManager library, ILogManager logManager)
        {
            _provider = new AudioProvider(library, logManager) { Quiet = true };
        }

        public string Name => "Chaptarr";

        public async Task<ItemUpdateType> FetchAsync(MetadataResult<Audio> itemResult, MetadataRefreshOptions options,
            LibraryOptions libraryOptions, CancellationToken cancellationToken)
        {
            var item = itemResult.Item;
            // This is also called for the files of other libraries, like music
            if (item == null || item.IsLocked || !ChaptarrService.IsTurnedOn(libraryOptions, nameof(Audio)))
            {
                return ItemUpdateType.None;
            }
            var info = new SongInfo { Path = item.Path, Name = item.Name, ProviderIds = item.ProviderIds };
            MetadataResult<Audio> found;
            try
            {
                found = await _provider.GetMetadata(info, cancellationToken).ConfigureAwait(false);
            }
            catch (ChaptarrException)
            {
                // Already in the log, and there was nothing from Chaptarr to keep
                return ItemUpdateType.None;
            }
            return found.HasMetadata && Apply(found.Item, item) ? ItemUpdateType.MetadataDownload : ItemUpdateType.None;
        }

        /// <summary>Copies what Chaptarr has, and returns whether that changed anything.</summary>
        private static bool Apply(Audio from, Audio to)
        {
            var changed = false;

            void Set<T>(bool locked, T value, T existing, Action<T> set)
            {
                if (!locked && value != null && !Equals(value, existing))
                {
                    set(value);
                    changed = true;
                }
            }

            void SetLinks(bool locked, LinkedItemInfo[] value, LinkedItemInfo[] existing, Action<LinkedItemInfo[]> set)
            {
                if (!locked && value != null && value.Length > 0
                    && !value.Select(x => x.Name).SequenceEqual((existing ?? new LinkedItemInfo[0]).Select(x => x.Name)))
                {
                    set(value);
                    changed = true;
                }
            }

            Set(false, from.GetProviderId(ChaptarrService.ProviderId), to.GetProviderId(ChaptarrService.ProviderId),
                x => to.SetProviderId(ChaptarrService.ProviderId, x));
            Set(to.IsFieldLocked(MetadataFields.Name), string.IsNullOrEmpty(from.Name) ? null : from.Name, to.Name,
                x => to.Name = x);
            Set(to.IsFieldLocked(MetadataFields.Overview), from.Overview, to.Overview, x => to.Overview = x);
            Set(false, from.Album, to.Album, x => to.Album = x);
            Set(false, from.PremiereDate, to.PremiereDate, x => to.PremiereDate = x);
            Set(false, from.ProductionYear, to.ProductionYear, x => to.ProductionYear = x);
            Set(false, from.CommunityRating, to.CommunityRating, x => to.CommunityRating = x);
            // Emby only has the genres and tags of the file here for some kinds of refresh, so
            // using those as well would make them come and go
            if (!to.IsFieldLocked(MetadataFields.Genres) && !from.Genres.SequenceEqual(to.Genres))
            {
                to.SetGenres(from.Genres);
                changed = true;
            }
            var tags = from.Tags ?? new string[0];
            if (!to.IsFieldLocked(MetadataFields.Tags) && !tags.SequenceEqual(to.Tags ?? new string[0]))
            {
                to.Tags = tags;
                changed = true;
            }
            SetLinks(false, from.ArtistItems, to.ArtistItems, x => to.ArtistItems = x);
            SetLinks(false, from.AlbumArtistItems, to.AlbumArtistItems, x => to.AlbumArtistItems = x);
            SetLinks(false, from.Composers, to.Composers, x => to.Composers = x);
            return changed;
        }
    }

    /// <summary>The books.</summary>
    public class AlbumProvider : ChaptarrProvider<MusicAlbum, AlbumInfo>,
        IRemoteMetadataProvider<MusicAlbum, AlbumInfo>, IHasMetadataFeatures
    {
        public AlbumProvider(ILibraryManager library, ILogManager logManager) : base(library, logManager)
        {
        }

        public MetadataFeatures[] Features => new[] { MetadataFeatures.Collections };

        protected override async Task<bool> Fill(MusicAlbum item, AlbumInfo info, CancellationToken cancel)
        {
            var id = await Service.FindAlbum(info.Name, info.AlbumArtists, cancel).ConfigureAwait(false);
            id = id > 0 ? id : ChaptarrService.StoredId(info, 'b');
            if (id == 0)
            {
                return false;
            }
            var book = await Service.Client.GetBook(id, Service.Options.GenreLimit, cancel,
                Service.Options.CommonGenres).ConfigureAwait(false);
            if (book.Title.Length == 0)
            {
                return false;
            }
            item.Name = FillBook(item, book);
            foreach (var collection in ChaptarrData.CollectionNames(book.Series,
                ChaptarrData.Lines(Service.Options.SkippedSeries)))
            {
                item.AddCollection(collection);
            }
            return true;
        }

        protected override MusicAlbum FindExisting(AlbumInfo info)
        {
            return Service.FindExistingAlbum(info.Name, info.AlbumArtists);
        }

        protected override void Copy(MusicAlbum from, MusicAlbum to)
        {
            base.Copy(from, to);
            foreach (var collection in from.Collections)
            {
                to.AddCollection(collection.Name);
            }
        }
    }

    /// <summary>The authors.</summary>
    public class ArtistProvider : ChaptarrProvider<MusicArtist, ArtistInfo>, IRemoteMetadataProvider<MusicArtist, ArtistInfo>
    {
        public ArtistProvider(ILibraryManager library, ILogManager logManager) : base(library, logManager)
        {
        }

        protected override async Task<bool> Fill(MusicArtist item, ArtistInfo info, CancellationToken cancel)
        {
            var id = await Service.FindAuthor(info.Name, cancel).ConfigureAwait(false);
            id = id > 0 ? id : ChaptarrService.StoredId(info, 'a');
            if (id == 0)
            {
                return false;
            }
            var author = await Service.Client.GetAuthor(id, Service.Options.GenreLimit, cancel,
                Service.Options.CommonGenres).ConfigureAwait(false);
            item.SetProviderId(ChaptarrService.ProviderId, "a" + id);
            item.Overview = author.Summary.Length > 0 ? author.Summary : null;
            item.SetGenres(author.Genres);
            return true;
        }

        protected override MusicArtist FindExisting(ArtistInfo info)
        {
            return Service.FindExistingArtist(info.Name);
        }

        protected override async Task<IEnumerable<RemoteSearchResult>> Search(string name, CancellationToken cancel)
        {
            var found = await Service.Client.SearchAuthors(name, cancel).ConfigureAwait(false);
            return found.Select(x => SearchResult(x, 'a', null));
        }
    }

    /// <summary>
    /// Covers, and pictures of authors. This hands over the pictures themselves. With only
    /// a link, Emby can decide to get it later, without the key that Chaptarr wants.
    /// </summary>
    public class ImageProvider : IDynamicImageProvider
    {
        private readonly ChaptarrService _service;

        public ImageProvider(ILibraryManager library, ILogManager logManager)
        {
            _service = new ChaptarrService(library, logManager);
        }

        public string Name => "Chaptarr";

        public bool Supports(BaseItem item)
        {
            return item is MusicAlbum || item is MusicArtist || item is Audio || item is Book;
        }

        public ImageType[] GetSupportedImages(BaseItem item)
        {
            return new[] { ImageType.Primary };
        }

        public async Task<DynamicImageResponse> GetImage(
            BaseMetadataResult itemResult, ImageType type, CancellationToken cancellationToken)
        {
            var item = itemResult.BaseItem;
            try
            {
                var cover = await FindCover(item, cancellationToken).ConfigureAwait(false);
                return cover == null ? NoPicture()
                    : await _service.GetPicture(cover, cancellationToken).ConfigureAwait(false);
            }
            catch (ChaptarrException error)
            {
                _service.Log.Error("No picture for {0}: {1}", item.Path ?? item.Name, error.Message);
                return NoPicture();
            }
        }

        /// <summary>Emby logs an error if it gets null instead.</summary>
        private static DynamicImageResponse NoPicture()
        {
            return new DynamicImageResponse();
        }

        private async Task<string> FindCover(BaseItem item, CancellationToken cancel)
        {
            if (item is MusicArtist)
            {
                var author = ChaptarrService.StoredId(item, 'a');
                author = author > 0 ? author : await _service.FindAuthor(item.Name, cancel).ConfigureAwait(false);
                return author == 0 ? null
                    : (await _service.Client.GetAuthor(author, 0, cancel).ConfigureAwait(false)).Cover;
            }
            var book = item is Audio || item is Book
                ? (await _service.Client.FindFile(item.Path, cancel,
                    item is Book ? MediaKind.Ebook : MediaKind.Audiobook).ConfigureAwait(false))?.BookId ?? 0
                : await _service.FindAlbum(item.InternalId, cancel).ConfigureAwait(false);
            book = book > 0 ? book : ChaptarrService.StoredId(item, 'b');
            return book == 0 ? null : (await _service.Client.GetBook(book, 0, cancel).ConfigureAwait(false)).Cover;
        }
    }

    /// <summary>
    /// Sets the sort titles. Emby ignores those from the normal providers, so this runs
    /// after them. It leaves alone anything that didn't come from Chaptarr.
    /// </summary>
    public abstract class SortNameProvider<TItem> : ICustomMetadataProvider<TItem>
        where TItem : BaseItem
    {
        protected SortNameProvider(ILibraryManager library, ILogManager logManager)
        {
            Service = new ChaptarrService(library, logManager);
        }

        public string Name => "Chaptarr";

        protected ChaptarrService Service { get; }

        /// <summary>
        /// Finds the ID in Chaptarr, or 0. A new item doesn't have it yet at this point,
        /// but then it has just been recognised.
        /// </summary>
        protected abstract Task<int> FindId(TItem item, CancellationToken cancel);

        protected abstract Task<string> FindSortName(TItem item, int id, CancellationToken cancel);

        public async Task<ItemUpdateType> FetchAsync(MetadataResult<TItem> itemResult, MetadataRefreshOptions options,
            LibraryOptions libraryOptions, CancellationToken cancellationToken)
        {
            var item = itemResult.Item;
            if (item == null || item.IsLocked || item.IsFieldLocked(MetadataFields.SortName))
            {
                return ItemUpdateType.None;
            }
            try
            {
                var id = await FindId(item, cancellationToken).ConfigureAwait(false);
                if (id == 0)
                {
                    return ItemUpdateType.None;
                }
                var sortName = await FindSortName(item, id, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrEmpty(sortName))
                {
                    return ItemUpdateType.None;
                }
                // Even if it looks the same, as Emby can be about to replace it
                item.SortName = sortName;
                return ItemUpdateType.MetadataDownload;
            }
            catch (ChaptarrException error)
            {
                Service.Log.Error("No sort title for {0}: {1}", item.Name, error.Message);
                if (Service.SortNames.TryRemove(
                    item.GetProviderId(ChaptarrService.ProviderId) ?? "", out var existing))
                {
                    item.SortName = existing;
                    return ItemUpdateType.MetadataDownload;
                }
                return ItemUpdateType.None;
            }
        }
    }

    public class AlbumSortNameProvider : SortNameProvider<MusicAlbum>
    {
        public AlbumSortNameProvider(ILibraryManager library, ILogManager logManager) : base(library, logManager)
        {
        }

        protected override Task<int> FindId(MusicAlbum item, CancellationToken cancel)
        {
            var id = ChaptarrService.StoredId(item, 'b');
            return Task.FromResult(id > 0 ? id : Service.RememberedAlbum(item.Name, item.AlbumArtists));
        }

        protected override async Task<string> FindSortName(MusicAlbum item, int id, CancellationToken cancel)
        {
            return ChaptarrData.BookSortTitle(
                await Service.Client.GetBook(id, 0, cancel).ConfigureAwait(false), item.Name);
        }
    }

    public class ArtistSortNameProvider : SortNameProvider<MusicArtist>
    {
        public ArtistSortNameProvider(ILibraryManager library, ILogManager logManager) : base(library, logManager)
        {
        }

        protected override Task<int> FindId(MusicArtist item, CancellationToken cancel)
        {
            var id = ChaptarrService.StoredId(item, 'a');
            return Task.FromResult(id > 0 ? id : Service.RememberedAuthor(item.Name));
        }

        protected override async Task<string> FindSortName(MusicArtist item, int id, CancellationToken cancel)
        {
            return Service.Options.SortAuthorsByLastName
                ? (await Service.Client.GetAuthor(id, 0, cancel).ConfigureAwait(false)).SortName : item.Name;
        }
    }

    /// <summary>Shows the ID in Emby's metadata editor.</summary>
    public class ChaptarrExternalId : IExternalId
    {
        public string Name => "Chaptarr";

        public string Key => ChaptarrService.ProviderId;

        public string UrlFormatString => null;

        public bool Supports(IHasProviderIds item)
        {
            return item is MusicAlbum || item is MusicArtist || item is Audio || item is Book;
        }
    }
}
