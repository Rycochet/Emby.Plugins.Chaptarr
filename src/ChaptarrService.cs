using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;

namespace Emby.Plugins.Chaptarr
{
    /// <summary>
    /// What all providers share: the connection, and finding the book or author that
    /// an item in Emby is.
    ///
    /// Only audio files have a path. Emby makes albums and artists from the names on
    /// those, and only passes on the name. The names come from this plugin, so it
    /// remembers what they were for. After a restart it looks at the files instead.
    /// </summary>
    public class ChaptarrService
    {
        /// <summary>Where Emby stores the ID, which is "b1" for a book or "a1" for an author.</summary>
        public const string ProviderId = "Chaptarr";

        // Following a redirect could send the key to somewhere else
        private static readonly HttpClient Http = new HttpClient(
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(60) };

        private static readonly SemaphoreSlim Requests = new SemaphoreSlim(4, 4);
        private static readonly object ClientLock = new object();
        private static ChaptarrClient _client;
        private static string _clientSettings;

        private static readonly ConcurrentDictionary<string, int> Albums = new ConcurrentDictionary<string, int>();
        private static readonly ConcurrentDictionary<string, int> Authors = new ConcurrentDictionary<string, int>();

        private static readonly ConcurrentDictionary<string, string> KeptSortNames = new ConcurrentDictionary<string, string>();

        private readonly ILibraryManager _library;

        public ChaptarrService(ILibraryManager library, ILogManager logManager)
        {
            _library = library;
            Log = logManager.GetLogger("Chaptarr");
        }

        public ILogger Log { get; }

        /// <summary>Sort titles to keep while Chaptarr can't be reached, by the ID in Emby.</summary>
        public ConcurrentDictionary<string, string> SortNames => KeptSortNames;

        public PluginOptions Options => Plugin.Instance.Options;

        // Connecting

        private static string BaseUrl(PluginOptions options)
        {
            var url = (options.ChaptarrUrl ?? "").Trim().TrimEnd('/');
            return url.Length > 0 && !url.Contains("://") ? "http://" + url : url;
        }

        /// <summary>Gets the shared client, or a new one if the settings have changed.</summary>
        public ChaptarrClient Client
        {
            get
            {
                var options = Options;
                var settings = string.Join("\n", BaseUrl(options), options.ApiKey, options.EmbyPath, options.ChaptarrPath);
                lock (ClientLock)
                {
                    if (_client == null || _clientSettings != settings)
                    {
                        Albums.Clear();
                        Authors.Clear();
                        _client = new ChaptarrClient(FetchText, () => DateTime.UtcNow,
                            x => Log.Info("{0}", x), x => Log.Error("{0}", x),
                            options.EmbyPath, options.ChaptarrPath);
                        _clientSettings = settings;
                    }
                    return _client;
                }
            }
        }

        private async Task<string> FetchText(string path, CancellationToken cancel)
        {
            using (var response = await Fetch(path, cancel).ConfigureAwait(false))
            {
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Gets something from Chaptarr. The key is only ever sent as a header, so it
        /// doesn't end up in a log or in Emby's database as part of a URL.
        /// </summary>
        private async Task<HttpResponseMessage> Fetch(string path, CancellationToken cancel)
        {
            var options = Options;
            var url = BaseUrl(options);
            var key = (options.ApiKey ?? "").Trim();
            if (url.Length == 0 || key.Length == 0)
            {
                throw new ChaptarrException("Chaptarr's URL and API key aren't both filled in");
            }
            await Requests.WaitAsync(cancel).ConfigureAwait(false);
            HttpResponseMessage response = null;
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, url + path))
                {
                    request.Headers.TryAddWithoutValidation("X-Api-Key", key);
                    response = await Http.SendAsync(request, cancel).ConfigureAwait(false);
                }
                var code = (int)response.StatusCode;
                if (code == 200)
                {
                    return response;
                }
                response.Dispose();
                if (code == 401)
                {
                    throw new ChaptarrException("Chaptarr refused the API key", code);
                }
                if (code >= 300 && code < 400)
                {
                    throw new ChaptarrException("The Chaptarr URL redirects to somewhere else. Use the address "
                        + "that goes straight to Chaptarr, and not through a login page", code);
                }
                throw new ChaptarrException("Chaptarr answered with error " + code + " for " + path, code);
            }
            catch (Exception error) when (!(error is ChaptarrException) && !cancel.IsCancellationRequested)
            {
                response?.Dispose();
                throw new ChaptarrException("Couldn't reach Chaptarr: " + error.GetBaseException().Message);
            }
            finally
            {
                Requests.Release();
            }
        }

        // Pictures

        public async Task<DynamicImageResponse> GetPicture(string coverPath, CancellationToken cancel)
        {
            using (var response = await Fetch(coverPath, cancel).ConfigureAwait(false))
            {
                var picture = new MemoryStream();
                await response.Content.CopyToAsync(picture).ConfigureAwait(false);
                picture.Position = 0;
                var result = new DynamicImageResponse { Stream = picture };
                result.SetFormatFromMimeType(response.Content.Headers.ContentType?.MediaType ?? "image/jpeg");
                return result;
            }
        }

