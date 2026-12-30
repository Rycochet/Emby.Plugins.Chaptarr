using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Plugins.Chaptarr
{
    /// <summary>
    /// Everything that talks to Chaptarr. Nothing in here uses Emby's plugin API: it
    /// gets passed in what is needed, so it can be tested on its own.
    /// </summary>
    public class ChaptarrClient
    {
        public const string CoverApi = "/api/v1/mediacover/";

        /// <summary>How long the list of files is trusted for.</summary>
        public static readonly TimeSpan IndexMaxAge = TimeSpan.FromHours(1);
        /// <summary>A file that isn't in the list triggers a new one if it is older than this.</summary>
        public static readonly TimeSpan IndexMissAge = TimeSpan.FromMinutes(5);
        /// <summary>How long to wait after a failure before trying to load the list again.</summary>
        public static readonly TimeSpan IndexRetryAge = TimeSpan.FromMinutes(1);
        /// <summary>
        /// Emby asks for the same book for its tracks, its album and its pictures, all
        /// within a few seconds.
        /// </summary>
        public static readonly TimeSpan DetailsMaxAge = TimeSpan.FromSeconds(30);
        /// <summary>How many books to ask for the files of in one request.</summary>
        private const int BatchSize = 100;

        private readonly Func<string, CancellationToken, Task<string>> _fetch;
        private readonly Func<DateTime> _clock;
        private readonly Action<string> _logError;
        private readonly Action<string> _logInfo;
        private readonly string _embyPrefix;
        private readonly string _chaptarrPrefix;
        private readonly Dictionary<MediaKind, FileList> _files = new Dictionary<MediaKind, FileList>
        {
            [MediaKind.Audiobook] = new FileList(),
            [MediaKind.Ebook] = new FileList(),
        };
        private readonly Dictionary<string, KeyValuePair<DateTime, Task<JsonElement>>> _recent
            = new Dictionary<string, KeyValuePair<DateTime, Task<JsonElement>>>();

        /// <param name="fetch">Takes an API path, returns the body or throws a ChaptarrException.</param>
        public ChaptarrClient(
            Func<string, CancellationToken, Task<string>> fetch, Func<DateTime> clock,
            Action<string> logInfo, Action<string> logError,
            string embyPrefix = null, string chaptarrPrefix = null)
        {
            _fetch = fetch;
            _clock = clock;
            _logInfo = logInfo;
            _logError = logError;
            _embyPrefix = embyPrefix;
            _chaptarrPrefix = chaptarrPrefix;
            if (string.IsNullOrWhiteSpace(embyPrefix) != string.IsNullOrWhiteSpace(chaptarrPrefix))
            {
                logError("Only one of the two path settings is filled in, so neither is used. "
                    + "Fill in both, or leave both empty.");
            }
        }

        private async Task<JsonElement> Get(string path, CancellationToken cancel)
        {
            var body = await _fetch(path, cancel).ConfigureAwait(false);
            try
            {
                using (var document = JsonDocument.Parse(body))
                {
                    return document.RootElement.Clone();
                }
            }
            catch (JsonException)
            {
                throw new ChaptarrException("The answer wasn't from Chaptarr's API. Check that the URL "
                    + "goes straight to Chaptarr, and not to a login page");
            }
        }

        /// <summary>Gets something that is likely to be needed again in a moment.</summary>
        private async Task<JsonElement> GetRecent(string path, CancellationToken cancel)
        {
            Task<JsonElement> task;
            lock (_recent)
            {
                var now = _clock();
                foreach (var old in _recent.Where(x => now - x.Value.Key > DetailsMaxAge
                    || x.Value.Value.IsFaulted || x.Value.Value.IsCanceled).Select(x => x.Key).ToList())
                {
                    _recent.Remove(old);
                }
                if (_recent.TryGetValue(path, out var found))
                {
                    task = found.Value;
                }
                else
                {
                    // Others may be waiting for the same answer, so one that gives up can't stop it
                    task = Get(path, CancellationToken.None);
                    _recent[path] = new KeyValuePair<DateTime, Task<JsonElement>>(now, task);
                }
            }
            var result = await task.ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            return result;
        }

        // The list of files

        /// <summary>What Chaptarr has of one kind. They're apart as there can be far more ebooks.</summary>
        private class FileList
        {
            public readonly SemaphoreSlim Lock = new SemaphoreSlim(1, 1);
            public Dictionary<string, FileMatch> Files;
            /// <summary>Every folder that has one of the files somewhere in it.</summary>
            public HashSet<string> Folders;
            public DateTime LoadedAt;
            public TimeSpan LoadTime;
            public DateTime? FailedAt;
            public ChaptarrException Failure;

            public bool Has(string path) => Files.ContainsKey(path) || Folders.Contains(path);
        }

        private static TimeSpan Longest(TimeSpan first, TimeSpan second) => first > second ? first : second;

        /// <summary>
        /// Gets the list of files, loading it if it is too old. A list that takes long to
        /// load is used for longer.
        /// </summary>
        private async Task<FileList> GetFiles(MediaKind kind, bool missed, CancellationToken cancel)
        {
            var list = _files[kind];
            await list.Lock.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                var now = _clock();
                var maxAge = missed ? Longest(IndexMissAge, TimeSpan.FromTicks(list.LoadTime.Ticks * 5))
                    : Longest(IndexMaxAge, TimeSpan.FromTicks(list.LoadTime.Ticks * 15));
                if (list.Files != null && now - list.LoadedAt <= maxAge)
                {
                    return list;
                }
                if (list.FailedAt != null && now - list.FailedAt < IndexRetryAge)
                {
                    return list.Files != null ? list : throw list.Failure;
                }
                try
                {
                    var files = await LoadIndex(kind, cancel).ConfigureAwait(false);
                    var folders = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var path in files.Keys)
                    {
                        for (var end = path.LastIndexOf('/'); end > 0 && folders.Add(path.Substring(0, end));)
                        {
                            end = path.LastIndexOf('/', end - 1);
                        }
                    }
                    list.Folders = folders;
                    list.Files = files;
                    list.LoadedAt = _clock();
                    list.LoadTime = list.LoadedAt - now;
                    list.FailedAt = null;
                }
                catch (ChaptarrException error)
                {
                    list.FailedAt = _clock();
                    list.Failure = error;
                    if (list.Files == null)
                    {
                        throw;
                    }
                    _logError("Using the old list of files: " + error.Message);
                }
                return list;
            }
            finally
            {
                list.Lock.Release();
            }
        }

        /// <summary>
        /// Builds a list of every file. Asking Chaptarr for all books or authors at once
        /// is far too slow on a large library.
        /// </summary>
        private async Task<Dictionary<string, FileMatch>> LoadIndex(MediaKind kind, CancellationToken cancel)
        {
            var type = kind == MediaKind.Ebook ? "ebook" : "audiobook";
            var answer = await Get("/api/v1/book/ids?mediaType=" + type + "&downloaded=true&includeUnmonitored=true",
                cancel).ConfigureAwait(false);
            var ids = answer.Items().Select(x => x.GetInt32()).ToList();
            var index = new Dictionary<string, FileMatch>(StringComparer.Ordinal);
            for (var start = 0; start < ids.Count; start += BatchSize)
            {
                var files = await LoadFiles(ids.Skip(start).Take(BatchSize).ToList(), cancel).ConfigureAwait(false);
                foreach (var file in files.Where(x => x.Text("path").Length > 0))
                {
                    index[ChaptarrData.NormalisePath(file.Text("path"))] = new FileMatch
                    {
                        BookId = file.Number("bookId"),
                        AuthorId = file.Number("authorId"),
                    };
                }
            }
            foreach (var book in index.GroupBy(x => x.Value.BookId + ChaptarrData.Extension(x.Key)))
            {
                var count = book.Count();
                foreach (var file in book)
                {
                    file.Value.Files = count;
                }
            }
            _logInfo(string.Format(CultureInfo.InvariantCulture,
                "Chaptarr has {0} files for {1} {2}s", index.Count, ids.Count, type));
            return index;
        }

        /// <summary>
        /// Gets the files of some books. One book that was just deleted makes the whole
        /// request fail, so then it is split up to skip that one.
        /// </summary>
        private async Task<List<JsonElement>> LoadFiles(List<int> ids, CancellationToken cancel)
        {
            if (ids.Count == 0)
            {
                return new List<JsonElement>();
            }
            try
            {
                var answer = await Get("/api/v1/bookfile?" + string.Join("&", ids.Select(x => "bookId=" + x)),
                    cancel).ConfigureAwait(false);
                return answer.Items().ToList();
            }
            catch (ChaptarrException error) when (error.Code == 404)
            {
                if (ids.Count == 1)
                {
                    return new List<JsonElement>();
                }
            }
            var half = ids.Count / 2;
            var files = await LoadFiles(ids.Take(half).ToList(), cancel).ConfigureAwait(false);
            files.AddRange(await LoadFiles(ids.Skip(half).ToList(), cancel).ConfigureAwait(false));
            return files;
        }

        private string Translate(string path)
        {
            return ChaptarrData.TranslatePath(path, _embyPrefix, _chaptarrPrefix);
        }

        /// <summary>Finds which book and author a file belongs to, or null.</summary>
        public async Task<FileMatch> FindFile(string path, CancellationToken cancel,
            MediaKind kind = MediaKind.Audiobook)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }
            path = Translate(path);
            foreach (var missed in new[] { false, true })
            {
                var list = await GetFiles(kind, missed, cancel).ConfigureAwait(false);
                if (list.Files.TryGetValue(path, out var found))
                {
                    return found;
                }
            }
            return null;
        }

        /// <summary>
        /// Finds the files that Chaptarr doesn't know, and the folders without any that it
        /// does. If it knows nothing at all in the library, then something is wrong, like
        /// the path settings, so then it doesn't return any.
        /// </summary>
        public async Task<HashSet<string>> FindUnmatched(MediaKind kind, IEnumerable<string> libraryFolders,
            IEnumerable<string> paths, CancellationToken cancel)
        {
            var folders = libraryFolders.Select(x => Translate(x).TrimEnd('/')).ToList();
            var unmatched = paths.ToList();
            foreach (var missed in new[] { false, true })
            {
                var list = await GetFiles(kind, missed, cancel).ConfigureAwait(false);
                if (!folders.Any(list.Folders.Contains))
                {
                    return new HashSet<string>();
                }
                unmatched = unmatched.Where(x => !list.Has(Translate(x).TrimEnd('/'))).ToList();
                if (unmatched.Count == 0)
                {
                    break;
                }
            }
            return new HashSet<string>(unmatched, StringComparer.Ordinal);
        }

        // Details

        public async Task<BookDetails> GetBook(int id, int genreLimit, CancellationToken cancel,
            bool commonGenres = false)
        {
            var book = await GetRecent("/api/v1/book/" + id, cancel).ConfigureAwait(false);
            var editions = await GetRecent("/api/v1/edition?bookId=" + id, cancel).ConfigureAwait(false);
            var edition = ChaptarrData.PickEdition(book, editions.Items().ToList());
            var rating = book.Get("ratings").Get("value");
            var overview = book.Text("overview");
            var details = new BookDetails
            {
                Id = id,
                Title = book.Text("title").Trim(),
                Subtitle = edition.Text("subtitle").Trim(),
                AuthorId = book.Number("authorId"),
                Author = book.Get("author").Text("authorName").Trim(),
                Narrators = ChaptarrData.PickNarrators(book, edition),
                Series = ChaptarrData.PickSeries(book),
                Summary = ChaptarrData.CleanHtml(overview.Length > 0 ? overview : edition.Text("overview")),
                Rating = rating.ValueKind == JsonValueKind.Number
                    ? (float)Math.Min(Math.Round(rating.GetDouble() * 2, 1), 10) : 0,
                Genres = ChaptarrData.PickGenres(book.Texts("genres"), genreLimit, commonGenres),
                Cover = ChaptarrData.CoverPath(book, "cover"),
            };
            var date = book.Text("releaseDate");
            // An unknown date can be sent as the year 1
            if (date.Length >= 10 && DateTime.TryParseExact(date.Substring(0, 10), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year >= 1000)
            {
                details.Date = new DateTimeOffset(day, TimeSpan.Zero);
            }
            return details;
        }

        public async Task<AuthorDetails> GetAuthor(int id, int genreLimit, CancellationToken cancel,
            bool commonGenres = false)
        {
            var author = await GetRecent("/api/v1/author/" + id, cancel).ConfigureAwait(false);
            var name = author.Text("authorName").Trim();
            var sortName = author.Text("authorNameLastFirst").Trim();
            return new AuthorDetails
            {
                Id = id,
                Name = name,
                SortName = sortName.Length > 0 ? sortName : name,
                Summary = ChaptarrData.CleanHtml(author.Text("overview")),
                Genres = ChaptarrData.PickGenres(author.Texts("genres"), genreLimit, commonGenres),
                Cover = ChaptarrData.CoverPath(author, "poster"),
            };
        }

        // Searching, for when something is identified by hand

        public async Task<List<SearchMatch>> SearchBooks(string term, CancellationToken cancel,
            MediaKind kind = MediaKind.Audiobook)
        {
            var result = await Search(term, cancel).ConfigureAwait(false);
            var copies = kind == MediaKind.Ebook ? "localEbookBooks" : "localAudiobookBooks";
            return result.List("books").SelectMany(book => book.List(copies).Select(copy =>
                new SearchMatch
                {
                    Id = copy.Number("id"),
                    Name = copy.Text("title").Length > 0 ? copy.Text("title") : book.Text("title"),
                    Author = book.Text("authorName"),
                    Narrator = copy.Text("narrator"),
                })).ToList();
        }

        public async Task<List<SearchMatch>> SearchAuthors(string term, CancellationToken cancel)
        {
            var result = await Search(term, cancel).ConfigureAwait(false);
            return result.List("authors").Select(author => new SearchMatch
            {
                Id = author.Number("id"),
                Name = author.Text("authorName").Length > 0 ? author.Text("authorName") : author.Text("name"),
            }).ToList();
        }

        private Task<JsonElement> Search(string term, CancellationToken cancel)
        {
            return Get("/api/v1/library/search?limit=20&term=" + Uri.EscapeDataString(term), cancel);
        }
    }
}
