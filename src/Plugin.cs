using System;
using MediaBrowser.Common;
using MediaBrowser.Controller.Plugins;

namespace Emby.Plugins.Chaptarr
{
    public class Plugin : BasePluginSimpleUI<PluginOptions>
    {
        public Plugin(IApplicationHost applicationHost) : base(applicationHost)
        {
            Instance = this;
        }

        public static Plugin Instance { get; private set; }

        public PluginOptions Options => GetOptions();

        public override string Name => "Chaptarr";

        public override string Description => "Audiobook metadata from your own Chaptarr";

        public override Guid Id { get; } = new Guid("6c5b1c0e-3f0c-4f0b-9d0e-8a2f5b7a9c41");
    }
}
