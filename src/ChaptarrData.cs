using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Emby.Plugins.Chaptarr
{
    /// <summary>Chaptarr couldn't be reached, or gave an answer that can't be used.</summary>
    public class ChaptarrException : Exception
    {
        public ChaptarrException(string message, int code = 0) : base(message)
        {
            Code = code;
        }

        public int Code { get; }
    }

    public enum MediaKind
    {
        Audiobook,
        Ebook,
    }

    public class FileMatch
    {
        public int BookId { get; set; }
        public int AuthorId { get; set; }
        /// <summary>
        /// How many files of the same type the book has. Those are parts, and one of each
        /// type are different formats of the whole book.
        /// </summary>
        public int Files { get; set; }
    }

    /// <summary>The series of each book in a library, by the ID in Emby.</summary>
    public class LibraryBooks
    {
        public int Minimum { get; set; }
        public Dictionary<long, IEnumerable<string>> Series { get; set; }
    }

    public class SeriesMatch
    {
        public string Name { get; set; } = "";
        public string Position { get; set; } = "";
        public List<string> All { get; set; } = new List<string>();
    }

    public class BookDetails
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public int AuthorId { get; set; }
        public string Author { get; set; } = "";
        public List<string> Narrators { get; set; } = new List<string>();
        public SeriesMatch Series { get; set; } = new SeriesMatch();
        public string Summary { get; set; } = "";
        public DateTimeOffset? Date { get; set; }
        /// <summary>Out of 10, or 0 if it isn't known.</summary>
        public float Rating { get; set; }
        public List<string> Genres { get; set; } = new List<string>();
        public string Cover { get; set; }
    }

    public class AuthorDetails
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string SortName { get; set; } = "";
        public string Summary { get; set; } = "";
        public List<string> Genres { get; set; } = new List<string>();
        public string Cover { get; set; }
    }

    public class SearchMatch
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Author { get; set; } = "";
        public string Narrator { get; set; } = "";
    }

    /// <summary>Reads JSON where anything can be missing or null.</summary>
    public static class Json
    {
        public static JsonElement Get(this JsonElement item, string name)
        {
            return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value)
                ? value : default;
        }

        public static string Text(this JsonElement item, string name)
        {
            var value = item.Get(name);
            return value.ValueKind == JsonValueKind.String ? value.GetString() : "";
        }

        public static int Number(this JsonElement item, string name)
        {
            var value = item.Get(name);
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;
        }

        public static IEnumerable<JsonElement> List(this JsonElement item, string name)
        {
            return item.Get(name).Items();
        }

        public static IEnumerable<JsonElement> Items(this JsonElement item)
        {
            return item.ValueKind == JsonValueKind.Array
                ? item.EnumerateArray() : Enumerable.Empty<JsonElement>();
        }

        public static List<string> Texts(this JsonElement item, string name)
        {
            return item.List(name).Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()).ToList();
        }
    }

    /// <summary>
    /// Understands Chaptarr's data. The rules are the same as in the Plex agent,
    /// Chaptarr.bundle, so both show a book in the same way.
    /// </summary>
    public static class ChaptarrData
    {
        // Every item in the library is one, so these say nothing
        private static readonly string[] IgnoredGenres = { "audiobook", "audiobooks" };

        // Series that only number the parts that a book was split into
        private static readonly Regex SplitSeriesName = new Regex(
            @"\bsplit\b|\b\d-in-\d\b", RegexOptions.IgnoreCase);

        // Series that cover more than the one that a book really belongs to
        private static readonly Regex WideSeriesName = new Regex(
            @"\buniverse\b|\bchronological\b|\b(publication|reading) order\b", RegexOptions.IgnoreCase);

        // The same series is often listed once for each order that it can be read in
        private static readonly Regex SeriesOrder = new Regex(
            @"[\s:(-]*\b(chronological|publication|reading|author's preferred)(\s+order)?\)?\s*$", RegexOptions.IgnoreCase);

        // Anything that isn't Latin letters, accents or normal punctuation
        private static readonly Regex OtherAlphabet = new Regex(@"[^\u0000-\u024f\u1e00-\u1eff\u2000-\u206f]");

        // Text

        /// <summary>Turns the HTML that some descriptions contain into plain text.</summary>
        public static string CleanHtml(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }
            value = Regex.Replace(value, @"<br\s*/?>|</p>|</li>", "\n", RegexOptions.IgnoreCase);
            value = Regex.Replace(value, @"<li[^>]*>", "\u2022 ", RegexOptions.IgnoreCase);
            value = Regex.Replace(value, @"</?[A-Za-z][^<>]*>", "");
            value = value.Replace("&nbsp;", " ").Replace("&quot;", "\"").Replace("&#39;", "'")
                .Replace("&apos;", "'").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");
            return Regex.Replace(value, @"\n{3,}", "\n\n").Trim();
        }

        /// <summary>Removes a trailing series part and "(Un)abridged" from a title.</summary>
        public static string SimplifyTitle(string title)
        {
            var simple = Regex.Replace(title, @", book [\w\s-]+\s*$", "", RegexOptions.IgnoreCase);
            simple = Regex.Replace(simple, @" *\(?\b(un)?abridged\)?\s*$", "", RegexOptions.IgnoreCase).Trim();
            return simple.Length > 0 ? simple : title;
        }

        /// <summary>Reduces a name to what matters when checking if two are the same.</summary>
        public static string CompareName(string value)
        {
            return Regex.Replace(value ?? "", @"[\W_]+", "").ToLowerInvariant();
        }

        /// <summary>Removes empty and repeated values, ignoring case, and keeps the order.</summary>
        public static List<string> Unique(IEnumerable<string> values)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return values.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0 && seen.Add(x)).ToList();
        }

        // Paths

        /// <summary>Uses "/" in Windows paths. A "\" is a normal character on Linux.</summary>
        public static string NormalisePath(string path)
        {
            path = (path ?? "").Trim();
            return Regex.IsMatch(path, @"^([A-Za-z]:|\\\\)") ? path.Replace('\\', '/') : path;
        }

        /// <summary>
        /// Changes a path as Emby sees it to how Chaptarr sees the same file.
        /// Does nothing unless both prefixes are set.
        /// </summary>
        public static string TranslatePath(string path, string embyPrefix, string chaptarrPrefix)
        {
            path = NormalisePath(path);
            if (string.IsNullOrWhiteSpace(embyPrefix) || string.IsNullOrWhiteSpace(chaptarrPrefix))
            {
                return path;
            }
            var from = NormalisePath(embyPrefix).TrimEnd('/');
            var to = NormalisePath(chaptarrPrefix).TrimEnd('/');
            // Only whole folder names: "/data/audio" isn't part of "/data/audiobooks"
            return path == from || path.StartsWith(from + "/", StringComparison.Ordinal)
                ? to + path.Substring(from.Length) : path;
        }

        private static readonly HashSet<string> AudioFiles = new HashSet<string>(
            "m4b m4a mp3 flac ogg opus aac wma mp4 aax aa wav mka".Split(' '), StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> EbookFiles = new HashSet<string>(
            "epub pdf mobi azw azw3 kepub fb2 cbz cbr cb7 cbt lit djvu".Split(' '), StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether a file can be a book, and isn't something like a cover.</summary>
        public static bool IsBookFile(string path, MediaKind kind)
        {
            var extension = Extension(path);
            return extension.Length > 0
                && (kind == MediaKind.Ebook ? EbookFiles : AudioFiles).Contains(extension.Substring(1));
        }

        /// <summary>Gets the type of a file, like ".epub".</summary>
        public static string Extension(string path)
        {
            var name = (path ?? "").Substring((path ?? "").LastIndexOf('/') + 1);
            var dot = name.LastIndexOf('.');
            return dot < 0 ? "" : name.Substring(dot).ToLowerInvariant();
        }

        // Series

        /// <summary>Splits "Name #4" into the name and the position in the series.</summary>
        public static KeyValuePair<string, string> SplitSeries(string value)
        {
            value = (value ?? "").Trim();
            var match = Regex.Match(value, @"^(.*?)\s*#\s*([^#]+)$");
            if (!match.Success)
            {
                return new KeyValuePair<string, string>(value, "");
            }
            var position = match.Groups[2].Value.Trim();
            // This can also list the parts of a split edition, like "7, 7 pt. 1/2"
            var number = Regex.Match(position, @"^[0-9]+(\.[0-9]+)?(-[0-9]+(\.[0-9]+)?)?[A-Za-z]?(?=,|\s|$)");
            return new KeyValuePair<string, string>(
                match.Groups[1].Value.Trim(), number.Success ? number.Value : position);
        }

        /// <summary>
        /// Finds the main series of a book and its position in that, and the names
        /// of all of its series. Chaptarr has them in order of position, with
        /// translations and split editions, and doesn't say which one matters.
        /// </summary>
        public static SeriesMatch PickSeries(JsonElement book)
        {
            var labels = book.Texts("seriesLabels");
            if (labels.Count == 0)
            {
                labels.Add(book.Text("seriesTitle"));
            }
            var found = labels.Where(x => x.Length > 0 && !SplitSeriesName.IsMatch(x)).Select(SplitSeries).ToList();
            if (!OtherAlphabet.IsMatch(book.Text("title")))
            {
                var latin = found.Where(x => !OtherAlphabet.IsMatch(x.Key)).ToList();
                // Unless there is nothing else
                found = latin.Count > 0 ? latin : found;
            }
            found = found.Where(x => x.Key.Length > 0).ToList();
            // This sort keeps the order of those with the same rank
            var best = found.OrderBy(x => x.Value.Length == 0 ? 2 : WideSeriesName.IsMatch(x.Key) ? 1 : 0)
                .FirstOrDefault();
            return new SeriesMatch
            {
                Name = best.Key ?? "",
                Position = best.Value ?? "",
                All = Unique(found.Select(x => x.Key)),
            };
        }

        /// <summary>Finds the collections that a book belongs in, which are all of its series.</summary>
        public static List<string> CollectionNames(SeriesMatch series, IEnumerable<string> skipped = null)
        {
            return Unique(series.All.Select(x => SeriesOrder.Replace(x, "")).Where(x => x.Length > 0))
                .Except(skipped ?? new string[0], StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Finds the series that have enough books in one of the libraries, but no collection
        /// yet. Those get the books of all the libraries.
        /// </summary>
        public static Dictionary<string, List<long>> MissingCollections(
            IEnumerable<LibraryBooks> libraries, IEnumerable<string> existing, IEnumerable<string> skipped)
        {
            var found = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
            var enough = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ignored = new HashSet<string>(existing.Concat(skipped), StringComparer.OrdinalIgnoreCase);
            foreach (var library in libraries)
            {
                var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var book in library.Series)
                {
                    foreach (var series in book.Value.Where(x => !string.IsNullOrWhiteSpace(x) && !ignored.Contains(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!found.TryGetValue(series, out var ids))
                        {
                            found[series] = ids = new List<long>();
                        }
                        ids.Add(book.Key);
                        counts.TryGetValue(series, out var count);
                        counts[series] = count + 1;
                    }
                }
                enough.UnionWith(counts.Where(x => x.Value >= Math.Max(library.Minimum, 1)).Select(x => x.Key));
            }
            return found.Where(x => enough.Contains(x.Key))
                .ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Splits a setting that has one value on each line.</summary>
        public static List<string> Lines(string value)
        {
            return (value ?? "").Split('\r', '\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        // Tags

        // What kind of recording it is. Chaptarr has an omnibus field, but that's also
        // on for many normal books
        private static readonly KeyValuePair<string, Regex>[] EditionTagRules =
        {
            TagRule("Abridged", @"\babridged\b"),
            TagRule("Dramatized", @"\bdramati[sz](ed|ation)\b|\b(audio|original) drama\b"),
            TagRule("Full Cast", @"\bfull[- ]cast\b"),
            TagRule("Omnibus", @"\bomnibus\b|\bbox(ed)? ?sets?\b|\bbooks?\s*\d+\s*(-|\u2013|to|&|and)\s*\d+"
                + @"|\bcomplete (series|collection|trilogy|saga|chronicles)\b"),
            TagRule("Publisher's Pack", @"\bpublisher.?s pack\b"),
            TagRule("Unabridged", @"\bunabridged\b"),
        };

        private static KeyValuePair<string, Regex> TagRule(string tag, string pattern)
        {
            return new KeyValuePair<string, Regex>(tag, new Regex(pattern, RegexOptions.IgnoreCase));
        }

        /// <summary>
        /// Finds the tags for a file, like "Full Cast". An omnibus has to be in the names,
        /// as a summary often mentions one that the book is also in.
        /// </summary>
        public static List<string> EditionTags(string path, IEnumerable<string> names, string summary,
            MediaKind kind = MediaKind.Audiobook)
        {
            var parts = (path ?? "").Split('/', '\\');
            var text = string.Join("\n", parts.Skip(Math.Max(0, parts.Length - 2)).Concat(names));
            // The others are all about recordings
            return EditionTagRules.Where(x => kind == MediaKind.Audiobook || x.Key == "Omnibus")
                .Where(x => x.Value.IsMatch(text)
                    || (x.Key != "Omnibus" && x.Key != "Publisher's Pack" && x.Value.IsMatch(summary ?? "")))
                .Select(x => x.Key).ToList();
        }

        // Fields

        /// <summary>Finds the edition that Chaptarr uses for a book.</summary>
        public static JsonElement PickEdition(JsonElement book, IList<JsonElement> editions)
        {
            var wanted = book.Text("foreignEditionId");
            if (wanted.Length > 0)
            {
                foreach (var edition in editions.Where(x => x.Text("foreignEditionId") == wanted))
                {
                    return edition;
                }
            }
            return editions.FirstOrDefault(x => x.Get("monitored").ValueKind == JsonValueKind.True);
        }

        /// <summary>
        /// Finds who reads this copy. The available narrators cover every edition of
        /// the book, so they only count when there is no choice between them.
        /// </summary>
        public static List<string> PickNarrators(JsonElement book, JsonElement edition)
        {
            foreach (var source in new[] { book, edition })
            {
                var names = Unique(source.Texts("narratorNames"));
                if (names.Count == 0)
                {
                    names = Unique(new[] { source.Text("narrator") });
                }
                if (names.Count > 0)
                {
                    return names;
                }
            }
            var available = Unique(book.Texts("availableNarrators"));
            return available.Count == 1 ? available : new List<string>();
        }

        /// <summary>Removes repeats and pointless genres. A limit of 0 means all of them.</summary>
        public static List<string> PickGenres(IEnumerable<string> genres, int limit, bool commonOnly = false)
        {
            genres = commonOnly ? Genres.Pick(genres) : genres;
            var found = Unique(genres).Where(x => !IgnoredGenres.Contains(x.ToLowerInvariant()));
            return (limit > 0 ? found.Take(limit) : found).ToList();
        }

        /// <summary>
        /// Finds the API path of a picture that Chaptarr has stored. The normal
        /// picture links need a login, the API ones use the key.
        /// </summary>
        public static string CoverPath(JsonElement item, string wantedType)
        {
            foreach (var image in item.List("images").Where(x => x.Text("coverType") == wantedType))
            {
                var match = Regex.Match(image.Text("url"), @"/MediaCover/(Books/)?([0-9]+)/([^/?]+)(\?.*)?$");
                if (!match.Success)
                {
                    continue;
                }
                var isBook = match.Groups[1].Success;
                // The full size author picture isn't kept, and the link is to a small one
                var name = isBook ? match.Groups[3].Value
                    : match.Groups[3].Value.Replace("poster-250", "poster-500");
                return ChaptarrClient.CoverApi + (isBook ? "book/" : "author/")
                    + match.Groups[2].Value + "/" + name + match.Groups[4].Value;
            }
            return null;
        }

        // How a book is shown

        /// <summary>Builds the title, with the subtitle unless it should be simple.</summary>
        public static string BookTitle(BookDetails book, bool simplify)
        {
            if (simplify)
            {
                return SimplifyTitle(book.Title);
            }
            return book.Subtitle.Length > 0
                && book.Title.IndexOf(book.Subtitle, StringComparison.OrdinalIgnoreCase) < 0
                ? book.Title + ": " + book.Subtitle : book.Title;
        }

        /// <summary>Sorts books in a series together, and in the right order.</summary>
        public static string BookSortTitle(BookDetails book, string title)
        {
            return book.Series.Name.Length > 0 && book.Series.Position.Length > 0
                ? book.Series.Name + ", Book " + book.Series.Position + " - " + title : title;
        }
    }
}
