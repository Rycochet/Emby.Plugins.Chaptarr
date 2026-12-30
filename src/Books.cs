using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Providers;

namespace Emby.Plugins.Chaptarr
{
    /// <summary>
    /// The ebooks. Emby doesn't read anything from the files themselves. Its books can't
    /// have people either, so the author is the studio, which at least can be clicked.
    /// </summary>
    public class BookProvider : ChaptarrProvider<Book, BookInfo>,
        IRemoteMetadataProvider<Book, BookInfo>, IHasMetadataFeatures
    {
        public BookProvider(ILibraryManager library, ILogManager logManager) : base(library, logManager)
        {
        }

        public MetadataFeatures[] Features => new[] { MetadataFeatures.Collections };

        protected override async Task<bool> Fill(Book item, BookInfo info, CancellationToken cancel)
        {
            var file = await Service.Client.FindFile(info.Path, cancel, MediaKind.Ebook).ConfigureAwait(false);
            // One that Chaptarr doesn't know can still be identified by hand
            var id = file?.BookId ?? ChaptarrService.StoredId(info, 'b');
            if (id == 0)
            {
                Service.Log.Info("Not in Chaptarr: {0}", info.Path);
                return false;
            }
            var book = await Service.Client.GetBook(id, Service.Options.GenreLimit, cancel,
                Service.Options.CommonGenres).ConfigureAwait(false);
            if (book.Title.Length == 0)
            {
                return false;
            }
            var title = FillBook(item, book);
            // Several files of the same type are parts, so those need their own names to tell them apart
            if (file == null || file.Files == 1)
            {
                item.Name = title;
            }
            if (book.Author.Length > 0)
            {
                item.SetStudios(new[] { book.Author });
            }
            item.Tags = ChaptarrData.EditionTags(info.Path, new string[0], null, MediaKind.Ebook).ToArray();
            foreach (var collection in ChaptarrData.CollectionNames(book.Series,
                ChaptarrData.Lines(Service.Options.SkippedSeries)))
            {
                item.AddCollection(collection);
            }
            return true;
        }

        protected override Book FindExisting(BookInfo info)
        {
            return Service.FindExistingBook(info.Path);
        }

        protected override void Copy(Book from, Book to)
        {
            base.Copy(from, to);
            to.SetStudios(from.Studios);
            to.Tags = from.Tags;
            foreach (var collection in from.Collections)
            {
                to.AddCollection(collection.Name);
            }
        }

        protected override async Task<IEnumerable<RemoteSearchResult>> Search(string name, CancellationToken cancel)
        {
            var found = await Service.Client.SearchBooks(name, cancel, MediaKind.Ebook).ConfigureAwait(false);
            // Emby has nowhere else to show the author of these
            return found.Select(x => SearchResult(x, 'b', x.Author.Length > 0 ? "By " + x.Author : null));
        }
    }

    public class BookSortNameProvider : SortNameProvider<Book>
    {
        public BookSortNameProvider(ILibraryManager library, ILogManager logManager) : base(library, logManager)
        {
        }

        protected override async Task<int> FindId(Book item, CancellationToken cancel)
        {
            var file = await Service.Client.FindFile(item.Path, cancel, MediaKind.Ebook).ConfigureAwait(false);
            return file?.BookId ?? ChaptarrService.StoredId(item, 'b');
        }

        protected override async Task<string> FindSortName(Book item, int id, CancellationToken cancel)
        {
            return ChaptarrData.BookSortTitle(
                await Service.Client.GetBook(id, 0, cancel).ConfigureAwait(false), item.Name);
        }
    }
}
