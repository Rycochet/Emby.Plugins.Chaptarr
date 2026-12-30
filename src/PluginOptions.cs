using System.ComponentModel;
using Emby.Web.GenericEdit;
using MediaBrowser.Model.Attributes;

namespace Emby.Plugins.Chaptarr
{
    public class PluginOptions : EditableOptionsBase
    {
        public override string EditorTitle => "Chaptarr";

        public override string EditorDescription =>
            "After this, turn on Chaptarr in the settings of your libraries, for both metadata and images. "
            + "For audiobooks that is for Artists, Albums and Audio, and for ebooks it is for Books.";

        [DisplayName("Chaptarr URL")]
        [Description("Like http://chaptarr:8789, with the URL base if you use one. It has to go straight to "
            + "Chaptarr, and not through a login page.")]
        public string ChaptarrUrl { get; set; } = "";

        [DisplayName("API key")]
        [Description("From Settings > General in Chaptarr. Emby stores it as plain text.")]
        [IsPassword]
        public string ApiKey { get; set; } = "";

        [DisplayName("Books folder in Emby")]
        [Description("Only needed if Chaptarr has a different path for the same folder. If you have both "
            + "audiobooks and ebooks, use the folder that they are both in.")]
        public string EmbyPath { get; set; } = "";

        [DisplayName("The same folder in Chaptarr")]
        [Description("Fill in both of these, or neither.")]
        public string ChaptarrPath { get; set; } = "";

        [DisplayName("Ignore unmatched audiobooks")]
        [Description("Leaves out the files that Chaptarr doesn't know, from the next library scan. They are "
            + "added once they're matched in Chaptarr. The files themselves aren't touched.")]
        public bool IgnoreUnmatchedAudiobooks { get; set; } = true;

        [DisplayName("Ignore unmatched ebooks")]
        [Description("The same for ebooks.")]
        public bool IgnoreUnmatchedEbooks { get; set; } = true;

        [DisplayName("Simplify book titles")]
        [Description("Leaves out the subtitle, series part and \"(Un)abridged\".")]
        public bool SimplifyTitles { get; set; } = true;

        [DisplayName("Sort authors by last name")]
        public bool SortAuthorsByLastName { get; set; } = true;

        [DisplayName("Only use common genres")]
        [Description("Leaves out the names, places and reading lists that are often mixed in with the genres, "
            + "and uses the same name for the same genre.")]
        public bool CommonGenres { get; set; } = true;

        [DisplayName("Most genres to add")]
        [Description("0 for all of them.")]
        [MinValue(0)]
        [MaxValue(50)]
        public int GenreLimit { get; set; } = 5;

        [DisplayName("Make collections for series")]
        [Description("Makes a collection for each series with enough books, after a library scan and once a day. "
            + "Importing collections also has to be on in the library, which is where the minimum number of "
            + "items is set.")]
        public bool CreateCollections { get; set; }

        [DisplayName("Series to skip")]
        [Description("Series that shouldn't become a collection, one on each line. Collections that already "
            + "exist aren't removed, so delete those yourself.")]
        [EditMultiline(6)]
        public string SkippedSeries { get; set; } = "";
    }
}
