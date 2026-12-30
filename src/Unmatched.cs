using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;

namespace Emby.Plugins.Chaptarr
{
    /// <summary>
    /// Leaves out the files that Chaptarr doesn't know. Emby asks this first what the files
    /// in a folder are. It ignores an answer without any items, but the ones after this
    /// get the same list, so removing them from that is what works.
    /// </summary>
    public class UnmatchedFilter : IItemResolver
    {
        private readonly ChaptarrService _service;

        public UnmatchedFilter(ILibraryManager library, ILogManager logManager)
        {
            _service = new ChaptarrService(library, logManager);
        }

        // Emby's own one for ebooks is also "First", so this has to come before that
        public ResolverPriority Priority => ResolverPriority.First - 1;

        /// <summary>For Emby 4.9.</summary>
        public virtual MultiItemResolverResult ResolveMultiple(Folder parent, List<FileSystemMetadata> files,
            List<FileSystemMetadata> originalFiles, LibraryOptions libraryOptions, IDirectoryService directoryService)
        {
            return Filter(files, libraryOptions);
        }

        /// <summary>
        /// For Emby 4.10. This has to be virtual for that to find it, as the interface that
        /// this is built with doesn't have it.
        /// </summary>
        public virtual MultiItemResolverResult ResolveMultiple(Folder parent, List<FileSystemMetadata> files,
            List<FileSystemMetadata> originalFiles, LibraryOptions libraryOptions, BaseItem[] collectionFolders,
            IDirectoryService directoryService)
        {
            return Filter(files, libraryOptions);
        }

        private MultiItemResolverResult Filter(List<FileSystemMetadata> files, LibraryOptions libraryOptions)
        {
            var kind = KindOf(libraryOptions);
            if (kind == null || files == null || files.Count == 0)
            {
                return null;
            }
            try
            {
                var wanted = files.Where(x => x.IsDirectory || ChaptarrData.IsBookFile(x.FullName, kind.Value)).ToList();
                if (wanted.Count == 0)
                {
                    return null;
                }
                var roots = (libraryOptions.PathInfos ?? new MediaPathInfo[0]).Select(x => x.Path);
                var unmatched = _service.Client.FindUnmatched(kind.Value, roots, wanted.Select(x => x.FullName),
                    CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();
                files.RemoveAll(x => unmatched.Contains(x.FullName));
            }
            catch (ChaptarrException error)
            {
                // It isn't known which ones to leave out, so keep them all
                _service.Log.Error("Not leaving out any files: {0}", error.Message);
            }
            return null;
        }

        private MediaKind? KindOf(LibraryOptions library)
        {
            var options = _service.Options;
            if (options.IgnoreUnmatchedAudiobooks && library?.ContentType == "audiobooks"
                && ChaptarrService.IsTurnedOn(library, nameof(Audio)))
            {
                return MediaKind.Audiobook;
            }
            return options.IgnoreUnmatchedEbooks && library?.ContentType == "books"
                && ChaptarrService.IsTurnedOn(library, nameof(Book)) ? MediaKind.Ebook : (MediaKind?)null;
        }
    }
}
