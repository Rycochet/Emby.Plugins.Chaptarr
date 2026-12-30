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
        private readonly SemaphoreSlim _indexLock = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, KeyValuePair<DateTime, Task<JsonElement>>> _recent
            = new Dictionary<string, KeyValuePair<DateTime, Task<JsonElement>>>();

        private Dictionary<string, FileMatch> _index;
        private DateTime _loadedAt;
        private DateTime? _failedAt;
        private ChaptarrException _failure;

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

        /// <summary>Gets the list of files, loading it if it is too old.</summary>
        public async Task<IReadOnlyDictionary<string, FileMatch>> GetIndex(TimeSpan maxAge, CancellationToken cancel)
        {
            await _indexLock.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                var now = _clock();
                if (_index != null && now - _loadedAt <= maxAge)
                {
                    return _index;
                }
                if (_failedAt != null && now - _failedAt < IndexRetryAge)
                {
                    return _index ?? throw _failure;
                }
                try
                {
                    _index = await LoadIndex(cancel).ConfigureAwait(false);
                    _loadedAt = _clock();
                    _failedAt = null;
                }
                catch (ChaptarrException error)
                {
                    _failedAt = _clock();
                    _failure = error;
                    if (_index == null)
                    {
                        throw;
                    }
                    _logError("Using the old list of files: " + error.Message);
                }
                return _index;
            }
            finally
            {
                _indexLock.Release();
            }
        }

        /// <summary>
        /// Builds a list of every audiobook file. Asking Chaptarr for all books or
        /// authors at once is far too slow on a large library.
        /// </summary>
        private async Task<Dictionary<string, FileMatch>> LoadIndex(CancellationToken cancel)
        {
            var answer = await Get("/api/v1/book/ids?mediaType=audiobook&downloaded=true&includeUnmonitored=true",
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
            foreach (var book in index.Values.GroupBy(x => x.BookId))
            {
                var count = book.Count();
                foreach (var file in book)
                {
                    file.Files = count;
                }
            }
            _logInfo(string.Format(CultureInfo.InvariantCulture,
                "Chaptarr has {0} files for {1} audiobooks", index.Count, ids.Count));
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

        /// <summary>Finds which book and author a file belongs to, or null.</summary>
        public async Task<FileMatch> FindFile(string path, CancellationToken cancel)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }
            path = ChaptarrData.TranslatePath(path, _embyPrefix, _chaptarrPrefix);
            foreach (var age in new[] { IndexMaxAge, IndexMissAge })
            {
                var index = await GetIndex(age, cancel).ConfigureAwait(false);
                if (index.TryGetValue(path, out var found))
                {
                    return found;
                }
            }
            return null;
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

        public async Task<List<SearchMatch>> SearchBooks(string term, CancellationToken cancel)
        {
            var result = await Search(term, cancel).ConfigureAwait(false);
            return result.List("books").SelectMany(book => book.List("localAudiobookBooks").Select(copy =>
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
