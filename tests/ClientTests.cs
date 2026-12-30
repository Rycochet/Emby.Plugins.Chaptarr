using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Emby.Plugins.Chaptarr.Tests
{
    // All of the data in here is made up
    public class FakeChaptarr
    {
        public SortedDictionary<int, (int Author, string Path)[]> Files = new();
        public Dictionary<string, string> Answers = new();
        public HashSet<int> Missing = new();
        public List<string> Requests = new();
        public List<string> Errors = new();
        public ChaptarrException Error;
        public string Raw;
        public DateTime Now = new(2020, 1, 1);

        public ChaptarrClient Client(string emby = null, string chaptarr = null)
        {
            return new ChaptarrClient(Fetch, () => Now, _ => { }, Errors.Add, emby, chaptarr);
        }

        public FakeChaptarr File(int book, int author, params string[] paths)
        {
            Files[book] = paths.Select(x => (author, x)).ToArray();
            return this;
        }

        public int Count(string start) => Requests.Count(x => x.StartsWith(start));

        private Task<string> Fetch(string path, CancellationToken cancel)
        {
            Requests.Add(path);
            if (Error != null)
            {
                throw Error;
            }
            if (Raw != null)
            {
                return Task.FromResult(Raw);
            }
            if (Answers.TryGetValue(path, out var answer))
            {
                return Task.FromResult(answer);
            }
            if (path.StartsWith("/api/v1/book/ids?"))
            {
                return Task.FromResult(JsonSerializer.Serialize(Files.Keys));
            }
            if (path.StartsWith("/api/v1/bookfile?"))
            {
                var ids = path.Split('?')[1].Split('&').Select(x => int.Parse(x.Split('=')[1])).ToList();
                if (ids.Any(Missing.Contains))
                {
                    throw new ChaptarrException("gone", 404);
                }
                return Task.FromResult(JsonSerializer.Serialize(ids.SelectMany(id => Files[id]
                    .Select(x => new { bookId = id, authorId = x.Author, path = x.Path }))));
            }
            throw new ChaptarrException("no answer for " + path, 404);
        }
    }

    public class UnmatchedTests
    {
        private static readonly string[] Library = { "/b" };

        private static async Task<string> Unmatched(ChaptarrClient client, params string[] paths)
        {
            return string.Join("|", await client.FindUnmatched(MediaKind.Ebook, Library, paths, default));
        }

        [Fact]
        public async Task OnlyReturnsWhatChaptarrDoesNotKnow()
        {
            var client = new FakeChaptarr().File(1, 7, "/b/One/First/1.epub").Client();
            Assert.Equal("", await Unmatched(client, "/b", "/b/One", "/b/One/First", "/b/One/First/1.epub"));
            Assert.Equal("/b/Two|/b/One/Fir|/b/One/First/2.epub",
                await Unmatched(client, "/b/Two", "/b/One", "/b/One/Fir", "/b/One/First/2.epub", "/b/One/First/1.epub"));
        }

        [Fact]
        public async Task NothingIsUnmatchedWithoutAnyMatches()
        {
            Assert.Equal("", await Unmatched(new FakeChaptarr().Client(), "/b/One"));
            Assert.Equal("", await Unmatched(new FakeChaptarr().File(1, 7, "/other/1.epub").Client(), "/b/One"));
        }

        // People keep their books in all kinds of folders
        [Theory]
        [InlineData("/b/1.epub", "/b/2.epub", "/b/2.epub")]
        [InlineData("/b/One/1.epub", "/b/One/2.epub", "/b/One/2.epub")]
        [InlineData("/b/One/Saga/01 - First (12)/1 - One.epub", "/b/One/Saga/02 - Second (13)", "/b/One/Saga/02 - Second (13)")]
        [InlineData("/b/Books/A-F/One/1.epub", "/b/Books/A-F", "")]
        [InlineData("/b/One.Two/1.epub", "/b/One", "/b/One")]
        public async Task AnyFolderLayout(string known, string other, string expected)
        {
            var client = new FakeChaptarr().File(1, 7, known).Client();
            Assert.Equal(expected, await Unmatched(client, known, other));
        }

        [Fact]
        public async Task WindowsPaths()
        {
            var client = new FakeChaptarr().File(1, 7, @"D:\Books\One\1.epub").Client();
            var found = await client.FindUnmatched(MediaKind.Ebook, new[] { @"D:\Books\" },
                new[] { @"D:\Books\One", @"D:\Books\One\1.epub", @"D:\Books\Two" }, default);
            Assert.Equal(new[] { @"D:\Books\Two" }, found);
        }

        [Fact]
        public async Task FormatsAreNotParts()
        {
            var client = new FakeChaptarr().File(1, 7, "/b/1.epub", "/b/1.PDF")
                .File(2, 7, "/b/2a.epub", "/b/2b.epub", "/b/2.pdf").Client();
            Assert.Equal(1, (await client.FindFile("/b/1.epub", default)).Files);
            Assert.Equal(1, (await client.FindFile("/b/1.PDF", default)).Files);
            Assert.Equal(2, (await client.FindFile("/b/2a.epub", default)).Files);
            Assert.Equal(1, (await client.FindFile("/b/2.pdf", default)).Files);
        }

        [Fact]
        public async Task UsesThePathSettings()
        {
            var client = new FakeChaptarr().File(1, 7, "/c/One/1.epub").Client("/b", "/c");
            Assert.Equal("/b/Two", await Unmatched(client, "/b/One", "/b/One/1.epub", "/b/Two"));
        }

        [Fact]
        public async Task LooksAgainForNewFiles()
        {
            var server = new FakeChaptarr().File(1, 7, "/b/One/1.epub");
            var client = server.Client();
            Assert.Equal("/b/Two", await Unmatched(client, "/b/Two"));
            server.File(2, 8, "/b/Two/2.epub").Now += TimeSpan.FromMinutes(6);
            Assert.Equal("", await Unmatched(client, "/b/Two"));
        }

        [Fact]
        public async Task FailsWithoutAList()
        {
            var client = new FakeChaptarr { Error = new ChaptarrException("off") }.Client();
            await Assert.ThrowsAsync<ChaptarrException>(() => Unmatched(client, "/b/One"));
        }

        [Fact]
        public async Task TheKindsAreSeparate()
        {
            var server = new FakeChaptarr().File(1, 7, "/b/1");
            var client = server.Client();
            await client.FindFile("/b/1", default);
            Assert.Equal(1, server.Count("/api/v1/book/ids?mediaType=audiobook&"));
            Assert.Equal(0, server.Count("/api/v1/book/ids?mediaType=ebook&"));
            Assert.Equal(1, (await client.FindFile("/b/1", default, MediaKind.Ebook)).BookId);
            Assert.Equal(1, server.Count("/api/v1/book/ids?mediaType=ebook&"));
        }

        [Theory]
        [InlineData("/b/x.EPUB", true, false)]
        [InlineData("/b/x.pdf", true, false)]
        [InlineData("/b/x.m4b", false, true)]
        [InlineData("/b/cover.jpg", false, false)]
        [InlineData("/b/epub", false, false)]
        [InlineData(null, false, false)]
        public void BookFiles(string path, bool ebook, bool audio)
        {
            Assert.Equal(ebook, ChaptarrData.IsBookFile(path, MediaKind.Ebook));
            Assert.Equal(audio, ChaptarrData.IsBookFile(path, MediaKind.Audiobook));
        }

        [Fact]
        public void EbooksOnlyHaveTheOmnibusTag()
        {
            Assert.Equal(new[] { "Omnibus" }, ChaptarrData.EditionTags(
                "/b/One/Unabridged Omnibus/x.epub", new string[0], "Full cast", MediaKind.Ebook));
        }
    }

    public class IndexTests
    {
        private static async Task<int?> Find(ChaptarrClient client, string path)
        {
            return (await client.FindFile(path, default))?.BookId;
        }

        [Fact]
        public async Task FindsBookAndOnlyLoadsOnce()
        {
            var server = new FakeChaptarr().File(1, 7, "/b/\u00e9.m4b").File(2, 8, "/b/2a.mp3", "/b/2b.mp3");
            var client = server.Client();
            Assert.Equal(1, await Find(client, "/b/\u00e9.m4b"));
            var file = await client.FindFile("/b/2b.mp3", default);
            Assert.Equal((2, 8, 2), (file.BookId, file.AuthorId, file.Files));
            Assert.Null(await Find(client, null));
            Assert.Equal(1, server.Count("/api/v1/book/ids"));
        }

        [Fact]
        public async Task LoadsOnceForSeveralAtTheSameTime()
        {
            var server = new FakeChaptarr().File(1, 7, "/b/1");
            var client = server.Client();
            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => Find(client, "/b/1"))));
            Assert.Equal(1, server.Count("/api/v1/book/ids"));
        }

        [Fact]
        public async Task TranslatesBeforeLooking()
        {
            Assert.Equal(1, await Find(new FakeChaptarr().File(1, 7, "/b/1").Client("/emby", "/b"), "/emby/1"));
        }

        [Fact]
        public void OnePathSettingIsReported()
        {
            var server = new FakeChaptarr();
            server.Client("/emby", "");
            Assert.Single(server.Errors);
        }

        [Fact]
        public async Task Batches()
        {
            var server = new FakeChaptarr();
            for (var i = 1; i <= 250; i++)
            {
                server.File(i, 1, "/b/" + i);
            }
            var client = server.Client();
            Assert.Equal(250, await Find(client, "/b/250"));
            Assert.Equal(3, server.Count("/api/v1/bookfile"));
            Assert.Equal(1, await Find(client, "/b/1"));
        }

        [Fact]
        public async Task DeletedBookOnlyLosesItself()
        {
            var server = new FakeChaptarr { Missing = { 42 } };
            for (var i = 1; i <= 100; i++)
            {
                server.File(i, 1, "/b/" + i);
            }
            var client = server.Client();
            Assert.Equal(41, await Find(client, "/b/41"));
            Assert.Equal(43, await Find(client, "/b/43"));
            Assert.Equal(100, await Find(client, "/b/100"));
            Assert.Null(await Find(client, "/b/42"));
        }

        [Fact]
        public async Task MissReloadsOnlyAfterAWhile()
        {
            var server = new FakeChaptarr().File(1, 7, "/b/1");
            var client = server.Client();
            Assert.Null(await Find(client, "/b/2"));
            server.File(2, 7, "/b/2");
            Assert.Null(await Find(client, "/b/2"));
            server.Now += ChaptarrClient.IndexMissAge + TimeSpan.FromSeconds(1);
            Assert.Equal(2, await Find(client, "/b/2"));
            Assert.Equal(2, server.Count("/api/v1/book/ids"));
        }

        [Fact]
        public async Task OldIndexReloads()
        {
            var server = new FakeChaptarr().File(1, 7, "/b/1");
            var client = server.Client();
            await Find(client, "/b/1");
            server.Files.Clear();
            server.File(9, 7, "/b/1");
            server.Now += ChaptarrClient.IndexMaxAge + TimeSpan.FromSeconds(1);
            Assert.Equal(9, await Find(client, "/b/1"));
        }

        [Fact]
        public async Task OfflineFromTheStart()
        {
            var server = new FakeChaptarr { Error = new ChaptarrException("offline") }.File(1, 7, "/b/1");
            var client = server.Client();
            for (var i = 0; i < 3; i++)
            {
                await Assert.ThrowsAsync<ChaptarrException>(() => Find(client, "/b/1"));
            }
            Assert.Single(server.Requests);
            server.Error = null;
            server.Now += ChaptarrClient.IndexRetryAge + TimeSpan.FromSeconds(1);
            Assert.Equal(1, await Find(client, "/b/1"));
        }

        [Fact]
        public async Task OfflineLaterUsesOldIndex()
        {
            var server = new FakeChaptarr().File(1, 7, "/b/1");
            var client = server.Client();
            await Find(client, "/b/1");
            server.Error = new ChaptarrException("offline");
            server.Now += ChaptarrClient.IndexMaxAge + TimeSpan.FromSeconds(1);
            Assert.Equal(1, await Find(client, "/b/1"));
            Assert.Single(server.Errors);
        }

        [Fact]
        public async Task WrongKeyKeepsItsCode()
        {
            var server = new FakeChaptarr { Error = new ChaptarrException("refused", 401) };
            var error = await Assert.ThrowsAsync<ChaptarrException>(() => Find(server.Client(), "/b/1"));
            Assert.Equal(401, error.Code);
        }

        [Fact]
        public async Task LoginPageIsAnError()
        {
            var client = new FakeChaptarr { Raw = "<html>Log in</html>" }.Client();
            await Assert.ThrowsAsync<ChaptarrException>(() => Find(client, "/b/1"));
            // And again, as the first one has to let go of the lock
            await Assert.ThrowsAsync<ChaptarrException>(() => Find(client, "/b/1"));
        }
    }

    public class DetailTests
    {
        private static async Task<BookDetails> Details(string book, string editions = "[]", int limit = 0)
        {
            var server = new FakeChaptarr
            {
                Answers = { ["/api/v1/book/1"] = book, ["/api/v1/edition?bookId=1"] = editions },
            };
            return await server.Client().GetBook(1, limit, default);
        }

        [Fact]
        public async Task Everything()
        {
            var found = await Details("""
                {"title": "A Tale", "seriesTitle": "Tales, Tall #4", "authorId": 7,
                 "overview": "<p>One &amp; two</p><p>Three</p>", "foreignEditionId": "x:2",
                 "releaseDate": "2019-05-14T00:00:00Z", "ratings": {"value": 4.7},
                 "author": {"authorName": "Bob"},
                 "genres": ["Fantasy", "Audiobook", "fantasy", "Magic", "War"],
                 "images": [{"coverType": "cover", "url": "/MediaCover/Books/1/cover.jpg?v=5"}]}
                """, """
                [{"foreignEditionId": "x:1", "monitored": true, "publisher": "No"},
                 {"foreignEditionId": "x:2", "publisher": "Yes", "subtitle": "Sub",
                  "narratorNames": ["Ann", "Ann"]}]
                """, 2);
            Assert.Equal(("A Tale", "Sub", "Bob", 7), (found.Title, found.Subtitle, found.Author, found.AuthorId));
            Assert.Equal(new[] { "Ann" }, found.Narrators);
            Assert.Equal(("Tales, Tall", "4"), (found.Series.Name, found.Series.Position));
            Assert.Equal("One & two\nThree", found.Summary);
            Assert.Equal(new DateTimeOffset(2019, 5, 14, 0, 0, 0, TimeSpan.Zero), found.Date);
            Assert.Equal(9.4f, found.Rating);
            Assert.Equal(new[] { "Fantasy", "Magic" }, found.Genres);
            Assert.Equal("/api/v1/mediacover/book/1/cover.jpg?v=5", found.Cover);
            Assert.Equal("A Tale", ChaptarrData.BookTitle(found, true));
            Assert.Equal("A Tale: Sub", ChaptarrData.BookTitle(found, false));
            Assert.Equal("Tales, Tall, Book 4 - A Tale", ChaptarrData.BookSortTitle(found, "A Tale"));
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("""
            {"title": null, "seriesTitle": null, "overview": null, "releaseDate": null, "ratings": null,
             "author": null, "genres": null, "images": null, "narratorNames": null}
            """)]
        [InlineData("""{"releaseDate": "0001-01-01T00:00:00Z"}""")]
        public async Task MissingAndNullFields(string book)
        {
            var found = await Details(book);
            Assert.Equal("", found.Title);
            Assert.Empty(found.Narrators);
            Assert.Null(found.Cover);
            Assert.Null(found.Date);
            Assert.Equal(0, found.Rating);
        }

        [Fact]
        public async Task SameBookIsOnlyFetchedOnceInAWhile()
        {
            var server = new FakeChaptarr
            {
                Answers = { ["/api/v1/book/1"] = "{}", ["/api/v1/edition?bookId=1"] = "[]" },
            };
            var client = server.Client();
            await client.GetBook(1, 0, default);
            await client.GetBook(1, 5, default);
            Assert.Equal(1, server.Count("/api/v1/book/1"));
            server.Now += ChaptarrClient.DetailsMaxAge + TimeSpan.FromSeconds(1);
            await client.GetBook(1, 0, default);
            Assert.Equal(2, server.Count("/api/v1/book/1"));
        }

        [Fact]
        public async Task FailedBookIsTriedAgain()
        {
            var server = new FakeChaptarr { Error = new ChaptarrException("offline") };
            var client = server.Client();
            await Assert.ThrowsAsync<ChaptarrException>(() => client.GetBook(1, 0, default));
            server.Error = null;
            server.Answers["/api/v1/book/1"] = """{"title": "A"}""";
            server.Answers["/api/v1/edition?bookId=1"] = "[]";
            Assert.Equal("A", (await client.GetBook(1, 0, default)).Title);
        }

        [Fact]
        public async Task Author()
        {
            var server = new FakeChaptarr
            {
                Answers =
                {
                    ["/api/v1/author/5"] = """
                        {"authorName": "Ann Bee", "authorNameLastFirst": "Bee, Ann", "images": [
                         {"coverType": "poster", "url": "https://example.com/a.jpg"},
                         {"coverType": "poster", "url": "/base/MediaCover/5/poster-250.jpg?v=1"}]}
                        """,
                },
            };
            var found = await server.Client().GetAuthor(5, 0, default);
            Assert.Equal("Bee, Ann", found.SortName);
            Assert.Equal("/api/v1/mediacover/author/5/poster-500.jpg?v=1", found.Cover);
        }

        [Fact]
        public async Task SearchOnlyFindsAudiobooks()
        {
            var server = new FakeChaptarr
            {
                Answers =
                {
                    ["/api/v1/library/search?limit=20&term=red%20sun"] = """
                        {"authors": [{"id": 3, "name": "Red"}], "books": [
                         {"id": 1, "title": "Red Sun", "authorName": "Bob",
                          "localAudiobookBooks": [{"id": 1, "narrator": "Ann"}], "localEbookBooks": [{"id": 2}]},
                         {"id": 4, "title": "Red", "localAudiobookBooks": []}]}
                        """,
                },
            };
            var book = Assert.Single(await server.Client().SearchBooks("red sun", default));
            Assert.Equal((1, "Red Sun", "Bob", "Ann"), (book.Id, book.Name, book.Author, book.Narrator));
            Assert.Equal("Red", Assert.Single(await server.Client().SearchAuthors("red sun", default)).Name);
        }
    }

    public class DataTests
    {
        private static JsonElement Parse(object value) => JsonSerializer.SerializeToElement(value);

        [Theory]
        [InlineData("/a/b.m4b", null, null, "/a/b.m4b")]
        [InlineData("/a/b.m4b", "", "", "/a/b.m4b")]
        [InlineData("/a/b", "/a", null, "/a/b")]
        [InlineData("/a/b", null, "/c", "/a/b")]
        [InlineData("/emby/A/b", "/emby", "/books", "/books/A/b")]
        [InlineData("/emby/A/b", "/emby/", "/books", "/books/A/b")]
        [InlineData("/emby/A/b", "/emby", "/books/", "/books/A/b")]
        [InlineData("/data/audiobooks/x", "/data/audio", "/other", "/data/audiobooks/x")]
        [InlineData("/A/b", "/", "/books", "/books/A/b")]
        [InlineData("/books/A/b", "/books", "/", "/A/b")]
        [InlineData(@"D:\Books\A\b.m4b", @"D:\Books\", "/books", "/books/A/b.m4b")]
        [InlineData(@"\\nas\books\b", @"\\nas\books", "/b", "/b/b")]
        [InlineData(@"/a/b\c", null, null, @"/a/b\c")]
        public void Paths(string path, string emby, string chaptarr, string wanted)
        {
            Assert.Equal(wanted, ChaptarrData.TranslatePath(path, emby, chaptarr));
        }

        [Fact]
        public void MonitoredEditionIsSecondChoice()
        {
            var editions = new[] { Parse(new { publisher = "A" }), Parse(new { publisher = "B", monitored = true }) };
            Assert.Equal("B", ChaptarrData.PickEdition(Parse(new { }), editions).Text("publisher"));
            Assert.Equal("", ChaptarrData.PickEdition(Parse(new { }), editions.Take(1).ToList()).Text("publisher"));
        }

        [Fact]
        public void NarratorOrder()
        {
            var none = Parse(new { });
            var book = Parse(new { availableNarrators = new[] { "C" } });
            Assert.Equal(new[] { "A" }, ChaptarrData.PickNarrators(
                Parse(new { narratorNames = new[] { "A" } }), Parse(new { narratorNames = new[] { "B" } })));
            Assert.Equal(new[] { "B" }, ChaptarrData.PickNarrators(book, Parse(new { narratorNames = new[] { "B" } })));
            Assert.Equal(new[] { "D" }, ChaptarrData.PickNarrators(book, Parse(new { narrator = "D" })));
            Assert.Equal(new[] { "C" }, ChaptarrData.PickNarrators(book, none));
            Assert.Empty(ChaptarrData.PickNarrators(Parse(new { availableNarrators = new[] { "C", "D" } }), none));
        }

        [Theory]
        [InlineData("A #1.5", "A", "1.5")]
        [InlineData("A", "A", "")]
        [InlineData(null, "", "")]
        [InlineData("A #7, 7 pt. 1/2", "A", "7")]
        [InlineData("A #1, 1.5, 2.5", "A", "1")]
        [InlineData("A #1-3", "A", "1-3")]
        [InlineData("A #4A", "A", "4A")]
        [InlineData("A #2.5-4", "A", "2.5-4")]
        [InlineData("A #Special", "A", "Special")]
        public void SplitsSeries(string label, string name, string position)
        {
            var found = ChaptarrData.SplitSeries(label);
            Assert.Equal((name, position), (found.Key, found.Value));
        }

        private static (string, string, string) Pick(string title, params string[] labels)
        {
            var found = ChaptarrData.PickSeries(Parse(new { title, seriesLabels = labels }));
            return (found.Name, found.Position, string.Join("|", found.All));
        }

        [Fact]
        public void MainSeriesIsNotAWideOne()
        {
            Assert.Equal(("Small", "3", "Big Universe|Realm - Publication Order|Small|Loose"),
                Pick("A Tale", "Big Universe #1", "Realm - Publication Order #2", "Small #3", "Loose"));
            Assert.Equal(("Big Universe", "1", "Loose|Big Universe"), Pick("A Tale", "Loose", "Big Universe #1"));
            Assert.Equal(("Loose", "", "Loose"), Pick("A Tale", "Loose"));
        }

        [Fact]
        public void SplitAndTranslatedSeriesAreLeftOut()
        {
            const string Other = "\u05d0\u05d1";
            Assert.Equal(("Tales", "1", "Tales|T\u00e4les"), Pick("A Tale", Other + " #1",
                "Tales Split-Volume Edition #1", "Tales (1-in-2) #1", "Tales #1", "T\u00e4les #2"));
            Assert.Equal(Other, Pick("\u05d2", Other + " #1", "B #2").Item1);
            Assert.Equal((Other, "1", Other), Pick("A Tale", Other + " #1"));
            Assert.Equal(("", "", ""), Pick("A Tale"));
        }

        [Theory]
        [InlineData("A, Book One", "A")]
        [InlineData("A (Unabridged)", "A")]
        [InlineData("Unabridged", "Unabridged")]
        [InlineData("The Bridge", "The Bridge")]
        public void SimplifiesTitles(string title, string wanted)
        {
            Assert.Equal(wanted, ChaptarrData.SimplifyTitle(title));
        }

        [Fact]
        public void TextWithLessThanSignIsKept()
        {
            Assert.Equal("1 < 2 > 0", ChaptarrData.CleanHtml("1 < 2 > 0"));
        }

        [Fact]
        public void NamesAreComparedLoosely()
        {
            Assert.Equal(ChaptarrData.CompareName("Zo\u00eb A. Writer"), ChaptarrData.CompareName("zo\u00eb a writer"));
        }

        [Fact]
        public void CollectionsAreAllSeriesWithoutTheirOrder()
        {
            var series = new SeriesMatch { All = new List<string> { "The Saga", "The Saga (Publication Order)",
                "Realms Chronological", "Realms - Publication Order", "Wide Universe", "Reading Orders" } };
            Assert.Equal(new[] { "The Saga", "Realms", "Wide Universe", "Reading Orders" },
                ChaptarrData.CollectionNames(series));
        }

        [Fact]
        public void MissingCollectionsHaveEnoughBooks()
        {
            var books = new Dictionary<long, IEnumerable<string>>
            {
                [1] = new[] { "Saga", "World", "Old", "Skip Me" },
                [2] = new[] { "SAGA", "World", "old", "skip me", "world" },
                [3] = new[] { "World", "Old", "Skip Me", "" },
                [4] = new string[0],
            };
            var skipped = ChaptarrData.Lines(" Skip me \r\n\r\nOther");
            Assert.Equal(new[] { "Skip me", "Other" }, skipped);
            var found = ChaptarrData.MissingCollections(new[] { new LibraryBooks { Minimum = 3, Series = books } }, new[] { "Old" }, skipped);
            Assert.Equal(new long[] { 1, 2, 3 }, Assert.Single(found).Value);
            Assert.Equal("World", Assert.Single(found).Key);
            Assert.Equal(new[] { "Saga", "World" }, ChaptarrData.MissingCollections(new[] { new LibraryBooks { Series = books } }, new[] { "Old" }, skipped).Keys);
            // Enough in one library is enough, and then it gets the books of both
            var ebooks = new Dictionary<long, IEnumerable<string>> { [9] = new[] { "Saga", "Few" }, [10] = new[] { "World" } };
            var both = new[] { new LibraryBooks { Minimum = 2, Series = books }, new LibraryBooks { Minimum = 10, Series = ebooks } };
            found = ChaptarrData.MissingCollections(both, new[] { "Old" }, skipped);
            Assert.Equal(new[] { "Saga", "World" }, found.Keys);
            Assert.Equal(new long[] { 1, 2, 9 }, found["saga"]);
            var series = new SeriesMatch { All = new List<string> { "Saga", "Skip Me" } };
            Assert.Equal(new[] { "Saga" }, ChaptarrData.CollectionNames(series, skipped));
        }

        [Theory]
        [InlineData("/a/2020 - Toy Soldiers Books 1-6 Box Set/x.m4b", "", "", "Omnibus")]
        [InlineData("/a/Sam - The Publisher's Pack/x.m4b", "", "", "Publisher's Pack")]
        [InlineData("/a/Theft [Dramatized Adaptation]/x.m4b", "full cast, Nar One", "", "Dramatized|Full Cast")]
        [InlineData("/a/An Audible Original Drama/x.m4b", "", "With a full-cast.", "Dramatized|Full Cast")]
        [InlineData("/a/Dirk/x.m4b", "Dirk (abridged) #1", "", "Abridged")]
        [InlineData("/a/Dirk/x.m4b", "", "Complete and unabridged.", "Unabridged")]
        [InlineData("/a/One/x.m4b", "One Series #1", "Dramatis personae. Also in the omnibus, books 1-3.", "")]
        [InlineData("/Omnibus/Author/One/x.m4b", "", null, "")]
        [InlineData(null, "", null, "")]
        public void EditionTags(string path, string name, string summary, string expected)
        {
            var found = ChaptarrData.EditionTags(path, new[] { name }, summary);
            Assert.Equal(expected, string.Join("|", found));
            // They stay the same the next time
            Assert.Equal(found, ChaptarrData.EditionTags(path, found.Concat(new[] { name }), summary));
        }

        // Common genres

        [Theory]
        [InlineData("fantasy|Audiobook|Fiction|FANTASY FICTION|Magic", "Fantasy")]
        [InlineData("Dystopia|Dystopian|Ebooks|1735854444086|Nazi Party", "Dystopian")]
        [InlineData("Romance; Fantasy|Fiction / Science Fiction / General", "Romance|Fantasy|Science Fiction")]
        [InlineData("Post Apocalyptic|Sci-Fi|Action and Adventure", "Post-Apocalyptic|Science Fiction|Adventure")]
        [InlineData("Mystery, Thriller & Suspense", "Thriller")]
        [InlineData("Science Fiction & Fantasy", "Science Fiction & Fantasy")]
        [InlineData("Science Fiction & Fantasy|Epic Fantasy", "Epic Fantasy")]
        [InlineData("Science Fiction and Fantasy|Space Opera|Science Fiction", "Space Opera|Science Fiction")]
        [InlineData("Alternative histories (Fiction)|Children\u2019s stories", "Alternate History|Children's")]
        [InlineData("to-read|Claire's Books.Discworld", "")]
        public void CommonGenres(string given, string expected)
        {
            Assert.Equal(expected, string.Join("|", Genres.Pick(given.Split('|'))));
        }

        [Fact]
        public void CommonGenresAreLimitedAfterwards()
        {
            var given = new[] { "Fiction", "Ebooks", "Fantasy", "Magic", "Horror", "Romance" };
            Assert.Equal(new[] { "Fantasy", "Horror" }, ChaptarrData.PickGenres(given, 2, true));
            Assert.Equal(new[] { "Fiction", "Ebooks" }, ChaptarrData.PickGenres(given, 2));
        }
    }
}
