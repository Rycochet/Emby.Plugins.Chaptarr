using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Emby.Plugins.Chaptarr
{
    /// <summary>
    /// The genres that are worth browsing by. Chaptarr also has what readers have tagged
    /// books with, like names, places and reading lists, and the same genre in several
    /// spellings.
    /// </summary>
    public static class Genres
    {
        // Each genre, followed by the other names that count as it
        private static readonly string[][] Known =
        {
            new[] { "Adventure", "action", "action & adventure", "adventure stories", "adventure fiction",
                "aventure", "aventura", "abenteuer", "action et aventure", "azione e avventura", "ação e aventura",
                "action & abenteuer", "survival", "pirates" },
            new[] { "Alternate History", "alternative history", "alternative histories" },
            new[] { "Biography", "biographies", "biography memoir", "biographies & memoirs", "memoir", "memoirs",
                "autobiography" },
            new[] { "Children's", "childrens", "children", "children's stories", "children's literature",
                "children's fiction", "children's audiobooks", "children's books", "childrens classics",
                "children's novel", "juvenile", "juvenile fiction", "juvenile literature", "middle grade",
                "picture books", "chapter books", "enfants" },
            new[] { "Classics", "classic", "classic literature", "classique", "classic fiction" },
            new[] { "Crime", "crime fiction", "murder", "organized crime", "true crime", "noir" },
            new[] { "Cyberpunk", "cyberpunk fiction" },
            new[] { "Dark Fantasy", "grimdark", "fantasía oscura" },
            new[] { "Drama", "plays" },
            new[] { "Dystopian", "dystopia", "dystopias", "dystopian fiction" },
            new[] { "Epic Fantasy", "high fantasy", "heroic fantasy", "sword & sorcery", "fantasy epic" },
            new[] { "Erotica", "erotic", "erotic romance", "erotic fiction", "smut", "bdsm" },
            new[] { "Fairy Tales", "fairy tale", "fairy tale retellings", "fairytales", "retellings", "folklore" },
            new[] { "Fantasy", "fantasy fiction", "fantasy & magic", "magic", "dragons", "fantasía", "fantastic fiction",
                "dragons & mythical creatures", "low fantasy", "cozy fantasy", "contemporary fantasy",
                "historical fantasy", "young adult fantasy", "ya fantasy", "fae", "elves", "comic fantasy" },
            new[] { "Fantasy Romance", "romantasy", "romantic fantasy" },
            new[] { "Historical Fiction", "historical", "historical novels", "historical mystery" },
            new[] { "Historical Romance", "regency", "regency romance", "medieval romance" },
            new[] { "History", "military history", "american history", "world history" },
            new[] { "Horror", "horror tales", "horror fiction", "zombies", "lovecraftian", "cosmic horror",
                "cthulhu mythos", "splatterpunk", "gothic", "gothic fiction", "body horror" },
            new[] { "Humor", "humour", "comedy", "comedy & humor", "humorous", "humorous stories", "satire",
                "humorous fiction", "humoristique" },
            new[] { "LGBTQ+", "lgbtq", "lgbt", "queer", "lesbian", "gay", "yuri", "m m romance", "mm romance",
                "transgender", "gay fiction", "lesbian fiction" },
            new[] { "Light Novel", "light novels" },
            new[] { "LitRPG", "gamelit", "progression fantasy", "fantasy litrpg" },
            new[] { "Literary Fiction", "literary" },
            new[] { "Magical Realism" },
            new[] { "Military Fiction", "military", "war", "war & military", "military science fiction", "war novels",
                "war stories", "military fantasy" },
            new[] { "Mystery", "mysteries", "detective", "cozy mystery", "mystery & detective", "murder mystery",
                "detective and mystery stories", "police procedural", "private investigators", "paranormal mystery" },
            new[] { "Mythology", "greek mythology", "myths", "legends & mythology", "arthurian" },
            new[] { "Nonfiction", "non-fiction", "science", "politics", "psychology", "self-help", "business",
                "travel", "true story", "reference", "essays", "popular science", "juvenile nonfiction" },
            new[] { "Paranormal", "supernatural", "vampires", "werewolves", "shapeshifters", "witches", "ghosts",
                "demons", "angels", "occult", "occult & supernatural", "paranormal fiction", "wolves" },
            new[] { "Paranormal Romance", "monster romance", "omegaverse" },
            new[] { "Poetry", "poems" },
            new[] { "Post-Apocalyptic", "apocalyptic", "post apocalypse" },
            new[] { "Religion & Spirituality", "religion", "spirituality", "christian", "christian fiction",
                "christianity", "philosophy" },
            new[] { "Romance", "contemporary romance", "romantic comedy", "rom-com", "dark romance", "clean romance",
                "love stories", "romantic suspense", "enemies to lovers", "romance fiction", "sports romance" },
            new[] { "Science Fiction", "sci-fi", "scifi", "sf", "hard science fiction", "aliens", "space", "robots",
                "ciencia ficción", "ficção científica", "fantascienza", "space exploration", "first contact",
                "artificial intelligence", "science fantasy", "life on other planets" },
            new[] { "Short Stories", "short story", "anthologies", "anthology", "short story collection",
                "anthologies & short stories" },
            new[] { "Space Opera" },
            new[] { "Steampunk", "gaslamp" },
            new[] { "Superhero", "superheroes", "superhero fiction" },
            new[] { "Thriller", "thrillers", "suspense", "thriller & suspense", "mystery thriller", "espionage",
                "mystery, thriller & suspense", "thrillers & mystery",
                "psychological thriller", "technothrillers", "suspense fiction", "horror thriller", "spy stories" },
            new[] { "Time Travel", "time travel fiction", "time travel romance" },
            new[] { "Urban Fantasy", "paranormal & urban", "urban paranormal", "paranormal urban fantasy" },
            new[] { "Western", "westerns", "weird west" },
            new[] { "Young Adult", "ya", "teen", "teen & young adult", "young adult fiction", "new adult",
                "jeune adulte" },
        };

        /// <summary>
        /// The name of a shop's department. It says little, so it's only used if there is
        /// nothing better.
        /// </summary>
        private const string Both = "Science Fiction & Fantasy";

        private static readonly string[] BothNames =
        {
            Both, "fantasy & science fiction", "sci-fi & fantasy",
        };

        private static readonly Dictionary<string, string> ByName = Known
            .SelectMany(x => x.Select(y => new { Name = Simplify(y), Genre = x[0] }))
            .Concat(BothNames.Select(x => new { Name = Simplify(x), Genre = Both }))
            .ToDictionary(x => x.Name, x => x.Genre);

        private static string Simplify(string name)
        {
            name = Regex.Replace(name.ToLowerInvariant(), @"\s*(&|\band\b)\s*", " & ");
            name = name.Replace('\u2019', '\'').Replace('-', ' ').Replace(",", "");
            // Like "Alternative histories (Fiction)"
            name = Regex.Replace(name, @"\([^)]*\)", " ");
            return Regex.Replace(name, @"\s+", " ").Trim(' ', '.');
        }

        /// <summary>
        /// Finds the known genres in a list, in the same order. Also looks inside combined
        /// ones, like "Romance; Fantasy" and "Fiction / Science Fiction / General".
        /// </summary>
        public static List<string> Pick(IEnumerable<string> genres)
        {
            var found = new List<string>();
            foreach (var genre in genres)
            {
                var names = ByName.ContainsKey(Simplify(genre)) ? new[] { genre }
                    : Regex.Split(genre, @"[/;|:>]|\s-\s|,");
                foreach (var name in names)
                {
                    if (ByName.TryGetValue(Simplify(name), out var known) && !found.Contains(known))
                    {
                        found.Add(known);
                    }
                }
            }
            if (found.Contains("Science Fiction") || found.Any(x => x.EndsWith("Fantasy", StringComparison.Ordinal) && x != Both))
            {
                found.Remove(Both);
            }
            return found;
        }
    }
}
