using System;
using System.IO;
using MediaBrowser.Common;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Drawing;

namespace Emby.Plugins.Chaptarr
{
    public class Plugin : BasePluginSimpleUI<PluginOptions>, IHasThumbImage
    {
        public Plugin(IApplicationHost applicationHost) : base(applicationHost)
        {
            Instance = this;
        }

        public static Plugin Instance { get; private set; }

        public PluginOptions Options => GetOptions();

        public override string Name => "Chaptarr";

        public override string Description => "Audiobook and ebook metadata from your own Chaptarr";

        public override Guid Id { get; } = new Guid("6c5b1c0e-3f0c-4f0b-9d0e-8a2f5b7a9c41");

        public ImageFormat ThumbImageFormat => ImageFormat.Png;

        public Stream GetThumbImage()
        {
            return GetType().Assembly.GetManifestResourceStream("Emby.Plugins.Chaptarr.thumb.png");
        }
    }
}
