using System.ComponentModel;
using Emby.Web.GenericEdit;
using MediaBrowser.Model.Attributes;

namespace Emby.Plugins.Chaptarr
{
    public class PluginOptions : EditableOptionsBase
    {
        public override string EditorTitle => "Chaptarr";

        public override string EditorDescription =>
            "After this, turn on Chaptarr in the settings of your audiobook library: for Artists, Albums "
            + "and Audio, and for both metadata and images.";

        [DisplayName("Chaptarr URL")]
        [Description("Like http://chaptarr:8789, with the URL base if you use one. It has to go straight to "
            + "Chaptarr, and not through a login page.")]
        public string ChaptarrUrl { get; set; } = "";

        [DisplayName("API key")]
        [Description("From Settings > General in Chaptarr. Emby stores it as plain text.")]
        [IsPassword]
        public string ApiKey { get; set; } = "";

        [DisplayName("Audiobooks folder in Emby")]
        [Description("Only needed if Chaptarr has a different path for the same folder.")]
        public string EmbyPath { get; set; } = "";

        [DisplayName("The same folder in Chaptarr")]
        [Description("Fill in both of these, or neither.")]
        public string ChaptarrPath { get; set; } = "";

        [DisplayName("Simplify book titles")]
        [Description("Leaves out the subtitle, series part and \"(Un)abridged\".")]
        public bool SimplifyTitles { get; set; } = true;

        [DisplayName("Sort authors by last name")]
        public bool SortAuthorsByLastName { get; set; } = true;

        [DisplayName("Most genres to add")]
        [Description("0 for all of them.")]
        [MinValue(0)]
        [MaxValue(50)]
        public int GenreLimit { get; set; } = 5;
    }
}