        /// <summary>Whether a library gets the details of a type of item from Chaptarr.</summary>
        public static bool IsTurnedOn(LibraryOptions options, string type)
        {
            return options?.TypeOptions?.Any(x => x.Type == type
                && x.MetadataFetchers != null && x.MetadataFetchers.Contains(ProviderId)) == true;
        }

        // Finding what an item is

        public static int StoredId(IHasProviderIds item, char kind)
        {
            var value = item.GetProviderId(ProviderId);
            return !string.IsNullOrEmpty(value) && value[0] == kind && int.TryParse(value.Substring(1), out var id)
                ? id : 0;
        }

        private static string AlbumKey(string title, string author)
        {
            return title.Trim().ToLowerInvariant() + "\n" + (author ?? "").Trim().ToLowerInvariant();
        }

        public void Remember(string album, BookDetails book)
        {
            Albums[AlbumKey(album, book.Author)] = book.Id;
            if (book.AuthorId > 0)
            {
                Authors[ChaptarrData.CompareName(book.Author)] = book.AuthorId;
            }
        }

        public int RememberedAlbum(string name, string[] authors)
        {
            foreach (var author in authors ?? new string[0])
            {
                if (Albums.TryGetValue(AlbumKey(name ?? "", author), out var id))
                {
                    return id;
                }
            }
            return 0;
        }

        public int RememberedAuthor(string name)
        {
            return Authors.TryGetValue(ChaptarrData.CompareName(name), out var id) ? id : 0;
        }

        /// <summary>Finds the book of an album by its name, or 0.</summary>
        public async Task<int> FindAlbum(string name, string[] authors, CancellationToken cancel)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return 0;
            }
            authors = authors ?? new string[0];
            var known = RememberedAlbum(name, authors);
            if (known > 0)
            {
                return known;
            }
            var album = FindExistingAlbum(name, authors);
            return album == null ? 0 : await FindAlbum(album.InternalId, cancel).ConfigureAwait(false);
        }

        /// <summary>Finds the book of an album by its files, or 0.</summary>
        public async Task<int> FindAlbum(long albumId, CancellationToken cancel)
        {
            foreach (var track in Find(nameof(Audio), new InternalItemsQuery { AlbumIds = new[] { albumId } }))
            {
                var found = await Client.FindFile(track.Path, cancel).ConfigureAwait(false);
                if (found != null)
                {
                    return found.BookId;
                }
            }
            return 0;
        }

        /// <summary>
        /// Finds an author by name, or 0. Narrators and musicians are also artists in
        /// Emby, so it has to be the author of a file with the same name.
        /// </summary>
        public async Task<int> FindAuthor(string name, CancellationToken cancel)
        {
            var wanted = ChaptarrData.CompareName(name);
            if (wanted.Length == 0)
            {
                return 0;
            }
            if (Authors.TryGetValue(wanted, out var known))
            {
                return known;
            }
            var ids = Find(nameof(MusicArtist), new InternalItemsQuery { Name = name })
                .Select(x => x.InternalId).ToArray();
            if (ids.Length == 0)
            {
                return 0;
            }
            foreach (var track in Find(nameof(Audio), new InternalItemsQuery { AlbumArtistIds = ids, Limit = 50 }))
            {
                var found = await Client.FindFile(track.Path, cancel).ConfigureAwait(false);
                if (found == null)
                {
                    continue;
                }
                var author = await Client.GetAuthor(found.AuthorId, 0, cancel).ConfigureAwait(false);
                if (ChaptarrData.CompareName(author.Name) == wanted)
                {
                    Authors[wanted] = author.Id;
                    return author.Id;
                }
            }
            return 0;
        }

        // What Emby already has

        public Audio FindExistingFile(string path)
        {
            return string.IsNullOrEmpty(path) ? null
                : Find(nameof(Audio), new InternalItemsQuery { Path = path }).OfType<Audio>().FirstOrDefault();
        }

        public Book FindExistingBook(string path)
        {
            return string.IsNullOrEmpty(path) ? null
                : Find(nameof(Book), new InternalItemsQuery { Path = path }).OfType<Book>().FirstOrDefault();
        }

        /// <summary>Finds an album by its name and author, if there is only one.</summary>
        public MusicAlbum FindExistingAlbum(string name, string[] authors)
        {
            authors = authors ?? new string[0];
            var found = Find(nameof(MusicAlbum), new InternalItemsQuery { Name = name }).OfType<MusicAlbum>()
                .Where(x => authors.Length == 0
                    || x.AlbumArtists.Intersect(authors, StringComparer.OrdinalIgnoreCase).Any()).ToArray();
            return found.Length == 1 ? found[0] : null;
        }

        public MusicArtist FindExistingArtist(string name)
        {
            return Find(nameof(MusicArtist), new InternalItemsQuery { Name = name }).OfType<MusicArtist>()
                .FirstOrDefault();
        }

        private BaseItem[] Find(string type, InternalItemsQuery query)
        {
            query.IncludeItemTypes = new[] { type };
            query.Recursive = true;
            return _library.GetItemList(query);
        }
    }
}
